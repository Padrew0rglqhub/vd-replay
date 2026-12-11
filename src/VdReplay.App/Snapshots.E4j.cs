using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 4j (zębatka w okienku narzędzia, Big trades: kształty, hover, pełne ustawienia): <c>--snapshots &lt;katalog&gt; --set e4j</c>.</summary>
public static partial class Snapshots
{
    private static void E4jSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e4j-" + Guid.NewGuid().ToString("N")[..8]));
        MainShell S(string sym, Action<ChartSpec> cfg, int visible, string name) => VaSession(svc, st, maxDays, sym, "1m", cfg, visible, 0, name);

        // okienka z zębatką na górze; cel zębatki sprawdzany na każdej karcie
        foreach (var (tool, expect, inst) in new[] { ("STEP PROFILE", "Step profile #2", 1), ("TIME STATISTICS", "Time statistics", -1), ("BIG TRADES", "Big trades #3", 2), ("LEFT PROFILE", "Left profile", -1), ("FOOTPRINT", "Footprint", -1), ("VWAP", "VWAP #1", 0) })
        {
            Do("01-okienko-zebatka-" + tool.Replace(' ', '-') + ".png", 480, tool is "TIME STATISTICS" or "FOOTPRINT" ? 760 : 620, () =>
            {
                var shell = S("NQ", c =>
                {
                    c.Footprint = new FootprintSettings { Enabled = tool == "FOOTPRINT" };
                    c.Va = new VaSettings(); c.Va.Steps[inst is >= 0 && tool == "STEP PROFILE" ? inst : 0].Enabled = true; c.Va.Vwaps[0].Enabled = true; c.Va.Power[inst is >= 0 && tool == "BIG TRADES" ? inst : 0].Enabled = true;
                    c.Va.Left.Enabled = true; c.Va.TimeStats.Enabled = true;
                }, 60, "quick " + tool);
                var card = shell.ChartCard.VaToolbar.QuickCard(tool);
                var got = VaToolbarView.GearTarget(card);
                if (got != expect) throw new InvalidOperationException($"zebatka {tool}: cel '{got}', oczekiwano '{expect}'");
                card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(12);
                return new Grid { Background = (Brush)Application.Current.FindResource("BackBrush"), Children = { card } };
            });
        }

        // okno zębatka otwarte zębatką na Big trades #1: cała strona (wysokie okno) i dwa przewinięcia w oknie 804x486
        Do("02-okno-power-trades-1-cale.png", 804, 1480, () => VaSettingsCard(svc, "Big trades #1", vm => vm.Va.Power[0].Enabled = true));
        foreach (var (name, frac) in new[] { ("gora", 0.0), ("srodek", 0.5), ("dol", 1.0) })
            Do("03-okno-power-trades-1-" + name + ".png", 804, 486, () => Scrolled(VaSettingsCard(svc, "Big trades #1", vm => vm.Va.Power[0].Enabled = true), 804, 486, frac));

        // wykres: tryby wyświetlania (Total volume 70 jak u Kacpra na MGC; NQ ma większe wolumeny)
        MainShell Pt(string sym, int total, PtDisplay mode, int visible, Action<PowerTradeSettings>? more = null)
        {
            var shell = S(sym, c =>
            {
                c.Va = new VaSettings();
                var p = c.Va.Power[0]; p.Enabled = true; p.TotalVolume = total; p.Display = mode; p.FilterDelta = sym == "MGC" ? 60 : 0; more?.Invoke(p);
            }, visible, "pt " + sym + " " + mode);
            var plot = shell.ChartCard.Plot;
            for (var i = 0; i < 400 && plot.BenchRender() >= 0 && plot.PowerZones.Count == 0; i++) { Thread.Sleep(50); Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
            plot.BenchRender();
            if (plot.PowerZones.Count == 0) throw new InvalidOperationException("brak stref Big trades " + sym);
            Bench.Add(new { pt = new { sym, mode = mode.ToString(), zones = plot.PowerZones.Count, markers = plot.PowerMarkerCount } });
            return shell;
        }
        foreach (var mode in Enum.GetValues<PtDisplay>())
        {
            Do("04-MGC-" + mode + ".png", 1600, 900, () => Pt("MGC", 70, mode, 80));
            Do("05-NQ-" + mode + ".png", 1600, 900, () => Pt("NQ", 3000, mode, 80));
        }
        foreach (var mode in new[] { PtDisplay.Circle, PtDisplay.Square, PtDisplay.Triangle, PtDisplay.Area })
            Do("06-MGC-hover-" + mode + ".png", 1600, 900, () =>
            {
                var shell = Pt("MGC", 70, mode, 80);
                var plot = shell.ChartCard.Plot;
                var big = plot.LargestPowerMarker;
                if (!plot.SimulatePowerHover(big)) throw new InvalidOperationException("brak znacznika do hovera");
                plot.BenchRender();
                if (plot.PowerHoverIndex < 0 || plot.PowerHoverLines.Count != 6) throw new InvalidOperationException("hover nie trafił znacznika: " + plot.PowerHoverIndex + " / " + plot.PowerHoverLines.Count);
                Bench.Add(new { hover = new { mode = mode.ToString(), lines = plot.PowerHoverLines } });
                return shell;
            });
    }

    /// <summary>Okno ustawień przewinięte do ułamka wysokości treści (prawa kolumna).</summary>
    private static FrameworkElement Scrolled(FrameworkElement el, int w, int h, double frac)
    {
        el.Width = w; el.Height = h;
        el.Measure(new Size(w, h)); el.Arrange(new Rect(0, 0, w, h)); el.UpdateLayout();
        ScrollViewer? body = null;
        void Walk(DependencyObject d) { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var c = VisualTreeHelper.GetChild(d, i); if (c is ScrollViewer sv && sv.ScrollableHeight > 0) body = sv; Walk(c); } }
        Walk(el);
        body?.ScrollToVerticalOffset(body.ScrollableHeight * frac);
        el.UpdateLayout();
        return el;
    }
}
