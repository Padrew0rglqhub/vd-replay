using System.IO;
using System.Windows;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4e (profile Left/Right liczone od ostatnich danych, nie od widoku): <c>--snapshots &lt;katalog&gt; --set e4e</c>. Ten sam wykres, dwa przewiniecia — profile maja byc identyczne.</summary>
public static partial class Snapshots
{
    private static void E4eSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4e-" + Guid.NewGuid().ToString("N")[..8]));
        void Cfg(ChartSpec c) => c.Va = new VaSettings
        {
            Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30, VaPeriod.Today], Field = VaField.Volume },
            Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30, VaPeriod.Today], Field = VaField.Volume },
        };
        FrameworkElement Scrolled(long endTime, string name)
        {
            var shell = VaSession(svc, st, maxDays, "NQ", "1m", Cfg, 120, 0, name);
            foreach (var card in shell.Cards) card.Plot.SetView(endTime, 120, 0);
            return shell;
        }
        Do("01-NQ-1m-left-right-na-T.png", 1600, 900, () => Scrolled(E4bT, "e4e a"));
        Do("02-NQ-1m-left-right-przewiniete-o-60-min.png", 1600, 900, () => Scrolled(E4bT - 60 * 60, "e4e b"));
    }
}
