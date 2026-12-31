using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>Zawartość okna „Volume Analysis settings”: nawigacja grup po lewej, ustawienia wybranej grupy po prawej. Zmiany działają od razu.</summary>
public sealed class VaSettingsView : UserControl
{
    private sealed record Nav(string Name, string[]? Children = null);

    private static readonly Nav[] Groups =
    [
        new("View"), new("Footprint"),
        new("Step profile", ["Step profile #1", "Step profile #2", "Step profile #3", "Step profile #4", "Step profile #5"]),
        new("Left profile"), new("Right profile"), new("Time statistics"), new("Time histogram"),
        new("VWAP", ["VWAP #1", "VWAP #2", "VWAP #3", "VWAP #4", "VWAP #5"]),
        new("Order bubbles"),
        new("Big trades", [VaSettingsNav.PresetsGroup, "Big trades #1", "Big trades #2", "Big trades #3", "Big trades #4", "Big trades #5"]),
    ];

    private readonly ChartViewModel _vm;
    private readonly ContentControl _body = new();
    private readonly Dictionary<string, (Button Btn, ChipItem Item)> _nav = [];
    private readonly Dictionary<string, StackPanel> _kids = [];

    public VaSettingsView(ChartViewModel vm, string group = "View")
    {
        _vm = vm;
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nav = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };
        foreach (var g in Groups)
        {
            nav.Children.Add(NavButton(g.Name, 0, g.Children is null ? () => Select(g.Name) : () => Toggle(g.Name)));
            if (g.Children is null) continue;
            var kids = new StackPanel { Visibility = Visibility.Collapsed };
            foreach (var c in g.Children) { var name = c; kids.Children.Add(NavButton(c.Replace(g.Name + " ", ""), 16, () => Select(name), name)); }
            _kids[g.Name] = kids; nav.Children.Add(kids);
        }
        var navScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = nav };
        grid.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = navScroll });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
        ShowGroup(group);
    }

    /// <summary>Przełącza na grupę (rozwijając jej rodzica w nawigacji) — też gdy okno już jest otwarte (zębatka w okienku narzędzia).</summary>
    public void ShowGroup(string group)
    {
        if (VaSettingsNav.Parent(group) is { } parent && _kids.TryGetValue(parent, out var kids)) kids.Visibility = Visibility.Visible;
        Select(group);
    }

    private Button NavButton(string text, double indent, Action click, string? key = null)
    {
        var item = new ChipItem(text, text);
        // nawigacja jak w oknach ustawień klonu: wiersze wyrównane do lewej, wybrany = podkład + akcent; instancje #1–#5 wcięte
        var b = new Button { Style = (Style)Application.Current.FindResource("SettingsNavButton"), Content = text, DataContext = item, Margin = new Thickness(indent, 1, 0, 1) };
        if (indent > 0) { b.Height = 26; b.FontSize = 12; }
        b.Click += (_, _) => click();
        _nav[key ?? text] = (b, item);
        return b;
    }

    private void Toggle(string parent) =>
        _kids[parent].Visibility = _kids[parent].Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void Select(string group)
    {
        foreach (var (k, v) in _nav) v.Item.IsSelected = k == group;
        if (group == "Footprint") _body.Content = new FootprintSettingsView(_vm, FootprintSettingsView.Kind.Full);
        else if (group == "View") _body.Content = BuildView();
        else _body.Content = new VaToolSettingsView(_vm, group, quick: false);
    }

    private UIElement BuildView()
    {
        var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        // History jest globalne (wspólne obiekty wszystkich wykresów) — VaChanged woła HistoryTouched, więc odświeżają się też inne wykresy i zapis
        var k = new SettingsKit(p, () => { _vm.FootprintChanged(); _vm.VaChanged(); _vm.IndicatorsChanged(); });
        k.Building = true;
        k.Title("View", _vm.IsTickChart ? "On volume/tick charts profiles, VWAP, time statistics and the histogram are built from the candles loaded in the chart; the tape and TPO are not available." : "Changes apply at once to this chart.");
        k.Section("Toolbar");
        k.SwitchRow("Show toolbar", () => _vm.VaToolbar, v => _vm.SetVaToolbar(v));
        k.Note("The toolbar only controls the tools; a tool that is on keeps working when the toolbar is hidden.");
        k.Section("History");
        k.Note("How far back each tool is drawn. Shorter history = smoother chart. Shared by all charts and sessions.");
        var va = _vm.Va;
        k.Row("Footprint", k.History(() => _vm.Footprint.History));
        for (var i = 0; i < va.Steps.Length; i++) { var j = i; k.Row("Step profile #" + (j + 1), k.History(() => _vm.Va.Steps[j].History)); }
        for (var i = 0; i < va.Vwaps.Length; i++) { var j = i; k.Row("VWAP #" + (j + 1), k.History(() => _vm.Va.Vwaps[j].History)); }
        for (var i = 0; i < va.Power.Length; i++) { var j = i; k.Row("Big trades #" + (j + 1), k.History(() => _vm.Va.Power[j].History)); }
        k.Row("Order bubbles", k.History(() => _vm.Va.Bubbles.History));
        k.Row("Time statistics", k.History(() => _vm.Va.TimeStats.History));
        k.Row("Time histogram", k.History(() => _vm.Va.TimeHist.History));
        k.Row("Delta / CVD", k.History(() => _vm.Indicators.History));
        k.Building = false;
        return p;
    }
}

/// <summary>Okno „Volume Analysis settings”: własna belka (przeciąganie, zamknięcie), bez ramki systemowej; nieblokujące.</summary>
public sealed class VaSettingsWindow : Window
{
    private readonly VaSettingsView _view;

    /// <summary>Przełącza otwarte okno na grupę narzędzia.</summary>
    public void ShowGroup(string group) => _view.ShowGroup(group);

    public VaSettingsWindow(ChartViewModel vm, string group = "View")
    {
        Width = 804; Height = 486; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 520; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Volume Analysis settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        bar.Children.Add(new TextBlock { Text = "Volume Analysis settings", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("TextSoftBrush") });
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var close = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
        close.Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        close.Click += (_, _) => Close();
        bar.Children.Add(close);
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        var body = new Border { Child = _view = new VaSettingsView(vm, group), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(body, 1); root.Children.Add(body);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}
