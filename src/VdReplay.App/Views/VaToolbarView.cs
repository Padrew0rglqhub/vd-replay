using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Dolny pasek Volume Analysis: CLUSTER, CUSTOM PROFILE, STEP PROFILE, LEFT PROFILE, RIGHT PROFILE, TIME STATISTICS, TIME HISTOGRAM,
/// CUSTOM VWAP, VWAP, T&amp;S, BIG TRADES i koło zębate. Kropka = narzędzie włączone; klik włącza i otwiera wysuwane okienko z szybkimi ustawieniami.
/// Narzędzia, których jeszcze nie ma, są widoczne, ale wyszarzone.
/// </summary>
public sealed class VaToolbarView : UserControl
{
    private sealed record Tool(string Name, string Tip, string? Group, Func<ChartViewModel, bool>? On, Action<ChartViewModel>? Enable, string? Arm = null, bool Panel = false);

    private static readonly Tool[] Tools =
    [
        new("FOOTPRINT", "Footprint: Sell (Bid) | Buy (Ask) per price level", "Footprint", vm => vm.FootprintEnabled, vm => { if (!vm.FootprintEnabled) vm.ToggleFootprint(); }),
        new("CUSTOM PROFILE", "Click twice on the chart to draw a volume profile of a range", null, null, null, "profile"),
        new("STEP PROFILE", "Profile of every successive period (#1-#5)", "Step profile", vm => vm.Va.Steps.Any(x => x.Enabled), vm => { vm.Va.Steps[0].Enabled = true; vm.VaChanged(); }),
        new("LEFT PROFILE", "Volume profile measured up to the left edge of the chart", "Left profile", vm => vm.Va.Left.Enabled, vm => { vm.Va.Left.Enabled = true; vm.VaChanged(); }),
        new("RIGHT PROFILE", "Volume profile measured up to the last candle", "Right profile", vm => vm.Va.Right.Enabled, vm => { vm.Va.Right.Enabled = true; vm.VaChanged(); }),
        new("TIME STATISTICS", "Rows of per-candle statistics under the chart (volume, delta, trades...)", "Time statistics", vm => vm.Va.TimeStats.Enabled, vm => { vm.Va.TimeStats.Enabled = true; vm.VaChanged(); }),
        new("TIME HISTOGRAM", "One bar per candle at the bottom of the chart (volume, delta...)", "Time histogram", vm => vm.Va.TimeHist.Enabled, vm => { vm.Va.TimeHist.Enabled = true; vm.VaChanged(); }),
        new("CUSTOM VWAP", "Click on the chart to anchor a VWAP", null, null, null, "vwap"),
        new("VWAP", "Volume weighted average price of every successive period (#1-#5)", "VWAP", vm => vm.Va.Vwaps.Any(x => x.Enabled), vm => { vm.Va.Vwaps[0].Enabled = true; vm.VaChanged(); }),
        new("TAPE", "Tape panel: click a candle (BAR SELECT) to see its trades", "TAPE", vm => vm.Va.Ts.Enabled, vm => { vm.Va.Ts.Enabled = !vm.Va.Ts.Enabled; vm.VaChanged(); }, null, true),
        new("ORDER BUBBLES", "Bubbles for large single orders (a run of same-side trades), with absorption", "Order bubbles", vm => vm.Va.Bubbles.Enabled, vm => { vm.Va.Bubbles.Enabled = true; vm.VaChanged(); }),
        new("BIG TRADES", "Zones where a large volume traded in a short time (#1-#5)", "Big trades", vm => vm.Va.PowerOn, vm => { vm.Va.Power[0].Enabled = true; vm.Va.PowerTable = true; vm.VaChanged(); }),
    ];

    private ChartViewModel? _vm;
    // jeden rząd (bez zawijania): narzędzia, które się nie mieszczą, chowają się pod „»”
    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, ClipToBounds = true };
    private readonly Button _more;
    private readonly Dictionary<string, (Button Btn, Ellipse Dot)> _btn = [];
    private readonly Button _gear;
    private readonly Popup _popup = new() { Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true, VerticalOffset = -6 };
    private VaSettingsWindow? _window;
    private string? _popupFor;

    internal Button ClusterButton => _btn["FOOTPRINT"].Btn;
    internal Button ButtonOf(string name) => _btn[name].Btn;

    public VaToolbarView()
    {
        Foreground = Res<Brush>("TextBrush");
        FontFamily = Res<FontFamily>("UiFont");
        foreach (var t in Tools)
        {
            var dot = Dot();
            var b = MakeButton(t, dot);
            var tool = t;
            b.Click += (_, _) => Activate(tool);
            _btn[t.Name] = (b, dot);
            _panel.Children.Add(b);
        }

        _gear = new Button { Style = Res<Style>("GhostButton"), Width = 24, Height = 20, Margin = new Thickness(2, 0, 0, 0), ToolTip = "Volume Analysis settings", VerticalAlignment = VerticalAlignment.Center };
        _gear.Content = new VdReplay.App.Theme.Icon { Data = Res<Geometry>("IconGear"), Width = 14, Height = 14 };
        _gear.Click += (_, _) => OpenSettings();
        _more = new Button { Style = Res<Style>("ChipButton"), Content = "»", FontSize = 13, MinWidth = 24, ToolTip = "More tools", Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        _more.Click += (_, _) => ShowMore();
        var dock = new DockPanel { Margin = new Thickness(8, 3, 8, 3), LastChildFill = true };
        DockPanel.SetDock(_gear, Dock.Right); DockPanel.SetDock(_more, Dock.Right);
        dock.Children.Add(_gear); dock.Children.Add(_more); dock.Children.Add(_panel);
        Content = new Border { Background = Res<Brush>("PanelBrush"), BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 13, 13), Child = dock };
        SizeChanged += (_, _) => Reflow();
        Loaded += (_, _) => Reflow();
        DataContextChanged += (_, _) => Attach();
    }

    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private void Activate(Tool t)
    {
        if (t.Group is not null) OnToolClick(t);
        else if (t.Arm is not null) _vm?.ArmDraw(_vm.DrawMode == t.Arm ? null : t.Arm);
    }

    /// <summary>Narzędzia w jednym rzędzie: tyle, ile się mieści; reszta pod „»”.</summary>
    private void Reflow()
    {
        var width = ActualWidth - 16;
        if (width <= 0) return;
        double total = 0;
        foreach (UIElement c in _panel.Children) { c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); total += c.DesiredSize.Width; }
        var gear = 28.0;
        var avail = total <= width - gear ? width - gear : width - gear - 30;
        double x = 0; var hidden = false;
        foreach (UIElement c in _panel.Children)
        {
            x += c.DesiredSize.Width;
            var fits = !hidden && x <= avail;
            if (!fits) hidden = true;
            c.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
        }
        _more.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMore()
    {
        var menu = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Top };
        foreach (var t in Tools)
        {
            var (b, _) = _btn[t.Name];
            if (b.Visibility == Visibility.Visible) continue;
            var on = _vm is not null && t.On?.Invoke(_vm) == true;
            var mi = new MenuItem { Header = (on ? "• " : "") + t.Name, IsEnabled = b.IsEnabled };
            var tool = t;
            mi.Click += (_, _) => Activate(tool);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private static Ellipse Dot() => new() { Width = 6, Height = 6, Fill = Res<Brush>("AccentBrush"), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

    private static Button MakeButton(Tool t, Ellipse dot)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(dot);
        sp.Children.Add(new TextBlock { Text = t.Name, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var implemented = t.Group is not null || t.Arm is not null;
        var b = new Button { Style = Res<Style>("ChipButton"), Content = sp, ToolTip = t.Tip, IsEnabled = implemented, Margin = new Thickness(1) };
        ToolTipService.SetShowOnDisabled(b, true);
        if (!implemented) b.Opacity = 0.4;
        return b;
    }

    private void Attach()
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as ChartViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVm;
        UpdateState();
    }

    private void OnVm(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChartViewModel.FootprintEnabled) or nameof(ChartViewModel.Va) or nameof(ChartViewModel.DrawMode) or nameof(ChartViewModel.IsTickChart)) UpdateState();
    }

    /// <summary>Na wykresie V/T nie działa tylko taśma (T&amp;S, wybór świecy) — reszta narzędzi liczy się ze świec V/T.</summary>
    private static bool TickOk(Tool t) => t.Name is not "TAPE";

    private void UpdateState()
    {
        foreach (var t in Tools)
        {
            if (_btn[t.Name].Btn is var bt && (t.Group is not null || t.Arm is not null))
            {
                var tick = _vm?.IsTickChart == true && !TickOk(t);
                bt.IsEnabled = !tick; bt.Opacity = tick ? 0.4 : 1;
                bt.ToolTip = tick ? t.Tip + " (not available on volume/tick charts yet)" : t.Tip;
            }
            if (t.Arm is not null)
            {
                // narzędzia rysowania: uzbrojone = przycisk szary, potem wraca
                var armed = _vm?.DrawMode == t.Arm;
                _btn[t.Name].Btn.Opacity = armed ? 0.45 : 1;
                _btn[t.Name].Btn.Foreground = armed ? Res<Brush>("MutedBrush") : Res<Brush>("TextBrush");
                continue;
            }
            if (t.On is null) continue;
            var on = _vm is not null && t.On(_vm);
            var (b, dot) = _btn[t.Name];
            dot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            b.Foreground = on ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush");
        }
    }

    /// <summary>Wyłączone narzędzie: włącza je i otwiera okienko ustawień; włączone: tylko otwiera/zamyka okienko (wyłączenie jest w nim: Enabled).</summary>
    private void OnToolClick(Tool t)
    {
        if (_vm is null) return;
        if (t.Panel) { t.Enable!(_vm); return; }      // T&S: przycisk otwiera/zamyka prawy panel (bez okienka)
        if (!t.On!(_vm)) t.Enable!(_vm);
        else if (_popup.IsOpen && _popupFor == t.Name) { _popup.IsOpen = false; return; }
        ShowQuick(t.Name);
    }

    internal void ShowQuick(string tool = "FOOTPRINT")
    {
        if (_vm is null) return;
        _popup.IsOpen = false;
        _popup.PlacementTarget = _btn[tool].Btn.Visibility == Visibility.Visible ? _btn[tool].Btn : _more;
        _popup.Child = QuickCard(tool);
        _popupFor = tool;
        _popup.IsOpen = true;
    }

    /// <summary>Zawartość wysuwanego okienka narzędzia (też do zrzutów).</summary>
    internal FrameworkElement QuickCard(string tool = "FOOTPRINT")
    {
        var t = Tools.First(x => x.Name == tool);
        VaToolSettingsView? tv = null;
        UIElement content = tool == "FOOTPRINT" ? new FootprintSettingsView(_vm!, FootprintSettingsView.Kind.Quick) : tv = new VaToolSettingsView(_vm!, t.Group!, quick: true);
        // zębata w nagłówku (po prawej od tytułu): otwiera okno zębatka na grupie tego narzędzia (instancja rozwinięta w okienku) i zamyka okienko
        string Target() => tv?.SettingsGroup ?? t.Group!;
        var gear = new Button { Style = Res<Style>("GhostButton"), Width = 26, Height = 22, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 12, 0), ToolTip = "Open the full settings of this tool", Tag = (Func<string>)Target };
        gear.Content = new VdReplay.App.Theme.Icon { Data = Res<Geometry>("IconGear"), Width = 14, Height = 14 };
        gear.Click += (_, _) => OpenSettings(Target());
        var host = new Grid();
        // okienko tak wysokie jak treść; przewijanie dopiero powyżej 560 px
        host.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 560, Content = content });
        host.Children.Add(gear);
        return new Border { Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Child = host };
    }

    /// <summary>Grupa okna zębatka, do której prowadzi zębata danej karty (testy/zrzuty); null = karta bez zębatki.</summary>
    internal static string? GearTarget(FrameworkElement card) =>
        card is Border { Child: Grid g } && g.Children.OfType<Button>().FirstOrDefault(b => b.Tag is Func<string>)?.Tag is Func<string> f ? f() : null;

    /// <summary>Okno zębatka: nowe (od grupy <paramref name="group"/>) albo, gdy już otwarte, przełączone na grupę i aktywowane. Okienko narzędzia zamyka się.</summary>
    internal void OpenSettings(string? group = null)
    {
        if (_vm is null) return;
        _popup.IsOpen = false;
        if (_window is { IsLoaded: true }) { if (group is not null) _window.ShowGroup(group); _window.Activate(); return; }
        _window = new VaSettingsWindow(_vm, group ?? "View") { Owner = Window.GetWindow(this) };
        _window.Show();
    }
}
