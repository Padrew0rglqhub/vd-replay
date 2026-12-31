using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty Profile levels: <c>--snapshots &lt;katalog&gt; --set profiles</c> (MNQ, replay w środku sesji NY, kilka dni wstecz z archiwum).</summary>
public static partial class Snapshots
{
    private static readonly long ProfLevelsT = UtcSec(2026, 12, 10, 15, 5, 27);

    private static MainShell ProfLevelsSession(ChartDataService svc, SessionStore store, int? maxDays, string iv, int visible, Action<ProfileLevelsSettings> cfg, string name)
    {
        var spec = ChartSpec.Of("MNQ", iv, "ETH", 0); spec.VaToolbar = true;
        spec.Indicators = new IndicatorSettings(); spec.Indicators.Add(IndicatorRegistry.ProfileLevels); cfg(spec.Indicators.ProfileLevels);   // jak dodanie z menu Indicators
        var shell = new MainShell { DataContext = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, ProfLevelsT, name) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(ProfLevelsT, visible, 0);
        var plot = shell.ChartCard.Plot;
        // dni z archiwum wczytują się po jednym w tle: czekamy, aż model skończy (max ~2 min)
        for (var i = 0; i < 1200; i++)
        {
            plot.BenchRender();
            if (plot.LevelsResult is { Pending: false }) break;
            Thread.Sleep(100); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }
        plot.BenchRender();
        Bench.Add(new { levels = name, views = plot.LevelViewsDrawn, marks = plot.LevelMarksDrawn, pending = plot.LevelsPending, computations = plot.LevelComputations });
        return shell;
    }

    private static void LevelsSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-levels-" + Guid.NewGuid().ToString("N")[..8]));
        Do("Levels-5m-default.png", 1600, 900, () => ProfLevelsSession(svc, store, maxDays, "5m", 300, _ => { }, "5m default"));
        Do("Levels-15m-default.png", 1600, 900, () => ProfLevelsSession(svc, store, maxDays, "15m", 260, _ => { }, "15m default"));
        Do("Levels-1m-all-histograms.png", 1600, 900, () => ProfLevelsSession(svc, store, maxDays, "1m", 800, s => { s.HistPrevDay = true; s.HistCurDay = true; s.CurWeek = true; s.PrevOvernight = true; s.Custom = true; s.MaxNodes = 2; }, "1m histograms"));
        Do("Levels-1000V-default.png", 1600, 900, () => ProfLevelsSession(svc, store, maxDays, "1000V", 300, _ => { }, "1000V default"));
    }
}
