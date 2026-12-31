using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty Flow map: <c>--snapshots &lt;katalog&gt; --set flowmap</c> (MNQ, replay w sesji NY i w godzinach Globex, wykres 1m).</summary>
public static partial class Snapshots
{
    private static readonly long FlowNyT = UtcSec(2026, 12, 10, 15, 5, 27);       // 10:05 ET
    private static readonly long FlowGlobexT = UtcSec(2026, 12, 10, 8, 40, 12);   // 03:40 ET (po otwarciu Londynu)

    private static readonly long FlowNyT2 = UtcSec(2026, 12, 10, 16, 35, 12);      // 11:35 ET

    private static MainShell FlowShot(ChartDataService svc, SessionStore store, int? maxDays, long t, int visible, Action<FlowMapSettings> cfg, string name)
    {
        var spec = ChartSpec.Of("MNQ", "1m", "ETH", 0); spec.VaToolbar = true;
        spec.Indicators = new IndicatorSettings(); spec.Indicators.Add(IndicatorRegistry.FlowMap); cfg(spec.Indicators.FlowMap);   // jak dodanie z menu Indicators
        var shell = new MainShell { DataContext = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, t, name) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(t, visible, 0);
        var plot = shell.ChartCard.Plot;
        for (var i = 0; i < 1200; i++)
        {
            plot.BenchRender();
            if (plot.FlowResultNow is { Pending: false }) break;
            Thread.Sleep(100); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }
        plot.BenchRender();
        if (name.Contains("flip") && plot.FlowResultNow is { Flips.Count: > 0 }) { plot.FlowSelectFirstFlip(); plot.BenchRender(); }
        var rr = plot.FlowResultNow;
        Bench.Add(new
        {
            flowmap = name, levels = plot.FlowLevelsDrawn, groups = plot.FlowGroupsDrawn, zones = plot.FlowZonesDrawn, pending = plot.FlowPending, computations = plot.FlowComputations,
            marks = rr?.Marks.Select(m => m.Text + "@" + m.Time).ToArray(), marksDrawn = plot.FlowMarksDrawn, flips = rr?.Flips.Count ?? 0, flipsDrawn = plot.FlowFlipsDrawn,
            meter = rr?.Meter?.Label, plan = rr?.Plan is { } pl ? $"LS{pl.LS} SS{pl.SS} dir{pl.Dir} done{pl.Done}" : null, coach = plot.FlowCoachTag, last = rr?.Last,
        });
        return shell;
    }

    private static void FlowSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-flow-" + Guid.NewGuid().ToString("N")[..8]));
        Do("Flow-NY-1m-default.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT, 240, _ => { }, "NY default"));
        Do("Flow-NY-1m-plan.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT, 240, s => { s.PlanLevels = "25850 LONG above, 25700 SHORT T1"; s.MinStars = 1; }, "NY plan"));
        // taśma, miernik i flipy: progi obniżone, żeby cokolwiek się pojawiło na krótkim odcinku; trener z planem dobranym do ceny z wykresu
        void Loose(FlowMapSettings s) { s.AlertStars = 1; s.ExtremeStars = 1; s.SigMin = 1; s.MinStars = 1; s.FlipPct = 70; s.FlipMin = 40; }
        Do("Flow-NY-1m-tape.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT2, 240, Loose, "NY tape"));
        Do("Flow-NY-1m-flip-detail.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT2, 240, s => { Loose(s); s.ShowCoach = false; }, "NY flip detail"));
        // plan dobrany do ceny z tej minuty (MNQ ~26410): long 26370-26380, short pod 26450
        Do("Flow-NY-1m-coach.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT2, 240, s =>
        {
            Loose(s); s.PlanDate = "2026-12-10"; s.PLongLo = 26370; s.PLongHi = 26380; s.PLongT1 = 26440; s.PLongT2 = 26470; s.PShortTrig = 26450; s.PShortT1 = 26400; s.PShortT2 = 26370;
        }, "NY coach"));
        Do("Flow-NY-1m-coach-noplan.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowNyT, 240, _ => { }, "NY no plan"));
        Do("Flow-Globex-1m-default.png", 1600, 900, () => FlowShot(svc, store, maxDays, FlowGlobexT, 240, _ => { }, "Globex default"));
    }
}
