using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole e7f (<c>--snapshots &lt;katalog&gt; --set e7f</c>): pusty start (bez danych), Get data, Dukascopy w trakcie i po, wykres złota z Dukascopy 1m
/// z adnotacją przy footprincie/delcie, import pliku z raportem błędów. Wszystko w tymczasowym &lt;data&gt; — prawdziwe dane i archiwum nie są dotykane, sieci nie ma
/// (pliki godzin z dysku: <c>%TEMP%/vdr-e7f-duka-raw</c> z próbnego pobrania, inaczej syntetyczne).
/// </summary>
public static partial class Snapshots
{
    private static void Need7f(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7f: " + what); }

    private static void E7fSnapshots(string dataDir, string archive, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7f-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try { E7fBody(tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7f checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally
        {
            DukaJob.Fetch = null; DukaJob.ShowState("", 0, false, null, null);
            DataHub.Init(dataDir, archive);   // instrumenty prawdziwego <data> z powrotem
        }
    }

    private static void E7fBody(string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        // ── pusty start: <data> bez niczego, archiwum CME nieobecne (korzeń = <data>) ──
        var root = Core.Settings.ArchivePaths.Resolve(null, null, tmp, _ => false);
        Need7f(root == Path.GetFullPath(tmp), "korzeń danych = <data>, gdy archiwum nie istnieje");
        DataHub.Init(tmp, root);
        Need7f(Instrument.User.Count == 0 && !DataHub.HasAnyData, "pusty <data>: brak instrumentów usera i danych");
        var svc = new ChartDataService(root, Path.Combine(tmp, "cache"));
        Do("01-empty-start.png", 1600, 900, () =>
        {
            var ws = new ChartWorkspace(svc, new Core.Settings.AppSettings());
            ws.Active.LoadSync();
            Need7f(ws.Active.NoData && ws.Active.StatusText.StartsWith("No data for NQ", StringComparison.Ordinal), "wykres bez danych: komunikat + Get data");
            return new MainShell { DataContext = new ShellViewModel(ws) };
        });
        Do("02-get-data-empty.png", 760, 1240, () => AiSettingsWindow.Frame(new GetDataView("NQ"), "Get data", () => { }));

        // ── Dukascopy: pliki godzin z dysku (bez sieci) ──
        var raw = Path.Combine(Path.GetTempPath(), "vdr-e7f-duka-raw");
        var day = new DateOnly(2026, 12, 8);
        var realHours = Directory.Exists(raw) ? Directory.GetFiles(raw, "*h_ticks.bi5").Count(f => new FileInfo(f).Length > 200) : 0;
        Task<byte[]?> FromDisk(Uri u, CancellationToken ct)
        {
            var f = Path.Combine(raw, Path.GetFileName(u.AbsolutePath));
            if (realHours > 0 && u.AbsolutePath.Contains("/2026/11/08/", StringComparison.Ordinal) && File.Exists(f) && new FileInfo(f).Length > 200)
                return Task.FromResult<byte[]?>(File.ReadAllBytes(f));
            return Task.FromResult<byte[]?>([]);
        }
        DukaJob.Fetch = FromDisk;
        Do("03-dukascopy-running.png", 760, 1240, () =>
        {
            DukaJob.ShowState("XAUUSD · 2026-12-08 · 14/24 hours · day 2 of 3", 0.47, true, null, "XAUUSD");
            var v = new GetDataView("XAUUSD");
            v.SetDuka("XAUUSD", day.AddDays(-2), day);
            return AiSettingsWindow.Frame(v, "Get data", () => { });
        });
        var rep = Task.Run(() => new Dukascopy(FromDisk).DownloadAsync(Dukascopy.Find("XAUUSD")!, day.AddDays(-2), day, tmp, todayUtc: day.AddDays(2))).GetAwaiter().GetResult();
        CrashLog.Info($"e7f snapshot dukascopy: real hours {realHours}, {rep.Summary().Replace(Environment.NewLine, " | ")}");
        Need7f(realHours == 0 || rep.Written.Contains("2026-12-08"), "dzień 08.12 zapisany z prawdziwych plików godzin");
        var gold = Instrument.Find("XAUUSD");
        Need7f(gold is { IsUser: true, HasTradeData: false }, "XAUUSD = instrument usera, quotes");
        DataHub.DataAdded("XAUUSD");
        Do("04-dukascopy-done.png", 760, 1240, () =>
        {
            DukaJob.ShowState(rep.Summary(), 1, false, rep, "XAUUSD");
            var v = new GetDataView("XAUUSD");
            v.SetDuka("XAUUSD", day.AddDays(-2), day);
            return AiSettingsWindow.Frame(v, "Get data", () => { });
        });

        // ── wykres złota 1m z Dukascopy: footprint + Delta + CVD włączone → adnotacja „No trade data” ──
        if (rep.Ticks > 0)
        {
            var last = Task.Run(() => ParquetReaders.ReadTicks(Path.Combine(tmp, "tiki", "XAUUSD", "2026-12-08.parquet"))).GetAwaiter().GetResult();   // Parquet.Net nie na wątku UI (zakleszczenie)
            var endSec = last.TimeUs[last.Count - 1] / 1_000_000L;
            Do("05-xauusd-1m-quotes-note.png", 1600, 900, () =>
            {
                var el = FpChart(svc, null, "XAUUSD", ChartInterval.M1, endSec, 90, new FootprintSettings { Enabled = true }, delta: true, cvd: true);
                var plot = ((MainShell)el).ChartCard.Plot;
                Need7f(plot.OrderFlowNote?.StartsWith(CandleChart.QuotesNote, StringComparison.Ordinal) == true, "adnotacja przy footprincie/delcie (quotes)");
                return el;
            });
        }

        // ── import pliku z błędami: raport na czerwono, nic nie zapisane ──
        var bad = Path.Combine(tmp, "src", "my-ticks.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(bad)!);
        File.WriteAllText(bad, "time,price,volume\n2026-12-08 14:30:00,21500.25,2\n2026-12-08 14:30:01,21500.50,1\n2026-12-08 14:29:59,21500.00,3\n2026-12-08 14:30:02,-1,1\nyesterday,21501,1\n");
        Do("06-import-errors.png", 760, 1240, () =>
        {
            DukaJob.ShowState("", 0, false, null, null);
            var v = new GetDataView();
            v.SetImportFile(bad);
            v.SetImportName("MYNQ");
            v.RunImportAsync(write: true, sync: true).GetAwaiter().GetResult();
            Need7f(v.ImportResult is { Ok: false } r && r.Errors.Count >= 3 && Instrument.Find("MYNQ") is null, "import: błędy z numerami wierszy, nic nie zapisane");
            return AiSettingsWindow.Frame(v, "Get data", () => { });
        });
    }
}
