using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App;

/// <summary>
/// Zrzuty etapu 4f (wskaźnik Volume w menu Indicators, kolory profili Step/Left/Right): <c>--snapshots &lt;katalog&gt; --set e4f</c>.
/// Kolory w zrzutach są danymi ustawień (tekst HEX składany z kawałków, bez literałów w kodzie).
/// </summary>
public static partial class Snapshots
{
    private static string Hx(string digits) => "#" + digits;

    private static void E4fSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4f-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(string iv, Action<ChartSpec> cfg, int visible, double span, string name) => VaSession(svc, st, maxDays, "NQ", iv, cfg, visible, span, name);

        Do("01-wykres-bez-wolumenu.png", 1600, 900, () => S("5m", c => { }, 150, 0, "bez wolumenu"));
        Do("02-wykres-z-wolumenem-Indicators-Volume.png", 1600, 900, () => S("5m", c => c.Indicators = new IndicatorSettings { Volume = true }, 150, 0, "z wolumenem"));
        Do("03-menu-Indicators-z-Volume.png", 330, 330, () =>
        {
            var shell = S("5m", c => c.Indicators = new IndicatorSettings { Volume = true, Cvd = true, CvdMa = true }, 150, 0, "menu");
            var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
            // od e4o: okienko wyboru z wyszukiwaniem zamiast menu
            var surface = shell.ChartCard.BuildIndicatorPicker(vm);
            surface.HorizontalAlignment = HorizontalAlignment.Left; surface.VerticalAlignment = VerticalAlignment.Top; surface.Margin = new Thickness(12);
            return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { surface } };
        });

        void Colors(VaSettings v)
        {
            var s1 = v.Steps[0]; s1.Enabled = true; s1.Field = VaField.Volume; s1.Color = Hx("5CCFE6"); s1.Opacity = 45;
            var s4 = v.Steps[3]; s4.Enabled = true; s4.Color = Hx("F26CA7"); s4.Opacity = 30;
        }
        Do("04-okienko-Step-profile-popup-koloru.png", 760, 760, () => QuickWithPopup(S("5m", c => { c.Va = new VaSettings(); Colors(c.Va); }, 150, 0, "step okienko"), "STEP PROFILE", 0));
        Do("05-okienko-Step-profile-popup-wlasny-HEX.png", 760, 760, () =>
            QuickWithPopup(S("5m", c => { c.Va = new VaSettings(); Colors(c.Va); c.Va.Steps[1].Enabled = true; c.Va.Steps[1].Color = Hx("B5E04A"); }, 150, 0, "step okienko 2"), "STEP PROFILE", 2));
        Do("06-wykres-Step-1-i-4-rozne-kolory.png", 1600, 900, () => S("5m", c => { c.Va = new VaSettings(); Colors(c.Va); }, 150, 0, "step kolory"));
        Do("07-wykres-Left-i-Right-dwa-kolory.png", 1600, 900, () => S("1m", c => c.Va = new VaSettings
        {
            Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30], Field = VaField.Volume, Color = Hx("5BE37A"), Opacity = 45 },
            Right = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Today], Field = VaField.Volume, Color = Hx("F5A742"), Opacity = 45 },
        }, 120, 0, "left right kolory"));
        Do("08-okienko-Left-profile-kolor.png", 760, 560, () => QuickWithPopup(S("1m", c => c.Va = new VaSettings
        {
            Left = new SideProfileSettings { Enabled = true, Periods = [VaPeriod.Min30], Color = Hx("5BE37A"), Opacity = 45 },
        }, 120, 0, "left okienko"), "LEFT PROFILE", 0));
        Do("09-okno-ustawien-Step-profile-1-kolor.png", 804, 560, () => VaSettingsCard(svc, "Step profile #1", vm => { vm.Va.Steps[0].Enabled = true; vm.Va.Steps[0].Color = Hx("5CCFE6"); }));
    }

    /// <summary>Okienko narzędzia obok pustego tła + zawartość popupu pierwszej (n-tej od 0) próbki koloru pod tą próbką (okno popupu nie jest renderowane przez RenderTargetBitmap).</summary>
    private static FrameworkElement QuickWithPopup(MainShell shell, string tool, int swatchIndex)
    {
        var card = shell.ChartCard.VaToolbar.QuickCard(tool);
        card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(0);
        var host = new Canvas { Background = (Brush)Application.Current.FindResource("BackBrush"), Width = 760, Height = 760 };
        Canvas.SetLeft(card, 12); Canvas.SetTop(card, 12);
        host.Children.Add(card);
        host.Measure(new Size(760, 760)); host.Arrange(new Rect(0, 0, 760, 760)); host.UpdateLayout();
        var swatches = new List<Button>();
        void Walk(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is Button { Tag: System.Windows.Controls.Primitives.Popup } b) swatches.Add(b);
                Walk(c);
            }
        }
        Walk(card);
        var sw = swatches[swatchIndex];
        var pop = (System.Windows.Controls.Primitives.Popup)sw.Tag;
        var body = (FrameworkElement)pop.Child; pop.Child = null;
        var pt = sw.TranslatePoint(new Point(0, sw.ActualHeight + 2), host);
        Canvas.SetLeft(body, Math.Max(12, pt.X - 190)); Canvas.SetTop(body, pt.Y);
        host.Children.Add(body);
        return host;
    }
}
