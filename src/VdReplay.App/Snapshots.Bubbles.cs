using System.IO;
using System.Windows;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty Order bubbles: <c>--snapshots &lt;katalog&gt; --set bubbles</c> (MNQ, replay w środku sesji NY).</summary>
public static partial class Snapshots
{
    private static readonly long BubblesT = UtcSec(2026, 12, 10, 15, 5, 27);

    private static MainShell BubblesSession(ChartDataService svc, SessionStore store, int? maxDays, string iv, int visible, Action<OrderBubbleSettings> cfg, string name)
    {
        var spec = ChartSpec.Of("MNQ", iv, "ETH", 0); spec.VaToolbar = true;
        spec.Va = new VaSettings(); spec.Va.Bubbles.Enabled = true; cfg(spec.Va.Bubbles);
        var shell = new MainShell { DataContext = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, BubblesT, name) };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(BubblesT, visible, 0);
        var plot = shell.ChartCard.Plot;
        for (var i = 0; i < 200 && (plot.BenchRender() >= 0) && plot.BubblesDrawn == 0; i++) { Thread.Sleep(100); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
        plot.BenchRender();
        Bench.Add(new { bubbles = name, drawn = shell.ChartCard.Plot.BubblesDrawn, ticksScanned = shell.ChartCard.Plot.BubbleTicksScanned });
        return shell;
    }

    private static void BubblesSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-bubbles-" + Guid.NewGuid().ToString("N")[..8]));
        Do("Bubbles-1m-glossy.png", 1600, 900, () => BubblesSession(svc, store, maxDays, "1m", 60, _ => { }, "1m glossy"));
        Do("Bubbles-1m-low-min-flat.png", 1600, 900, () => BubblesSession(svc, store, maxDays, "1m", 40, s => { s.MinSize = 15; s.Style = BubbleStyle.Flat; }, "1m flat min15"));
        Do("Bubbles-1m-ring-absorbed-only.png", 1600, 900, () => BubblesSession(svc, store, maxDays, "1m", 60, s => { s.MinSize = 20; s.Style = BubbleStyle.Ring; s.ShowMode = BubbleShow.AbsorbedOnly; }, "1m ring absorbed"));
        Do("Bubbles-1000V-glossy.png", 1600, 900, () => BubblesSession(svc, store, maxDays, "1000V", 60, _ => { }, "1000V glossy"));
    }
}
