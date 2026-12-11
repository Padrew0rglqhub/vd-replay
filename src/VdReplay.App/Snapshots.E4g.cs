using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4g (własna kolejność wierszy Time statistics): <c>--snapshots &lt;katalog&gt; --set e4g</c>.</summary>
public static partial class Snapshots
{
    private static void E4gSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4g-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(Action<VaSettings> cfg, string name) => VaSession(svc, st, maxDays, "NQ", "5m", c =>
        {
            c.Va = new VaSettings(); c.Va.TimeStats.Enabled = true;
            c.Va.TimeStats.Columns = [StatCol.Trades, StatCol.Volume, StatCol.BuyVolume, StatCol.SellVolume, StatCol.Delta, StatCol.DeltaPercent, StatCol.MaxDelta];
            cfg(c.Va);
        }, 90, 0, name);
        void Custom(VaSettings v)
        {
            v.TimeStats.Move(StatCol.Delta, 0); v.TimeStats.Move(StatCol.DeltaPercent, 1); v.TimeStats.Move(StatCol.MaxDelta, 2); v.TimeStats.Move(StatCol.Volume, 5);
        }
        FrameworkElement Quick(MainShell shell, bool dropHint)
        {
            var card = shell.ChartCard.VaToolbar.QuickCard("TIME STATISTICS");
            card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
            return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
        }
        Do("01-okienko-lista-zmieniona-kolejnosc.png", 480, 720, () => Quick(S(Custom, "okienko"), false));
        Do("02-wykres-wlasna-kolejnosc.png", 1600, 900, () => S(Custom, "wykres wlasny"));
        Do("03-wykres-po-resecie.png", 1600, 900, () => S(v => { Custom(v); v.TimeStats.ResetOrder(); }, "wykres reset"));
        Do("04-okno-ustawien-lista.png", 804, 760, () => VaSettingsCard(svc, "Time statistics", vm => { vm.Va.TimeStats.Enabled = true; Custom(vm.Va); }));
    }
}
