using System.IO;
using System.Windows;
using System.Windows.Controls;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i kontrole e7a (<c>--snapshots &lt;katalog&gt; --set e7a</c>): zębatka ze strefą czasu wykresu, ten sam wykres w strefie Nowego Jorku i Warszawy
/// (przełączenie na żywo, bez budowania wykresu od nowa).
/// </summary>
public static partial class Snapshots
{
    private static void Need7a(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7a: " + what); }

    private static void E7aSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e7a-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY, 15:52 PL
        void Idle() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { });
        try
        {
            // ── A: zębatka ze strefą (systemowa) ──
            MarketTime.SetDisplay(null);
            Do("01-ustawienia-strefa.png", 1600, 900, () =>
            {
                var shell = OptSession(svc, st, maxDays, t, 150, _ => { }, "e7a ustawienia");
                var ws = ((ShellViewModel)shell.DataContext).Charts;
                var card = new PlatformSettingsView((ShellViewModel)shell.DataContext) { Width = 1060, Height = 720 };   // e7h: okno ustawień zamiast okienka zębatki
                Need7a(ws.TimeZoneText.StartsWith("System (", StringComparison.Ordinal), "ustawienia: domyślnie strefa systemu: " + ws.TimeZoneText);
                var menu = TopBarView.BuildTimeZoneMenu(ws);
                Need7a(menu.Items.Count == MarketTime.Popular.Length + 2, "ustawienia: lista popularnych stref + Other");
                return WithPopup(shell, card, shell.TopBar.SettingsButton, -1000);
            });

            // ── A: ten sam wykres w Warszawie i (po przełączeniu na żywo) w Nowym Jorku ──
            MarketTime.SetDisplay("Europe/Warsaw");
            var zs = OptSession(svc, st, maxDays, t, 150, o => { o.Sep(SepKind.Day).Enabled = true; o.Sep(SepKind.Hour).Enabled = true; }, "e7a strefa");
            var zvm = (ShellViewModel)zs.DataContext;
            zvm.Charts.Active.ChartOptionsChanged();
            var plot = zs.Cards.First().Plot;
            plot.SetFixedCrosshair(0.7, 0.4);
            Do("03-wykres-Warszawa.png", 1600, 900, () => zs);
            var wTime = zvm.Replay.TimeText;
            zvm.Charts.SetTimeZone("America/New_York");
            Idle();
            Need7a(zvm.Charts.TimeZoneText == "New York", "napis strefy po zmianie: " + zvm.Charts.TimeZoneText);
            Need7a(zvm.Replay.TimeText != wTime && zvm.Replay.TimeText.Contains("09:52", StringComparison.Ordinal), $"czas replaya przeliczony na żywo: {wTime} → {zvm.Replay.TimeText}");
            Do("02-wykres-NowyJork.png", 1600, 900, () => zs);
            zvm.Charts.SetTimeZone("Europe/Warsaw");

            // ── B: wspólny celownik — 3 wykresy: NQ 1m (mysz), NQ 5m (czas + cena), ES 5m (tylko czas) ──
            var three = new ChartLayoutState { Layout = "3", Active = 0, Charts = [ChartSpec.Of("NQ", "1m", "ETH", 0), ChartSpec.Of("NQ", "5m", "ETH", 1), ChartSpec.Of("ES", "5m", "ETH", 2)] };
            var s3 = CrossShell(svc, st, three, maxDays, t, [90, 40, 40], "e7a celownik");
            var p3 = s3.Cards.Select(c => c.Plot).ToArray();
            CrosshairHub.SetMode(CrosshairSync.TimePrice);
            var src = p3[0];
            var at = new Point(src.ActualWidth * 0.62, src.ActualHeight * 0.35);
            src.SimMove(at);
            var tm = src.CrossPublished;
            Need7a(tm is not null, "celownik: wykres pod myszą ogłasza czas");
            Need7a(p3[1].RemoteX is not null && p3[1].RemoteY is not null, "NQ 5m: pionowa + pozioma linia");
            Need7a(p3[2].RemoteX is not null && p3[2].RemoteY is null, "ES 5m: tylko pionowa (inny symbol)");
            var i5 = p3[1].CandleContaining(tm!.Value);
            Need7a(i5 >= 0 && p3[1].CandleTime(i5) <= tm && tm < p3[1].CandleTime(i5) + 300, "NQ 5m: linia na świecy zawierającej czas 1m");
            Do("04-celownik-3-wykresy.png", 1600, 900, () => s3);
            CrosshairHub.SetMode(CrosshairSync.Time);
            src.SimMove(new Point(at.X + 1, at.Y));
            Need7a(p3[1].RemoteX is not null && p3[1].RemoteY is null, "tryb Time: bez linii ceny");
            src.SimLeave();
            Need7a(p3.Skip(1).All(p => p.RemoteX is null && p.RemoteY is null), "mysz poza wykresem: linie znikają");
            CrosshairHub.SetMode(CrosshairSync.TimePrice);
            foreach (var p in p3) CrosshairHub.Unregister(p);

            // ── B: pomiar — 4 wykresy, ruch myszy po pierwszym: czas klatki nakładki (źródło + 3 odbiorców), świece nie są przerysowywane ──
            var four = new ChartLayoutState { Layout = "4", Active = 0, Charts = [ChartSpec.Of("NQ", "1m", "ETH", 0), ChartSpec.Of("NQ", "5m", "ETH", 1), ChartSpec.Of("ES", "5m", "ETH", 2), ChartSpec.Of("ES", "1m", "ETH", 3)] };
            CrashLog.Info("e7a: pomiar — sesja 4 wykresów");
            var s4 = CrossShell(svc, st, four, maxDays, t, [120, 60, 60, 120], "e7a pomiar");
            var p4 = s4.Cards.Select(c => c.Plot).ToArray();
            double Measure(CrosshairSync mode)
            {
                CrosshairHub.SetMode(mode);
                var w = p4[0].ActualWidth - 90; var h = p4[0].ActualHeight * 0.5;
                for (var i = 0; i < 20; i++) p4[0].SimMove(new Point(20 + i * 3, h * 0.6));   // rozgrzewka
                const int N = 400;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < N; i++) p4[0].SimMove(new Point(20 + (i * 7) % w, h * (0.2 + 0.6 * (i % 37) / 37.0)));
                return sw.Elapsed.TotalMilliseconds / N;
            }
            s4.UpdateLayout();
            CrashLog.Info("e7a: pomiar — start");
            var renders0 = CandleChart.ProfFrames; var remote0 = CrosshairHub.RemoteRedraws;
            var off = Measure(CrosshairSync.Off);
            var on = Measure(CrosshairSync.TimePrice);
            s4.UpdateLayout();
            var renders = CandleChart.ProfFrames - renders0; var remote = CrosshairHub.RemoteRedraws - remote0;
            Need7a(remote > 300, $"pomiar: odbiorcy rysowali celownik ({remote})");
            Need7a(renders == 0, $"pomiar: ruch myszy nie przerysował świec ({renders} klatek)");
            Bench.Add(new { name = "crosshair-4charts", msPerMoveOff = Math.Round(off, 3), msPerMoveSync = Math.Round(on, 3), remoteRedraws = remote, candleRedraws = renders });
            CrashLog.Info($"e7a crosshair 4 charts: {off:F3} ms/move off, {on:F3} ms/move sync, remote redraws {remote}, candle redraws {renders}");
            Do("05-celownik-4-wykresy-pomiar.png", 1600, 900, () => s4);
            foreach (var p in p4) CrosshairHub.Unregister(p);
        }
        catch (Exception ex) { CrashLog.Write("e7a checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { MarketTime.SetDisplay(null); CrosshairHub.SetMode(CrosshairSync.TimePrice); }
    }

    /// <summary>Sesja z kilkoma wykresami (bez separatorów i poziomów), widok na czas <paramref name="t"/>; wykresy zapisane w <see cref="CrosshairHub"/> (offscreen nie ma Loaded).</summary>
    private static MainShell CrossShell(ChartDataService svc, SessionStore st, ChartLayoutState layout, int? maxDays, long t, int[] visible, string name)
    {
        var vm = FpSession(svc, st, layout, maxDays, t, name);
        foreach (var c in vm.Charts.Charts)
        {
            foreach (var s in c.Options.Separators.Values) s.Enabled = false;
            foreach (var l in c.Options.Levels.Values) l.Enabled = false;
            c.ChartOptionsChanged();
        }
        var shell = new MainShell { DataContext = vm, Width = 1600, Height = 900 };
        for (var i = 0; i < 2; i++) { shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout(); }
        var k = 0;
        foreach (var card in shell.Cards) { card.Plot.SetView(t, visible[k++ % visible.Length]); CrosshairHub.Register(card.Plot); }
        shell.UpdateLayout();
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(1600, 900, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rtb.Render(shell);   // pierwszy rysunek = geometria klatek
        return shell;
    }
}
