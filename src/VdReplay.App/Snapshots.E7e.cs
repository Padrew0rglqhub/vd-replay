using System.IO;
using System.Windows;
using System.Windows.Controls;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Depth;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i pomiary e7e (<c>--snapshots &lt;katalog&gt; --set e7e</c>): panel DOM Surface obok wykresu NQ 1m na MNQ 18.08 wokół otwarcia RTH
/// (Heatmap, Bichrome, Monochrome, z Order Book i bez), luka danych 18:06:21–18:06:37 UTC, dzień bez danych (20.08), Quick settings i pełne ustawienia,
/// zapis ustawień w workspace; czas klatki panel + 2 wykresy przy 10× i 300×.
/// </summary>
public static partial class Snapshots
{
    private static void Need7e(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7e: " + what); }

    private static void E7eSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var keepDir = TradingHub.DataDir;
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7e-" + Guid.NewGuid().ToString("N")[..8]);
        TradingHub.DataDir = tmp;
        DepthHub.Sync = true;
        try { E7eBody(svc, maxDays, tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7e checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { TradingHub.DataDir = keepDir; DepthHub.Sync = false; }
    }

    /// <summary>Wykres(y) NQ 1m po lewej, DOM Surface po prawej (id 9).</summary>
    private static ChartLayoutState SurfaceLayout(DomSurfaceSettings? s = null, int charts = 1) => new()
    {
        Active = 0,
        Charts = charts == 1
            ? [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }]
            : [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }, new ChartSpec { Id = 2, Symbol = "NQ", Interval = "5m", Mode = "ETH" }],
        Panels = [new PanelSpec { Id = 9, Kind = PanelSpec.KindDomSurface, Surface = s }],
        Windows = charts == 1
            ? [new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.36, 1), Z = 1 }, new PanelNode { Id = 9, Rect = new PRect(0.36, 0, 0.64, 1), Z = 2 }]
            : [new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.3, 0.5), Z = 1 }, new PanelNode { Id = 2, Rect = new PRect(0, 0.5, 0.3, 0.5), Z = 2 }, new PanelNode { Id = 9, Rect = new PRect(0.3, 0, 0.7, 1), Z = 3 }],
    };

    private static DomSurfaceView SurfaceOf(ShellViewModel vm) =>
        (DomSurfaceView)((Grid)((Border)vm.Charts.Extras.Values.OfType<DomSurfaceViewModel>().Single().View).Child).Children[2];

    private static void E7eBody(ChartDataService svc, int? maxDays, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(tmp, "sessions"));
        var d18 = new DateOnly(2026, 8, 18);
        Need7e(DepthHub.Store.FileFor("MNQ", d18) is not null, "plik księgi MNQ 18.08 (<archive>/ksiega)");

        // ── 1–3: 18.08, 13:45 UTC (09:45 NY): Heatmap, Bichrome, Monochrome ──
        var t = UtcSec(2026, 8, 18, 13, 45, 0);
        var vm = E6Session(svc, store, SurfaceLayout(), maxDays, t, "MNQ 18.08 DOM Surface");
        var svm = vm.Charts.Extras.Values.OfType<DomSurfaceViewModel>().Single();
        DomSurfaceChart? ch = null;
        void Shot(string file)
        {
            Do(file, 1600, 900, () => { var s = E6Shell(vm); s.Cards.First().Plot.SetView(t, 60); ch = SurfaceOf(vm).Chart; return s; });
        }
        Shot("01-surface-heatmap-MNQ-18-08-open.png");
        Need7e(ch!.HasRaster && ch.Note is null, $"heatmapa narysowana (note: {ch.Note})");
        Need7e(ch.LastBook is { Bids.Length: 10, Asks.Length: 10 } b && b.BestBid < b.BestAsk, "księga 10/10 poziomów (DOM levels count) w chwili replaya");
        Need7e(ch.LastBook!.SnapshotUs <= vm.Replay.Clock!.TimeUs, "migawka nie z przyszłości");
        Need7e(ch.LastTradeColumns > 100, $"transakcje z ticków ({ch.LastTradeColumns} kolumn)");
        var v = ch.LastView;
        Need7e(v.BottomPrice <= ch.LastBook.BestBid && ch.LastBook.BestAsk <= v.TopPrice, "AutoCenter: bid/ask w widoku");
        Bench.Add(new { e7e_view = new { msPerPx = v.UsPerPx / 1000, minutes = Math.Round(v.Width * v.UsPerPx / 60e6, 1), top = v.TopPrice, bottom = Math.Round(v.BottomPrice, 2), tradeColumns = ch.LastTradeColumns } });

        svm.Settings.Coloring = Level2Coloring.Bichrome; svm.Touch();
        Shot("02-surface-bichrome.png");
        svm.Settings.Coloring = Level2Coloring.Monochrome; svm.Touch();
        Shot("03-surface-monochrome.png");
        svm.Settings.Coloring = Level2Coloring.Heatmap; svm.Touch();

        // ── 4: bez Order Book, z linią last i Extend DOM levels; przybliżenie (100 ms/px) ──
        svm.Settings.ShowOrderBook = false; svm.Settings.ShowLastLine = true; svm.Settings.ExtendPriceLevels = true; svm.Settings.UsPerPx = 100_000; svm.Settings.PxPerTick = 12; svm.Touch();
        Shot("04-surface-no-order-book-last-line-zoomed.png");
        Need7e(ch!.BookW == 0, "Order Book ukryty");
        svm.Settings.ShowOrderBook = true; svm.Settings.ShowLastLine = false; svm.Settings.ExtendPriceLevels = false; svm.Settings.UsPerPx = DomSurfaceMath.DefaultUsPerPx; svm.Settings.PxPerTick = DomSurfaceMath.DefaultPxPerTick; svm.Touch();

        // ── 5: luki danych księgi 18:06:21–18:07:38 UTC (kilka krótkich), widok 100 ms/px ──
        var tg = UtcSec(2026, 8, 18, 18, 7, 45);
        var vmGap = E6Session(svc, store, SurfaceLayout(new DomSurfaceSettings { UsPerPx = 100_000, PxPerTick = 8 }), maxDays, tg, "MNQ 18.08 gap");
        DomSurfaceChart? chg = null;
        Do("05-surface-data-gap.png", 1600, 900, () => { var s = E6Shell(vmGap); s.Cards.First().Plot.SetView(tg, 60); chg = SurfaceOf(vmGap).Chart; return s; });
        Need7e(chg!.LastGapLabels >= 1, "napis w luce danych");
        Need7e(chg.HasRaster, "heatmapa obok luki");

        // ── 6: dzień bez danych księgi (20.08): napis, transakcje i wolumen zostają ──
        var t20 = UtcSec(2026, 8, 20, 13, 45, 0);
        var vm20 = E6Session(svc, store, SurfaceLayout(), maxDays, t20, "NQ 20.08 no depth");
        DomSurfaceChart? ch20 = null;
        Do("06-surface-no-depth-20-08.png", 1600, 900, () => { var s = E6Shell(vm20); s.Cards.First().Plot.SetView(t20, 60); ch20 = SurfaceOf(vm20).Chart; return s; });
        Need7e(ch20!.Note?.StartsWith("No depth data", StringComparison.Ordinal) == true, "napis „No depth data” (20.08)");
        Need7e(ch20.LastTradeColumns > 100, "20.08: transakcje bez księgi");

        // ── 7: Quick settings i pełne ustawienia ──
        Do("07-surface-quick-settings.png", 380, 560, () =>
            new Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { DomSurfaceView.QuickCard(svm, () => { }) } });
        foreach (var (g, i) in DomSurfaceSettingsView.Groups.Select((g, i) => (g, i)))
            Do($"08-surface-settings-{i + 1}-{g.Replace(' ', '-').ToLowerInvariant()}.png", 760, 560, () => DomSurfaceSettingsWindow.Body(svm, g, out _, () => { }));

        // ── zapis w workspace: ustawienia panelu przechodzą przez ToState / JSON ──
        svm.Settings.Coloring = Level2Coloring.Bichrome; svm.Settings.DomLevelsCount = 15; svm.Touch();
        var json = System.Text.Json.JsonSerializer.Serialize(vm.Charts.ToState());
        var back = System.Text.Json.JsonSerializer.Deserialize<ChartLayoutState>(json)!;
        var ps = back.Panels!.Single(p => p.Kind == PanelSpec.KindDomSurface);
        Need7e(ps.Surface is { Coloring: Level2Coloring.Bichrome, DomLevelsCount: 15 }, "ustawienia DOM Surface w zapisie workspace");
        svm.Settings.Coloring = Level2Coloring.Heatmap; svm.Settings.DomLevelsCount = 10; svm.Touch();

        E7eBench(svc, store, maxDays);
    }

    /// <summary>Czas klatki: panel DOM Surface + 2 wykresy (1m, 5m), 10× i 300× (0,166 i 5 s rynku na klatkę), 600 klatek od 13:35 UTC 18.08.</summary>
    private static void E7eBench(ChartDataService svc, SessionStore store, int? maxDays)
    {
        var t0 = UtcSec(2026, 8, 18, 13, 35, 0);
        var vm = E6Session(svc, store, SurfaceLayout(charts: 2), maxDays, t0, "bench e7e");
        var shell = E6Shell(vm);
        var chart = SurfaceOf(vm).Chart;
        foreach (var (speed, delta) in new[] { (10, 166_667L), (300, 5_000_000L) })
        {
            vm.Replay.MoveForSnapshot(t0 * 1_000_000L);
            vm.Charts.TimeUs = vm.Replay.Clock!.TimeUs;
            foreach (var c in shell.Cards) c.Plot.SetView(t0, 90);
            chart.SetAutoCenter(true);
            shell.UpdateLayout();
            var cards = shell.Cards.ToList();
            cards.ForEach(c => c.BenchRender());
            var first = chart.BenchRender();
            DomSurfaceChart.Rebuilds = 0; DomSurfaceChart.ColumnWrites = 0;
            var clock = vm.Replay.Clock!;
            var frames = new List<double>(600); var surf = new List<double>(600);
            for (var f = 0; f < 600; f++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 100; i++) { var r = clock.Play(delta); if (r.Status != AdvanceStatus.Waiting) break; r.LoadPending(); }
                vm.Charts.TimeUs = clock.TimeUs;
                vm.Charts.NotifyFrame();
                var eng = sw.Elapsed.TotalMilliseconds;
                var s = chart.BenchRender();
                surf.Add(s);
                frames.Add(eng + cards.Sum(c => c.BenchRender()) + s);
            }
            var sorted = frames.OrderBy(x => x).ToArray(); var ss = surf.OrderBy(x => x).ToArray();
            Bench.Add(new Dictionary<string, object>
            {
                [$"e7e_frame_surface_2charts_{speed}x"] = new
                {
                    speed, frames = frames.Count, marketMinutes = Math.Round((clock.TimeUs - t0 * 1_000_000L) / 60e6, 1),
                    msAvg = Math.Round(frames.Average(), 3), msP95 = Math.Round(sorted[(int)(sorted.Length * 0.95)], 3), msMax = Math.Round(sorted[^1], 3),
                    surfaceMsAvg = Math.Round(surf.Average(), 3), surfaceMsP95 = Math.Round(ss[(int)(ss.Length * 0.95)], 3), surfaceFirstMs = Math.Round(first, 2),
                    rasterRebuilds = DomSurfaceChart.Rebuilds, raster = chart.HasRaster, note = chart.Note ?? "", tradeColumns = chart.LastTradeColumns, surfaceW = chart.ActualWidth, columnWrites = DomSurfaceChart.ColumnWrites,
                    workingSetMB = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576,
                },
            });
        }
        vm.Charts.Trading.Close();
    }
}
