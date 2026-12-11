using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4k (ustawienie History narzędzi): <c>--snapshots &lt;katalog&gt; --set e4k</c>.</summary>
public static partial class Snapshots
{
    private static void E4kSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4k-" + Guid.NewGuid().ToString("N")[..8]));

        // wykres: footprint z History 4 h, starsze świece bez komórek; granica w widoku
        MainShell Fp(string iv, int visible, double span, string name, Action<ChartSpec>? more = null)
        {
            var shell = VaSession(svc, st, maxDays, "NQ", iv, c => { c.Footprint = new FootprintSettings { Enabled = true, ConvertToCandles = false }; more?.Invoke(c); }, visible, span, name);
            var plot = shell.ChartCard.Plot;
            plot.BenchRender();
            for (var i = 0; i < 400 && plot.BenchRender() >= 0 && plot.FootprintPending; i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            plot.BenchRender();
            return shell;
        }
        Do("01-wykres-granica-footprintu-4h.png", 1600, 900, () => Fp("5m", 80, 0, "e4k a"));
        Do("02-wykres-granica-footprintu-4h-wiecej-narzedzi.png", 1600, 900, () => Fp("5m", 80, 0, "e4k b", c =>
        {
            c.Va = new VaSettings(); c.Va.Vwaps[0].Enabled = true; c.Va.Steps[0].Enabled = true; c.Va.Steps[0].Unit = VaUnit.Hours; c.Va.Steps[0].Value = 4;
            c.Va.TimeStats.Enabled = true; c.Va.TimeStats.Columns = [StatCol.Volume, StatCol.Delta]; c.Va.TimeStats.History = HistorySpan.Hours(4);
            c.Indicators = new IndicatorSettings { Delta = true, History = HistorySpan.Hours(4) };
        }));
        Do("03-okienko-CLUSTER-History.png", 480, 780, () =>
        {
            var shell = Fp("5m", 80, 0, "e4k c");
            var card = shell.ChartCard.VaToolbar.QuickCard("FOOTPRINT");
            card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
            return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
        });
        Do("04-okno-ustawien-Step-profile-1-History.png", 804, 486, () => VaSettingsCard(svc, "Step profile #1", vm => vm.Va.Steps[0].Enabled = true));
        foreach (var tool in new[] { "STEP PROFILE", "BIG TRADES", "VWAP", "TIME STATISTICS", "TIME HISTOGRAM" })
            Do("05-okienko-" + tool.Replace(' ', '-') + "-History.png", 480, tool is "TIME STATISTICS" ? 700 : 620, () =>
            {
                var shell = VaSession(svc, st, maxDays, "NQ", "5m", c => { c.Va = new VaSettings(); c.Va.Steps[0].Enabled = true; c.Va.Vwaps[0].Enabled = true; c.Va.Power[0].Enabled = true; c.Va.TimeStats.Enabled = true; c.Va.TimeHist.Enabled = true; }, 60, 0, "e4k " + tool);
                var card = shell.ChartCard.VaToolbar.QuickCard(tool);
                card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
                return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
            });
        // pole History z włączonym „All” (liczba i jednostka wyszarzone) w oknie zębatka Big trades #1
        Do("06-okno-ustawien-Power-trades-1-History-All.png", 804, 486, () => VaSettingsCard(svc, "Big trades #1", vm => { vm.Va.Power[0].Enabled = true; vm.Va.Power[0].History = HistorySpan.Unlimited(); }));
    }
}
