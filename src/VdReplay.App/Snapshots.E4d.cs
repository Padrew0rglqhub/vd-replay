using System.IO;
using System.Windows;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4d (Step profile sesyjny): <c>--snapshots &lt;katalog&gt; --set e4d</c>. NQ 5m, replay na T z etapu 4b.</summary>
public static partial class Snapshots
{
    private static void E4dSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4d-" + Guid.NewGuid().ToString("N")[..8]));
        void Step(VaSettings v, StepSession s, int from = 0, int to = 0)
        {
            var x = v.Steps[0]; x.Enabled = true; x.Mode = StepMode.Session; x.Session = s; x.CustomFromMin = from; x.CustomToMin = to;
        }
        Do("01-NQ-5m-step-RTH.png", 1600, 900, () => VaSession(svc, st, maxDays, "NQ", "5m", c => { c.Va = new VaSettings(); Step(c.Va, StepSession.Rth); }, 330, 0, "step rth"));
        Do("02-NQ-5m-step-ETH.png", 1600, 900, () => VaSession(svc, st, maxDays, "NQ", "5m", c => { c.Va = new VaSettings(); Step(c.Va, StepSession.Eth); }, 420, 0, "step eth"));
        Do("03-NQ-5m-step-Custom-1530-1700-PL.png", 1600, 900, () => VaSession(svc, st, maxDays, "NQ", "5m", c => { c.Va = new VaSettings(); Step(c.Va, StepSession.Custom, 15 * 60 + 30, 17 * 60); }, 330, 0, "step custom"));
        Do("04-okienko-step-profile-session.png", 1600, 900, () => QuickOver(svc, maxDays, st, "STEP PROFILE", c =>
        {
            c.Va = new VaSettings(); Step(c.Va, StepSession.Custom, 15 * 60 + 30, 17 * 60);
            c.Va.Steps[1].Enabled = true; c.Va.Steps[1].Field = VaField.Delta; c.Va.Steps[1].Mode = StepMode.Session; c.Va.Steps[1].Session = StepSession.Rth;
        }));
    }
}
