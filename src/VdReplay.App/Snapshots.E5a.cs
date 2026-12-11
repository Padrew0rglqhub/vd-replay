using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VdReplay.App.Views;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Settings;

namespace VdReplay.App;

/// <summary>Zrzuty etapu 5a (Chart settings: Time separators i Price levels): <c>--snapshots &lt;katalog&gt; --set e5a</c>.</summary>
public static partial class Snapshots
{
    private static FrameworkElement ChartSettingsCard(ChartDataService svc, string group, string? open, int h, Action<ChartViewModel>? cfg = null)
    {
        var ws = new ChartWorkspace(svc, new AppSettings());
        cfg?.Invoke(ws.Active);
        return new Border
        {
            Width = 804, Height = h, Background = (Brush)Application.Current.FindResource("BackBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(1),
            Child = new ChartSettingsView(ws.Active, group, open),
        };
    }

    /// <summary>Replay NQ 5m z kursorem w <paramref name="t"/>; <paramref name="cfg"/> ustawia opcje wykresu (globalne), widok kończy się na T.</summary>
    private static MainShell OptSession(ChartDataService svc, SessionStore store, int? maxDays, long t, int visible, Action<ChartOptions> cfg, string name, string iv = "5m")
    {
        var spec = ChartSpec.Of("NQ", iv, "ETH", 0);
        var vm = FpSession(svc, store, new ChartLayoutState { Layout = "1", Charts = [spec] }, maxDays, t, name);
        var o = vm.Charts.Active.Options;
        foreach (var s in o.Separators.Values) s.Enabled = false;
        foreach (var l in o.Levels.Values) l.Enabled = false;
        cfg(o);
        vm.Charts.Active.ChartOptionsChanged();
        var shell = new MainShell { DataContext = vm };
        shell.Width = 1600; shell.Height = 900;
        shell.Measure(new Size(1600, 900)); shell.Arrange(new Rect(0, 0, 1600, 900)); shell.UpdateLayout();
        foreach (var card in shell.Cards) card.Plot.SetView(t, visible);
        return shell;
    }

    private static void E5aSnapshots(ChartDataService svc, int? maxDays, Action<string, int, int, Func<FrameworkElement>> Do)
    {
        var st = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-snap-e5a-" + Guid.NewGuid().ToString("N")[..8]));
        var t1 = UtcSec(2026, 8, 20, 13, 52, 27);   // 09:52 NY
        var t0 = UtcSec(2026, 8, 19, 22, 50, 40);   // 00:50 PL / 18:50 NY: dzień handlowy trwa 50 minut, szczyt nocy jeszcze nie padł

        // okno Chart settings
        Do("01-okno-time-separators.png", 804, 486, () => ChartSettingsCard(svc, "Time separators", "SESSION", 486));
        Do("02-okno-time-separators-day.png", 804, 486, () => ChartSettingsCard(svc, "Time separators", "DAY", 486, vm => { vm.Options.Sep(SepKind.Day).Enabled = true; vm.Options.Sep(SepKind.Day).Style = LineKind.Dot; var c = ((SolidColorBrush)Application.Current.FindResource("VaPick06Brush")).Color; vm.Options.Sep(SepKind.Day).Color = VdReplay.Core.OrderFlow.ProfileColor.Format(c.R, c.G, c.B); }));
        Do("03-okno-price-levels.png", 804, 486, () => ChartSettingsCard(svc, "Price levels", "DayOpen", 486));
        Do("04-okno-price-levels-lista.png", 804, 1130, () => ChartSettingsCard(svc, "Price levels", "PrevDayHigh", 1130, vm => { var l = vm.Options.Levels["PrevDayHigh"]; l.Format = LevelLabelFormat.CustomAndValue; l.CustomText = "PDH"; }));
        // popup koloru jak w Step profile (ta sama próbka SettingsKit)
        Do("05-okno-popup-koloru.png", 804, 486, () =>
        {
            var card = ChartSettingsCard(svc, "Time separators", "SESSION", 486);
            card.Measure(new Size(804, 486)); card.Arrange(new Rect(0, 0, 804, 486)); card.UpdateLayout();
            var sw = FindSwatch(card);
            if (sw?.Tag is not System.Windows.Controls.Primitives.Popup pop) throw new InvalidOperationException("brak próbki koloru");
            var body = (UIElement)pop.Child;
            body.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var pt = sw.TranslatePoint(new Point(0, sw.ActualHeight), card);
            var canvas = new Canvas { IsHitTestVisible = false, Width = 804, Height = 486 };
            pop.Child = null;
            Canvas.SetLeft(body, Math.Min(pt.X, 804 - body.DesiredSize.Width - 10)); Canvas.SetTop(body, pt.Y + 2);
            canvas.Children.Add(body);
            return new Grid { Width = 804, Height = 486, Children = { card, canvas } };
        });

        // świece: grupa Candles + wykres z innym korpusem, obramowaniem i knotem
        Do("00-okno-candles.png", 804, 486, () => ChartSettingsCard(svc, "Candles", null, 486));
        Do("00-wykres-swiece-kolory.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 60, o =>
        {
            o.Candles.UpBody = "#2962FF"; o.Candles.DownBody = "#673AB7"; o.Candles.UpBorder = "#FFFFFF"; o.Candles.DownBorder = "#F5A742";
            o.Candles.UpWick = "#FFFFFF"; o.Candles.DownWick = "#F5A742";
        }, "swiece"));
        Do("00-wykres-oddalony-800.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 330, o => { o.Candles.UpBorder = "#FFFFFF"; o.Candles.DownWick = "#F5A742"; }, "oddalony"));
        Do("00-wykres-oddalony-5000.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 5000, _ => { }, "oddalony 5000"));
        Do("00-wykres-swiece-puste.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 60, o => { o.Candles.Body = false; }, "puste"));
        Do("05b-picker-wlasny.png", 300, 640, () =>
        {
            ColorPalettePicker.Recent.UseInMemory(0xF5A742, 0x2962FF);
            var pk = new ColorPalettePicker(0xCC673AB7, true, 5, () => { });
            pk.ShowCustom();
            return new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), Padding = new Thickness(12), Child = pk };
        });
        // wykres 5m: separatory (domyślne + DAY i HOUR)
        Do("06-wykres-5m-separatory.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 420, o =>
        {
            foreach (var k in new[] { SepKind.Year, SepKind.Month, SepKind.Week, SepKind.Session }) o.Sep(k).Enabled = true;
            o.Sep(SepKind.Day).Enabled = true; o.Sep(SepKind.Day).Style = LineKind.Dot;
            o.Sep(SepKind.Hour).Enabled = true; o.Sep(SepKind.Hour).Style = LineKind.Dot; o.Sep(SepKind.Hour).ShowLabel = false;
        }, "separatory"));
        // wykres: poziomy domyślne (DAY OPEN, PDH, PDL) + etykiety
        Do("07-wykres-poziomy-domyslne.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 150, o =>
        {
            foreach (var d in new[] { "DayOpen", "PrevDayHigh", "PrevDayLow" }) o.Levels[d].Enabled = true;
        }, "poziomy"));
        // replay w środku dnia: DAY HIGH/LOW rosną z T (dwa momenty) + kontrola liczbowa wobec niezależnego skanu M1
        foreach (var (t, tag) in new[] { (t0, "T1-0050PL"), (t1, "T2-0952NY") })
        {
            var tt = t; var label = tag;
            Do($"08-replay-day-high-low-{label}.png", 1600, 900, () =>
            {
                var shell = OptSession(svc, st, maxDays, tt, 150, o => { foreach (var d in new[] { "DayOpen", "DayHigh", "DayLow", "DayMiddle", "PrevDayHigh", "PrevDayLow" }) o.Levels[d].Enabled = true; }, "day high " + label);
                CheckNoLeak(shell, tt, label);
                return shell;
            });
        }
        // RTH zamiast ETH
        Do("09-wykres-poziomy-RTH.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 150, o =>
        {
            foreach (var d in new[] { "DayOpen", "DayHigh", "DayLow", "PrevDayHigh", "PrevDayLow" }) o.Levels[d].Enabled = true;
            o.LevelsBy = LevelsSession.Rth;
        }, "poziomy rth"));
        // poziomy w tle (pod świecami) + tydzień i miesiąc
        Do("10-wykres-poziomy-tydzien-miesiac-tlo.png", 1600, 900, () => OptSession(svc, st, maxDays, t1, 260, o =>
        {
            foreach (var d in new[] { "WeekOpen", "PrevWeekHigh", "PrevWeekLow", "MonthOpen", "PrevMonthHigh", "PrevMonthLow", "PrevDayClose" }) o.Levels[d].Enabled = true;
            o.LevelsToBackground = true;
        }, "poziomy tlo", "1h"));
    }

    private static Button? FindSwatch(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is Button { Tag: System.Windows.Controls.Primitives.Popup } b) return b;
            if (FindSwatch(c) is { } r) return r;
        }
        return null;
    }

    /// <summary>Niezależny skan M1: DAY HIGH/LOW z wykresu = max/min z minut dnia handlowego do T (zamknięte przed minutą T + otwarta minuta z ticków), bez minut z przyszłości.</summary>
    private static void CheckNoLeak(MainShell shell, long t, string label)
    {
        var vm = ((ShellViewModel)shell.DataContext).Charts.Active;
        var plot = shell.ChartCard.Plot;
        var set = plot.CurrentLevels(vm.Options) ?? throw new InvalidOperationException("brak poziomów " + label);
        var dayStart = SessionDays.StartUs(SessionDays.TradingDay(t)) / 1_000_000L;
        var cut = t / 60 * 60;
        var m1 = vm.M1;
        double hi = double.MinValue, lo = double.MaxValue, futHi = double.MinValue;
        foreach (var b in m1)
        {
            if (b.Time < dayStart) continue;
            if (b.Time < cut) { hi = Math.Max(hi, b.High); lo = Math.Min(lo, b.Low); }
            else if (b.Time < dayStart + 86400) futHi = Math.Max(futHi, b.High);
        }
        if (vm.Engine?.Partial is { } p) { hi = Math.Max(hi, p.High); lo = Math.Min(lo, p.Low); }
        var dh = PriceLevelDefs.All.Single(d => d.Key == "DayHigh"); var dl = PriceLevelDefs.All.Single(d => d.Key == "DayLow");
        set.TryGet(dh, out var gotH, out _); set.TryGet(dl, out var gotL, out _);
        Bench.Add($"e5a {label}: DAY HIGH {gotH} (skan {hi}, przyszlosc dnia miala {futHi}), DAY LOW {gotL} (skan {lo})");
        if (Math.Abs(gotH - hi) > 1e-9 || Math.Abs(gotL - lo) > 1e-9) throw new InvalidOperationException($"DAY HIGH/LOW {gotH}/{gotL} != skan {hi}/{lo} ({label})");
    }
}
