using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Charting;

namespace VdReplay.App.Views;

/// <summary>
/// Zawartość okna „Chart settings”: nawigacja grup po lewej, ustawienia wybranej grupy po prawej (SettingsKit). Grupy: Time separators, Price levels
/// (miejsce na kolejne: Price scale, Time scale, Info window…). Ustawienia są globalne — wspólne dla wszystkich wykresów i sesji, działają od razu.
/// </summary>
public sealed class ChartSettingsView : UserControl
{
    public static readonly string[] Groups = ["Candles", "Time separators", "Price levels"];
    private static readonly (LineKind, string)[] LineStyles = [(LineKind.Solid, "Solid"), (LineKind.Dash, "Dash"), (LineKind.Dot, "Dot"), (LineKind.DashDot, "Dash dot")];
    private static readonly (SessionZone, string)[] Zones = [(SessionZone.Poland, "Warsaw"), (SessionZone.NewYork, "New York"), (SessionZone.London, "London"), (SessionZone.Tokyo, "Tokyo")];
    private static readonly (LevelLabelFormat, string)[] LabelFormats =
        [(LevelLabelFormat.Label, "Label"), (LevelLabelFormat.LabelAndValue, "Label + value"), (LevelLabelFormat.Custom, "Custom"), (LevelLabelFormat.CustomAndValue, "Custom + value")];

    private readonly ChartViewModel _vm;
    private readonly ContentControl _body = new();
    private readonly Dictionary<string, ChipItem> _nav = [];

    public ChartSettingsView(ChartViewModel vm, string group = "Candles", string? open = null)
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
            var name = g; var item = new ChipItem(name, name);
            var b = new Button { Style = (Style)Application.Current.FindResource("SettingsNavButton"), Content = name, DataContext = item, Margin = new Thickness(0, 1, 0, 1) };
            b.Click += (_, _) => Select(name);
            _nav[name] = item; nav.Children.Add(b);
        }
        grid.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = nav } });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
        ShowGroup(group, open);
    }

    public void ShowGroup(string group, string? open = null) => Select(group, open);

    private void Select(string group, string? open = null)
    {
        foreach (var (k, v) in _nav) v.IsSelected = k == group;
        _body.Content = group switch { "Price levels" => BuildLevels(open), "Candles" => BuildCandles(), _ => BuildSeparators(open) };
    }

    private SettingsKit NewKit(out StackPanel p)
    {
        p = new StackPanel { Margin = new Thickness(20, 16, 20, 16), MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };
        return new SettingsKit(p, () => _vm.ChartOptionsChanged()) { Building = true };
    }

    private static StackPanel Inline(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) { if (i is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(fe.Margin.Left + 6, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom); p.Children.Add(i); }
        return p;
    }

    private static TextBlock Cap(string t) => new() { Text = t, Foreground = (Brush)Application.Current.FindResource("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Wiersz linii: styl, grubość, kolor (popup koloru jak w Step profile).</summary>
    private static void LineRow(SettingsKit k, string label, Func<LineKind> style, Action<LineKind> setStyle, Func<int> width, Action<int> setWidth, Func<string?> color, Action<string?> setColor, string defaultKey)
    {
        var sw = k.ColorSwatch(color, setColor, () => 100, _ => { }, defaultKey, showOpacity: false);
        k.Row(label, Inline(k.Dropdown(LineStyles, style, setStyle, 100), k.Num(width, setWidth, "px", 62), sw));
    }

    /// <summary>Świece: Body / Borders / Wick, każdy z przełącznikiem i kolorem wzrostowym oraz spadkowym (Default = kolor z motywu).</summary>
    private UIElement BuildCandles()
    {
        var k = NewKit(out var p);
        var c = _vm.Options.Candles;
        k.Title("Candles", "Body, borders and wick of the candles, each with its own up and down color.");
        void Line(string label, Func<bool> on, Action<bool> setOn, Func<string?> up, Action<string?> setUp, string upKey, Func<string?> dn, Action<string?> setDn, string dnKey) =>
            k.Row(label, Inline(k.Switch(on, setOn),
                k.ColorSwatch(up, setUp, () => 100, _ => { }, upKey, showOpacity: false),
                k.ColorSwatch(dn, setDn, () => 100, _ => { }, dnKey, showOpacity: false)));
        Line("Body", () => c.Body, v => c.Body = v, () => c.UpBody, v => c.UpBody = v, "CandleUpBodyBrush", () => c.DownBody, v => c.DownBody = v, "CandleDownBodyBrush");
        Line("Borders", () => c.Borders, v => c.Borders = v, () => c.UpBorder, v => c.UpBorder = v, "CandleUpBorderBrush", () => c.DownBorder, v => c.DownBorder = v, "CandleDownBorderBrush");
        Line("Wick", () => c.Wick, v => c.Wick = v, () => c.UpWick, v => c.UpWick = v, "CandleUpWickBrush", () => c.DownWick, v => c.DownWick = v, "CandleDownWickBrush");
        k.Note("First color: up candle, second: down candle. Default in the color window = the color of the theme (Settings → Appearance). These settings apply to all charts.");
        k.Building = false;
        return p;
    }

    private UIElement BuildSeparators(string? open)
    {
        var o = _vm.Options;
        var k = NewKit(out var p);
        k.Title("Time separators", "Lines at the start of a year, month, week, day, hour, minute or session.");
        foreach (var kind in Enum.GetValues<SepKind>())
        {
            var s = o.Sep(kind); var name = kind.ToString().ToUpperInvariant();
            k.Group(name, () => s.Enabled, v => s.Enabled = v, () =>
            {
                LineRow(k, "Show separator line", () => s.Style, v => s.Style = v, () => s.Width, v => s.Width = v, () => s.Color, v => s.Color = v, "MutedBrush");
                k.Row("Show label", Inline(k.Switch(() => s.ShowLabel, v => s.ShowLabel = v), Cap("Back"), k.ColorSwatch(() => s.LabelBack, v => s.LabelBack = v, () => 100, _ => { }, "LineStrongBrush", showOpacity: false),
                    Cap("Text"), k.ColorSwatch(() => s.LabelText, v => s.LabelText = v, () => 100, _ => { }, "TextBrush", showOpacity: false)));
                if (kind == SepKind.Session) SessionList(k, o);
            }, open: string.Equals(open, name, StringComparison.OrdinalIgnoreCase));
        }
        k.Note("YEAR, MONTH, WEEK, HOUR and MINUTE follow the chart time zone (Settings → Chart time zone). DAY is the futures trading day (from 18:00 New York). SESSION marks the opens from the list (working days, summer time included). Lines closer than 6 px are hidden.");
        k.Building = false;
        return p;
    }

    /// <summary>Lista sesji separatora SESSION: włącz, nazwa (= etykieta), godzina otwarcia, strefa; usuń; „Add session”; „Defaults” przywraca Asia/London/New York.</summary>
    private void SessionList(SettingsKit k, ChartOptions o)
    {
        var list = o.Sessions ??= ChartOptions.DefaultSessions();
        void Rebuild() { _vm.ChartOptionsChanged(); Dispatcher.BeginInvoke(() => Select("Time separators", "SESSION")); }
        k.Section("Sessions");
        var head = Inline(Cap("On"), Cap("Name"), Cap("Opens at"), Cap("Time zone"));
        ((FrameworkElement)head.Children[1]).Margin = new Thickness(26, 0, 0, 0);
        ((FrameworkElement)head.Children[2]).Margin = new Thickness(102, 0, 0, 0);
        ((FrameworkElement)head.Children[3]).Margin = new Thickness(36, 0, 0, 0);
        head.Margin = new Thickness(0, 0, 0, 4);
        k.Add(head);
        foreach (var x in list)
        {
            var s = x;
            var del = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Width = 28, Height = 28, ToolTip = "Remove " + s.Name,
                Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconTrash"), Width = 16, Height = 16 } };
            del.Click += (_, _) => { list.Remove(s); Rebuild(); };
            var row = Inline(k.Switch(() => s.Enabled, v => s.Enabled = v), k.TextField(() => s.Name, v => s.Name = v, 120, 24), k.Time(() => s.StartMin, v => s.StartMin = v, "", 64), k.Dropdown(Zones, () => s.Zone, v => s.Zone = v, 110), del);
            row.Margin = new Thickness(0, 2, 0, 2);
            k.Add(row);
        }
        var add = k.ActionButton("Add session", () => { list.Add(new SessionDef("Session " + (list.Count + 1), 9 * 60)); Rebuild(); });
        add.IsEnabled = list.Count < ChartOptions.MaxSessions;
        var reset = k.ActionButton("Defaults", () => { list.Clear(); list.AddRange(ChartOptions.DefaultSessions()); Rebuild(); });
        var buttons = Inline(add, reset); buttons.Margin = new Thickness(0, 6, 0, 4);
        k.Add(buttons);
    }

    private UIElement BuildLevels(string? open)
    {
        var o = _vm.Options;
        var k = NewKit(out var p);
        k.Title("Price levels", "Open, high, middle, low of the day, week, month and of the previous ones.");
        k.SwitchRow("Move to background", () => o.LevelsToBackground, v => o.LevelsToBackground = v);
        k.Row("Calculate by session", k.Segment(("ETH", () => o.LevelsBy == LevelsSession.Eth, () => o.LevelsBy = LevelsSession.Eth), ("RTH", () => o.LevelsBy == LevelsSession.Rth, () => o.LevelsBy = LevelsSession.Rth)));
        k.Note("ETH = the whole trading day (from 18:00 New York). RTH = the regular session of the symbol only. In replay a level uses data up to the replay time only.");
        foreach (var d in PriceLevelDefs.All)
        {
            var s = o.Level(d); var def = d;
            k.Group(d.Title, () => s.Enabled, v => s.Enabled = v, () =>
            {
                LineRow(k, "Show level line", () => s.Style, v => s.Style = v, () => s.Width, v => s.Width = v, () => s.Color, v => s.Color = v, def.DefaultColorKey);
                k.Row("Label", k.Dropdown(LabelFormats, () => s.Format, v => s.Format = v, 130));
                var row = k.Row("Custom text", k.TextField(() => s.CustomText, v => s.CustomText = v));
                k.OnRefresh(() => row.Visibility = s.Format is LevelLabelFormat.Custom or LevelLabelFormat.CustomAndValue ? Visibility.Visible : Visibility.Collapsed);
            }, open: string.Equals(open, d.Key, StringComparison.OrdinalIgnoreCase));
        }
        k.Note("Not shown: PREVIOUS SETTLEMENT, PRICE LIMIT HIGH and PRICE LIMIT LOW (no such data in the archive).");
        k.Building = false;
        return p;
    }
}

/// <summary>Okno „Chart settings”: własna belka, bez ramki systemowej; nieblokujące, jedno na aplikację.</summary>
public sealed class ChartSettingsWindow : Window
{
    private static ChartSettingsWindow? _current;
    private readonly ChartSettingsView _view;

    /// <summary>Otwiera okno (albo wysuwa otwarte) na wskazanej grupie.</summary>
    public static ChartSettingsWindow Open(ChartViewModel vm, Window? owner, string group = "Candles")
    {
        if (_current is { } w && w.IsLoaded) { w._view.ShowGroup(group); w.Activate(); return w; }
        _current = new ChartSettingsWindow(vm, group) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
        return _current;
    }

    public ChartSettingsWindow(ChartViewModel vm, string group = "Candles")
    {
        Width = 804; Height = 486; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 520; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Chart settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        bar.Children.Add(new TextBlock { Text = "Chart settings", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("TextSoftBrush") });
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        var close = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
        close.Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        close.Click += (_, _) => Close();
        bar.Children.Add(close);
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        var body = new Border { Child = _view = new ChartSettingsView(vm, group), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(body, 1); root.Children.Add(body);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}
