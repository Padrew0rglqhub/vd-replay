using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Depth;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty i pomiary e7d (<c>--snapshots &lt;katalog&gt; --set e7d</c>): heatmapa księgi MNQ na NQ 1m 18.08 wokół otwarcia (zwykły widok i przybliżenie
/// z wycinkami po ~1–2 s), osobne kolory bid/ask, okienko ustawień, DOM z Bid size / Ask size, dzień bez danych; czas klatki z heatmapą i bez
/// (1 i 4 wykresy, 10× / 60× / 300×), RAM. Dane księgi czytane w miejscu (<archive>/ksiega), sesje w katalogu tymczasowym.
/// </summary>
public static partial class Snapshots
{
    private static void Need7d(bool ok, string what) { if (!ok) throw new InvalidOperationException("e7d: " + what); }

    private static void E7dSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var keepDir = TradingHub.DataDir;
        var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-e7d-" + Guid.NewGuid().ToString("N")[..8]);
        TradingHub.DataDir = tmp;
        DepthHub.Sync = true;
        try { E7dBody(svc, maxDays, tmp, Do); }
        catch (Exception ex) { CrashLog.Write("e7d checks", ex); Do("CHECK-FAILED.png", 8, 8, () => throw ex); }
        finally { TradingHub.DataDir = keepDir; DepthHub.Sync = false; }
    }

    private static ChartSpec HeatSpec(int id, string iv, int slot, bool heat, HeatmapSettings? hs = null) => new()
    {
        Id = id, Symbol = "NQ", Interval = iv, Mode = "ETH", Slot = slot,
        Indicators = new IndicatorSettings { Heatmap = heat, Heat = hs ?? new HeatmapSettings() },
    };

    private static void E7dBody(ChartDataService svc, int? maxDays, string tmp, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        ChartCardView.NoPopups = true;
        var store = new SessionStore(Path.Combine(tmp, "sessions"));
        var depth = DepthHub.Store;
        var d18 = new DateOnly(2026, 8, 18);
        Need7d(depth.FileFor("MNQ", d18) is not null, "plik księgi MNQ 18.08 (<archive>/ksiega)");
        var ws0 = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var day = depth.Load("MNQ", d18)!;
        var loadMs = sw.ElapsedMilliseconds;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var ws1 = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
        Bench.Add(new { e7d_depth_day = new { day = "2026-08-18", rows = day.Rows, snapshots = day.Count, gaps = day.Gaps.Length, loadMs, arraysMB = Math.Round(day.Bytes / 1048576.0, 1), workingSetDeltaMB = Math.Round((ws1 - ws0) / 1048576.0, 1) } });
        Need7d(day.At(UtcSec(2026, 8, 18, 18, 6, 30) * 1_000_000L) is null, "luka 18:06:21–18:06:37 = pusto");

        // ── 1: NQ 1m, 18.08, ~20 min po otwarciu RTH (13:30 UTC = 09:30 NY) ──
        var t = UtcSec(2026, 8, 18, 13, 52, 0);
        var vm = E6Session(svc, store, new ChartLayoutState { Charts = [HeatSpec(1, "1m", 0, true)] }, maxDays, t, "NQ 18.08 heatmap");
        MainShell? shell = null;
        Do("01-heatmap-NQ-1m-18-08-open.png", 1600, 900, () => { shell = E6Shell(vm); shell.Cards.First().Plot.SetView(t, 70); return shell; });
        var plot = shell!.Cards.First().Plot;
        Need7d(plot.HeatHasImage && plot.HeatNote is null, $"heatmapa narysowana (note: {plot.HeatNote})");

        // ── 2: przybliżenie (najniższy interwał = 1m; świeca 60 px = 16 wycinków po ~4 s) ──
        Do("02-heatmap-NQ-1m-zoomed-in.png", 1600, 900, () => { var s = E6Shell(vm); s.Cards.First().Plot.SetView(t, 7, 30); return s; });

        // ── 3: osobne kolory bid/ask, ukryte małe zlecenia ──
        var ind = vm.Charts.Active.Indicators;
        ind.Heat.Sides = HeatSides.Separate; ind.Heat.MinSize = 15; ind.Heat.Opacity = 90;
        vm.Charts.Active.IndicatorsChanged();
        Do("03-heatmap-separate-bid-ask-min15.png", 1600, 900, () => { var s = E6Shell(vm); s.Cards.First().Plot.SetView(t, 70); return s; });
        ind.Heat.Sides = HeatSides.Combined; ind.Heat.MinSize = 0; ind.Heat.Opacity = 85;
        vm.Charts.Active.IndicatorsChanged();

        // ── 4: okienko ustawień (zębatka w legendzie) ──
        Do("04-heatmap-settings.png", 360, 640, () =>
        {
            var card = IndicatorViews.Settings(vm.Charts.Active, IndicatorRegistry.Heatmap);
            return new System.Windows.Controls.Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
        });
        Do("04b-indicator-picker.png", 380, 560, () =>
        {
            var card = IndicatorViews.Picker(vm.Charts.Active);
            return new System.Windows.Controls.Grid { Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
        });

        // ── 5: DOM z Bid size / Ask size (stan księgi w chwili replaya) ──
        var tDom = UtcSec(2026, 8, 18, 14, 35, 0);
        var lay = TradingLayout(dom: true);
        lay.Charts[0].Indicators = new IndicatorSettings { Heatmap = true };
        var vmDom = E6Session(svc, store, lay, maxDays, tDom, "NQ 18.08 DOM book");
        var dom = vmDom.Charts.Extras.Values.OfType<DomViewModel>().Single();
        DomLadder? lad = null;
        Do("05-dom-bid-ask-size.png", 1600, 900, () =>
        {
            var s = E6Shell(vmDom);
            s.Cards.First().Plot.SetView(tDom, 40);
            lad = ((DomPanelView)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)dom.View).Child).Children[2]).Ladder;
            lad.UpdateLayout();
            return s;
        });
        Need7d(lad?.LastBook is { Bids.Length: 20, Asks.Length: 20 } b && b.BestBid < b.BestAsk, "DOM: księga 20/20 poziomów w chwili replaya");
        Need7d(lad!.LastBook!.SnapshotUs <= vmDom.Replay.Clock!.TimeUs, "DOM: migawka nie z przyszłości");
        vmDom.Charts.Trading.Close();

        // ── 6: dzień bez danych księgi (20.08) ──
        var t20 = UtcSec(2026, 8, 20, 13, 52, 0);
        var vm20 = E6Session(svc, store, new ChartLayoutState { Charts = [HeatSpec(1, "1m", 0, true)] }, maxDays, t20, "NQ 20.08 no depth");
        MainShell? s20 = null;
        Do("06-no-depth-data-20-08.png", 1600, 900, () => { s20 = E6Shell(vm20); s20.Cards.First().Plot.SetView(t20, 70); return s20; });
        Need7d(s20!.Cards.First().Plot.HeatNote?.StartsWith("No depth data", StringComparison.Ordinal) == true, "adnotacja „No depth data” (20.08)");

        E7dBench(svc, store, maxDays);
    }

    /// <summary>Czas klatki z heatmapą i bez: 1 i 4 wykresy, 10× / 60× / 300× (60 kl./s → 0,166 / 1 / 5 s rynku na klatkę), 600 klatek, start 13:35 UTC 18.08.</summary>
    private static void E7dBench(ChartDataService svc, SessionStore store, int? maxDays)
    {
        var t0 = UtcSec(2026, 8, 18, 13, 35, 0);
        foreach (var charts in new[] { 1, 4 })
            foreach (var heat in new[] { false, true })
            {
                var st = charts == 1
                    ? new ChartLayoutState { Charts = [HeatSpec(1, "1m", 0, heat)] }
                    : new ChartLayoutState { Layout = "4", Charts = [HeatSpec(1, "1m", 0, heat), HeatSpec(2, "5m", 1, heat), HeatSpec(3, "1m", 2, heat), HeatSpec(4, "15m", 3, heat)] };
                var vm = E6Session(svc, store, st, maxDays, t0, $"bench {charts} heat {heat}");
                var shell = E6Shell(vm);
                foreach (var (speed, delta) in new[] { (10, 166_667L), (60, 1_000_000L), (300, 5_000_000L) })
                {
                    vm.Replay.MoveForSnapshot(t0 * 1_000_000L);
                    foreach (var c in shell.Cards) c.Plot.SetView(t0, 90);
                    shell.UpdateLayout();
                    var cards = shell.Cards.ToList();
                    cards.ForEach(c => c.BenchRender());   // pierwsza klatka: widok + pełny raster (osobno niżej)
                    CandleChart.HeatBuilds = 0; CandleChart.HeatUpdates = 0;
                    var clock = vm.Replay.Clock!;
                    var frames = new List<double>(600);
                    for (var f = 0; f < 600; f++)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        for (var i = 0; i < 100; i++) { var r = clock.Play(delta); if (r.Status != AdvanceStatus.Waiting) break; r.LoadPending(); }
                        vm.Charts.NotifyFrame();
                        var eng = sw.Elapsed.TotalMilliseconds;
                        frames.Add(eng + cards.Sum(c => c.BenchRender()));
                    }
                    var sorted = frames.OrderBy(x => x).ToArray();
                    var proc = System.Diagnostics.Process.GetCurrentProcess();
                    Bench.Add(new Dictionary<string, object>
                    {
                        [$"e7d_frame_{charts}chart_{(heat ? "heat" : "noheat")}_{speed}x"] = new
                        {
                            charts, heat, speed, frames = frames.Count, marketMinutes = Math.Round((clock.TimeUs - t0 * 1_000_000L) / 60e6, 1),
                            msAvg = Math.Round(frames.Average(), 3), msP95 = Math.Round(sorted[(int)(sorted.Length * 0.95)], 3), msMax = Math.Round(sorted[^1], 3),
                            heatFullBuilds = CandleChart.HeatBuilds, heatColumnUpdates = CandleChart.HeatUpdates,
                            workingSetMB = proc.WorkingSet64 / 1048576, depthLoadedMB = Math.Round(DepthHub.Store.LoadedBytes / 1048576.0, 1),
                            heatRasterMB = Math.Round(cards.Sum(c => c.Plot.HeatBytes) / 1048576.0, 1),
                        },
                    });
                }
                // pełne przeliczenie rastra (zmiana zakresu): średnio z 20 przesunięć widoku o ekran
                if (heat)
                {
                    var p = shell.Cards.First().Plot;
                    var b0 = CandleChart.HeatBuilds; var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (var k = 0; k < 20; k++) { p.SetView(t0 + (k % 2 == 0 ? 600 : 2700), 20); p.BenchRender(); }
                    Bench.Add(new { e7d_full_raster = new { charts, builds = CandleChart.HeatBuilds - b0, msPerViewChange = Math.Round(sw.Elapsed.TotalMilliseconds / 20, 2) } });
                }
                vm.Charts.Trading.Close();
            }
    }
}
