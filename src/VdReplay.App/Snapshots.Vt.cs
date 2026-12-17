using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;
using VdReplay.App.Views;

namespace VdReplay.App;

/// <summary>Zrzuty i pomiary świec V/T (zestaw <c>--set vt</c>): podgląd poza sesją z doczytywaniem w lewo oraz sesja replaya.</summary>
public static partial class Snapshots
{
    private static void Pump(Func<bool> until, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!until() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Thread.Sleep(2);
        }
    }

    private static readonly long VtFlowT = UtcSec(2026, 8, 20, 14, 5, 27);   // 10:05 w Nowym Jorku, kursor w środku świecy

    /// <summary>Sesja replaya z jednym wykresem: footprint + Delta + CVD + Big trades, widok na kursorze.</summary>
    private static MainShell VtFlowSession(ChartDataService svc, SessionStore store, int? maxDays, string iv, int visible, double priceSpan, bool fp, bool panes, bool big, string name)
    {
        var spec = ChartSpec.Of("MNQ", iv, "ETH", 0); spec.VaToolbar = true;
        spec.Footprint = new FootprintSettings { Enabled = fp, CustomStep = 1 };
        if (panes) spec.Indicators = new IndicatorSettings { Delta = true, Cvd = true };
        spec.Va = new VaSettings();
        if (big) { spec.Va.Power[0].Enabled = true; spec.Va.Power[0].TotalVolume = 2000; }
        var shell = new MainShell { DataContext = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, VtFlowT, name) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(VtFlowT, visible, priceSpan);
        return shell;
    }

    private static void VtFlowSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-vtflow-" + Guid.NewGuid().ToString("N")[..8]));
        foreach (var iv in new[] { "1000V", "500T" })
        {
            Do($"VtFlow-{iv}-footprint-delta-cvd.png", 1600, 900, () => VtFlowSession(svc, store, maxDays, iv, 9, 20, true, true, false, "vt flow near"));
            Do($"VtFlow-{iv}-zoomed-out.png", 1600, 900, () =>
            {
                var shell = VtFlowSession(svc, store, maxDays, iv, 160, 0, true, true, true, "vt flow far");
                var plot = shell.ChartCard.Plot;
                plot.BenchRender();
                var t = new List<double>(); for (var i = 0; i < 6; i++) t.Add(plot.BenchRender());
                Bench.Add(new { vt = iv, what = "zoomed out 160 candles: footprint+Delta+CVD+Big trades", renderMs = t.OrderBy(x => x).ElementAt(3) });
                return shell;
            });
            if (iv == "1000V")
                Do("VtFlow-1000V-cluster-view.png", 1600, 900, () =>
                {
                    var shell = VtFlowSession(svc, store, maxDays, iv, 150, 0, true, false, false, "vt flow cluster");
                    var plot = shell.ChartCard.Plot;
                    plot.BenchRender();
                    plot.ToggleClusterView(animate: false); plot.BenchRender();
                    return shell;
                });
            Do($"VtFlow-{iv}-big-trades.png", 1600, 900, () => VtFlowSession(svc, store, maxDays, iv, 70, 0, false, false, true, "vt flow big"));
        }
        // średnie przybliżenie (komórki footprintu rysowane): V/T i 1m, te same narzędzia
        foreach (var iv in new[] { "1000V", "500T", "1m" })
            Do($"VtFlow-{iv}-mid-zoom.png", 1600, 900, () =>
            {
                var shell = VtFlowSession(svc, store, maxDays, iv, 35, 0, true, true, true, "vt flow mid");
                var plot = shell.ChartCard.Plot;
                plot.BenchRender();
                var t = new List<double>(); for (var i = 0; i < 6; i++) t.Add(plot.BenchRender());
                Bench.Add(new { vt = iv, what = "35 candles: footprint+Delta+CVD+Big trades", renderMs = t.OrderBy(x => x).ElementAt(3) });
                return shell;
            });
        // porównanie: te same narzędzia na świecach 1m
        Do("VtFlow-1m-zoomed-out-reference.png", 1600, 900, () =>
        {
            var shell = VtFlowSession(svc, store, maxDays, "1m", 160, 0, true, true, true, "vt flow ref");
            var plot = shell.ChartCard.Plot;
            plot.BenchRender();
            var t = new List<double>(); for (var i = 0; i < 6; i++) t.Add(plot.BenchRender());
            Bench.Add(new { vt = "1m", what = "zoomed out 160 candles: footprint+Delta+CVD+Big trades (reference)", renderMs = t.OrderBy(x => x).ElementAt(3) });
            return shell;
        });
    }

    /// <summary>Sesja replaya z jednym wykresem i narzędziami VA ustawionymi przez <paramref name="va"/> (profile, VWAP, statystyki, histogram na V/T i 1m).</summary>
    private static MainShell VtVaSession(ChartDataService svc, SessionStore store, int? maxDays, string iv, int visible, double priceSpan, Action<VaSettings> va, bool footprint, string name)
    {
        var spec = ChartSpec.Of("MNQ", iv, "ETH", 0); spec.VaToolbar = true;
        spec.Footprint = new FootprintSettings { Enabled = footprint, CustomStep = 1 };
        spec.Va = new VaSettings(); va(spec.Va);
        var shell = new MainShell { DataContext = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, VtFlowT, name) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(VtFlowT, visible, priceSpan);
        return shell;
    }

    private static void VtVaSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-vtva-" + Guid.NewGuid().ToString("N")[..8]));
        var sets = new (string Name, int Vis, Action<VaSettings> Va)[]
        {
            ("profiles", 120, v =>
            {
                v.Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.VisibleRange], Field = VaField.Volume };
                v.Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Today], Field = VaField.Delta };
                v.Steps[0].Enabled = true;
                v.CustomProfiles.Add(new CustomProfile { Id = v.NextId(), FromSec = VtFlowT - 25 * 60, ToSec = VtFlowT - 10 * 60 });
            }),
            ("vwap", 160, v =>
            {
                v.Vwaps[0].Enabled = true; v.Vwaps[0].Unit = VaUnit.Days; v.Vwaps[0].ShowLabel = true;
                v.Vwaps[1].Enabled = true; v.Vwaps[1].ShowStd = false; v.Vwaps[1].Rolling = true; v.Vwaps[1].RollingPeriod = 30;
                v.CustomVwaps.Add(new CustomVwap { Id = v.NextVwapId(), LeftSec = VtFlowT - 20 * 60, RightSec = VtFlowT });
            }),
            ("stats-histogram", 60, v =>
            {
                v.TimeStats.Enabled = true; v.TimeStats.Columns = [StatCol.Trades, StatCol.Volume, StatCol.Delta, StatCol.DeltaPercent, StatCol.CumulativeDelta];
                v.TimeHist.Enabled = true; v.TimeHist.Field = VaField.Delta;
            }),
        };
        foreach (var iv in new[] { "1000V", "500T", "1m" })
            foreach (var (name, vis, va) in sets)
                Do($"VtVa-{iv}-{name}.png", 1600, 900, () =>
                {
                    var shell = VtVaSession(svc, store, maxDays, iv, vis, 0, va, false, "vt va " + name);
                    var plot = shell.ChartCard.Plot;
                    plot.BenchRender();
                    var t = new List<double>(); for (var i = 0; i < 6; i++) t.Add(plot.BenchRender());
                    Bench.Add(new { vtVa = iv, what = name + ", " + vis + " candles", renderMs = t.OrderBy(x => x).ElementAt(3) });
                    return shell;
                });
    }

    private static void VtSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        VtFlowSnapshots(svc, maxDays, Do);
        VtVaSnapshots(svc, maxDays, Do);
        foreach (var ivText in new[] { "1000V", "500T" })
        {
            // podgląd poza sesją: pierwsze otwarcie, potem przewijanie w lewo (doczytywanie dni)
            Do($"Vt-preview-{ivText}.png", 1600, 900, () =>
            {
                var ws = new ChartWorkspace(svc, new AppSettings { ChartSymbol = "MNQ", ChartInterval = ivText, ChartSession = "ETH" });
                var vm = ws.Active;
                vm.LoadSync(maxDays, aggregate: false);
                var shell = new MainShell { DataContext = new ShellViewModel(ws) };
                shell.Width = 1600; shell.Height = 900;
                shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
                var sw = Stopwatch.StartNew();
                vm.ReaggregateForSnapshot();
                Pump(() => vm.CandleCount > 0, 120_000);
                var first = sw.ElapsedMilliseconds; var n0 = vm.CandleCount;
                shell.ChartCard.BenchRender();
                var times = new List<long>();
                for (var step = 0; step < 4; step++)
                {
                    var before = vm.VtPrepended;
                    shell.ChartCard.Chart.BenchPanBy(vm.CandleCount);   // do lewego końca danych
                    sw.Restart();
                    shell.ChartCard.BenchRender();
                    Pump(() => vm.VtPrepended > before, 60_000);
                    times.Add(sw.ElapsedMilliseconds);
                    shell.ChartCard.BenchRender();
                }
                Bench.Add(new { vt = ivText, what = "preview (no session)", firstOpenMs = first, candlesAtOpen = n0, olderDaysMs = times, candlesAfter = vm.CandleCount, prepended = vm.VtPrepended, canLoadMore = vm.CanLoadOlder });
                return shell;
            });

            // sesja replaya: otwarcie, cofnięcie krokiem i przytrzymaniem
            Do($"Vt-replay-{ivText}.png", 1600, 900, () =>
            {
                var tmp = Path.Combine(Path.GetTempPath(), "vdr-snap-vt-" + Guid.NewGuid().ToString("N")[..8]);
                var sstore = new SessionStore(tmp);
                var sw = Stopwatch.StartNew();
                var vm = ReplayVm(svc, sstore, "MNQ", ChartInterval.Parse(ivText), SessionMode.Eth, maxDays);
                var open = sw.ElapsedMilliseconds;
                var chart = vm.Charts.Active;
                var n0 = chart.CandleCount;
                vm.Replay!.MoveForSnapshot(vm.Charts.TimeUs + 3 * 3600_000_000L);   // 3 h do przodu (tick po tiku), potem kroki wstecz
                var n1 = chart.CandleCount;
                var back = new List<double>();
                for (var i = 0; i < 20; i++)
                {
                    sw.Restart();
                    vm.Replay.StepBackForSnapshot();
                    back.Add(sw.Elapsed.TotalMilliseconds);
                }
                var shell = new MainShell { DataContext = vm };
                Bench.Add(new { vt = ivText, what = "replay session", openMs = open, candlesAtOpen = n0, candlesAfter3h = n1, stepBackMs = back.OrderBy(x => x).ElementAt(10), stepBackMaxMs = back.Max(), candlesAfter = chart.CandleCount });
                return shell;
            });
        }
    }
}
