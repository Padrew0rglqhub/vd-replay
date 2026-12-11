using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4n (nazwy FOOTPRINT / BIG TRADES / TAPE, Step profile Left+Right, do ostatniego baru, Indicators na pasku): <c>--snapshots &lt;katalog&gt; --set e4n</c>.</summary>
public static partial class Snapshots
{
    private static void E4nSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4n-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(string iv, Action<ChartSpec> cfg, int visible, string name) => VaSession(svc, st, maxDays, "NQ", iv, cfg, visible, 0, name);

        // pasek VA z nowymi nazwami + okienko BIG TRADES i panel TAPE
        Do("01-pasek-VA-nowe-nazwy.png", 1600, 900, () => S("5m", c => { c.Footprint = new FootprintSettings { Enabled = true }; c.Va = new VaSettings { Ts = new TsSettings { Enabled = true } }; }, 40, "pasek VA"));
        Do("02-okienko-BIG-TRADES.png", 1600, 900, () => QuickOver(svc, maxDays, st, "BIG TRADES", c => { c.Va = new VaSettings(); c.Va.Power[0].Enabled = true; c.Va.PowerTable = true; }));
        Do("03-okno-ustawien-FOOTPRINT.png", 804, 560, () => VaSettingsCard(svc, "Footprint", vm => vm.ToggleFootprint()));

        // Step profile: #1 Delta Left, #2 Volume Right, ta sama sesja RTH — plecami do siebie od wspolnej linii poczatku sesji
        void Back(VaSettings v)
        {
            var a = v.Steps[0]; a.Enabled = true; a.Field = VaField.Delta; a.Mode = StepMode.Session; a.Session = StepSession.Rth; a.Side = StepSide.Left; a.WidthPercent = 30;
            var b = v.Steps[1]; b.Enabled = true; b.Field = VaField.Volume; b.Mode = StepMode.Session; b.Session = StepSession.Rth; b.Side = StepSide.Right; b.WidthPercent = 30;
        }
        Do("04-step-delta-Left-volume-Right.png", 1600, 900, () => S("5m", c => { c.Va = new VaSettings(); Back(c.Va); }, 330, "step lr"));
        Do("05-okienko-Step-profile-Side-Left.png", 1600, 900, () => QuickOver(svc, maxDays, st, "STEP PROFILE", c => { c.Va = new VaSettings(); Back(c.Va); }));

        // do ostatniego baru: wykres odsuniety w lewo, potem po kliku (ScrollToLast) — przycisk obok lupy Footprint view
        Do("06-przed-do-ostatniego-baru.png", 1600, 900, () =>
        {
            var shell = S("5m", c => c.Footprint = new FootprintSettings { Enabled = true }, 150, "przed");
            foreach (var card in shell.Cards) card.Plot.SetView(E4bT - 4 * 3600, 150, 0);
            return shell;
        });
        Do("07-po-do-ostatniego-baru.png", 1600, 900, () =>
        {
            var shell = S("5m", c => c.Footprint = new FootprintSettings { Enabled = true }, 150, "po");
            foreach (var card in shell.Cards) card.Plot.SetView(E4bT - 4 * 3600, 150, 0);
            var rtb = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32); rtb.Render(shell);   // zastosuj odsuniety widok
            foreach (var card in shell.Cards) card.Plot.ScrollToLast();
            return shell;
        });

        // Indicators na gornym pasku wykresu (obok ETH/RTH)
        Do("08-przycisk-Indicators-na-pasku.png", 1600, 900, () => PickerOver(S("5m", c => c.Indicators = new IndicatorSettings { Volume = true, Cvd = true }, 150, "indicators"), ""));
    }
}
