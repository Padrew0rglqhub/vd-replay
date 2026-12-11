using System.IO;
using System.Windows;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 5c: oddalony wykres 1m (2 000 i 20 000 świec, domyślne separatory i poziomy, Volume) — ten sam plik z kodu przed i po poprawce lagu ma wyglądać tak samo.</summary>
public static partial class Snapshots
{
    private static void E5cZoomShots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do, string prefix)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5c-" + Guid.NewGuid().ToString("N")[..8]));
        var t = UtcSec(2026, 8, 20, 13, 52, 27);
        var defaults = new ChartOptions();
        foreach (var visible in new[] { 2000, 20000 })
            Do($"{prefix}-oddalony-1m-{visible}.png", 1600, 900, () =>
            {
                var s = OptSession(svc, st, maxDays, t, visible, o =>
                {
                    foreach (var (k, v) in defaults.Separators) o.Separators[k].Enabled = v.Enabled;
                    foreach (var (k, v) in defaults.Levels) o.Levels[k].Enabled = v.Enabled;
                }, "oddalenie " + visible, "1m");
                var vm = ((ShellViewModel)s.DataContext).Charts.Active;
                vm.Indicators.Volume = true; vm.IndicatorsChanged();
                foreach (var card in s.Cards) card.Plot.SetView(t, visible);
                return s;
            });
    }
}
