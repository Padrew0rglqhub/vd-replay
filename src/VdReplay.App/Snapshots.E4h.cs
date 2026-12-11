using System.IO;
using System.Windows;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4h (przycisk Footprint view): <c>--snapshots &lt;katalog&gt; --set e4h</c>. Oddalony wykres z CLUSTER, po 1. kliku (liczby), po 2. kliku (identyczny jak pierwszy).</summary>
public static partial class Snapshots
{
    private static void E4hSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4h-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(string sym, string iv, int visible, string name, int clicks, Action<MainShell>? before = null)
        {
            var shell = VaSession(svc, st, maxDays, sym, iv, c => { c.Footprint = new FootprintSettings { Enabled = true }; }, visible, 0, name);
            var plot = shell.ChartCard.Plot;
            plot.BenchRender();   // zastosuj widok z SetView
            before?.Invoke(shell);
            for (var i = 0; i < clicks; i++)
            {
                plot.ToggleClusterView(animate: false);
                plot.BenchRender();
                var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
                if (vm.ClusterViewActive != (i % 2 == 0)) throw new InvalidOperationException("stan przycisku po kliku " + (i + 1) + ": " + vm.ClusterViewActive);
            }
            return shell;
        }
        Do("01-NQ-1m-oddalony-przycisk.png", 1600, 900, () => S("NQ", "1m", 150, "e4h a", 0));
        Do("02-NQ-1m-po-1-kliku.png", 1600, 900, () => S("NQ", "1m", 150, "e4h b", 1));
        Do("03-NQ-1m-po-2-kliku.png", 1600, 900, () => S("NQ", "1m", 150, "e4h c", 2));
        Do("04-ES-5m-po-1-kliku.png", 1600, 900, () => S("ES", "5m", 90, "e4h d", 1));
        Do("05-NQ-1m-kursor-na-swiecy.png", 1600, 900, () => S("NQ", "1m", 150, "e4h e", 1, sh => sh.ChartCard.SetFixedCrosshair(0.55, 0.45)));
        Do("06-okienko-CLUSTER.png", 480, 760, () =>
        {
            var shell = S("NQ", "1m", 150, "e4h f", 1);
            var card = shell.ChartCard.VaToolbar.QuickCard("FOOTPRINT");
            card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
            return new System.Windows.Controls.Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
        });
    }
}
