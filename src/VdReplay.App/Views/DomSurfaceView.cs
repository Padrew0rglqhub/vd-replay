using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Depth;

namespace VdReplay.App.Views;

/// <summary>
/// Panel DOM Surface: pasek narzędzi (symbol, Level2 coloring mode, Quick settings, Show/Hide Order Book, Enable auto centering, zębatka) nad wykresem
/// <see cref="DomSurfaceChart"/>. Klawisze i mysz działają po kliknięciu w wykres (Ctrl+kółko / +/− zoom, strzałki, przeciąganie).
/// </summary>
internal sealed class DomSurfaceView : DockPanel
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);
    private readonly DomSurfaceViewModel _vm;
    private readonly DomSurfaceChart _chart;
    private readonly TextBlock _sym = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
    private readonly Button _book, _auto;
    private readonly SettingsKit _kit;
    private Popup? _quick;

    public DomSurfaceView(DomSurfaceViewModel vm)
    {
        _vm = vm;
        _chart = new DomSurfaceChart(vm);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        _kit = new SettingsKit(bar, () => _vm.Touch()) { Building = true };
        bar.Children.Add(_sym);
        var combo = _kit.Dropdown(DomSurfaceSettingsView.Colorings, () => S.Coloring, v => S.Coloring = v, 116);
        combo.ToolTip = "Level2 coloring mode";
        combo.Height = 26;
        bar.Children.Add(combo);
        var quick = Btn("Quick settings", ToggleQuick);
        bar.Children.Add(quick);
        _book = Btn("Order Book", () => { S.ShowOrderBook = !S.ShowOrderBook; _vm.Touch(); });
        _book.ToolTip = "Show/Hide Order Book";
        bar.Children.Add(_book);
        _auto = Btn("Auto center", () => _chart.SetAutoCenter(!S.AutoCenter));
        _auto.ToolTip = "Enable auto centering";
        bar.Children.Add(_auto);
        var gear = Btn("Settings", () => DomSurfaceSettingsWindow.Open(_vm, Window.GetWindow(this)));
        bar.Children.Add(gear);
        _kit.Building = false;
        var top = new Border { Child = bar, BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(_chart);
        _quick = null;
        _chart.AutoCenterChanged += Sync;
        _chart.MouseLeftButtonDown += (_, _) => _chart.Focus();
        vm.Frame += OnFrame;
        vm.SettingsChanged += OnSettings;
        Unloaded += (_, _) => { if (_quick is not null) _quick.IsOpen = false; };
        Sync();
    }

    private DomSurfaceSettings S => _vm.Settings;
    internal DomSurfaceChart Chart => _chart;

    private void OnFrame()
    {
        var s = _vm.Owner.Active.Instrument;
        var t = s.DataName == s.UiName ? s.UiName : s.DataName + " · " + s.UiName;
        if (_sym.Text != t) _sym.Text = t;
        _chart.InvalidateVisual();
    }

    private void OnSettings() { _kit.Refresh(); Sync(); _chart.InvalidateVisual(); }

    private void Sync()
    {
        OnFrame();
        Mark(_book, S.ShowOrderBook);
        Mark(_auto, S.AutoCenter);
    }

    private static void Mark(Button b, bool on)
    {
        if (b.Content is TextBlock t) t.Foreground = Res<Brush>(on ? "AccentBrush" : "TextSoftBrush");
    }

    private static Button Btn(string s, Action a)
    {
        var b = new Button { Content = new TextBlock { Text = s, FontSize = 12, Foreground = Res<Brush>("TextSoftBrush") }, Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), Focusable = false };
        b.Click += (_, _) => a();
        return b;
    }

    /// <summary>Quick settings: pola zapisywane od razu, „All settings” otwiera pełne okno.</summary>
    private void ToggleQuick()
    {
        if (_quick is { IsOpen: true }) { _quick.IsOpen = false; return; }
        _quick = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PlacementTarget = this, HorizontalOffset = 8, VerticalOffset = -Math.Max(0, ActualHeight - 36) };
        _quick.Child = QuickCard(_vm, () => { _quick.IsOpen = false; DomSurfaceSettingsWindow.Open(_vm, Window.GetWindow(this)); });
        _quick.IsOpen = true;
    }

    internal static Border QuickCard(DomSurfaceViewModel vm, Action allSettings)
    {
        var s = vm.Settings;
        var p = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        var card = new Border { Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Width = 340, Child = p };
        TextBlock.SetForeground(card, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(card, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(card, 12.5);
        var k = new SettingsKit(p, vm.Touch) { Building = true };
        k.Title("Quick settings", "Changes apply at once to this panel.");
        k.Row("DOM levels contrast", k.Num(() => s.DomLevelsContrast, v => s.DomLevelsContrast = v, "%"));
        k.Row("DOM levels count", k.Num(() => s.DomLevelsCount, v => s.DomLevelsCount = v));
        k.Row("Trades marker size", k.Num(() => s.MarkerMaxSize, v => s.MarkerMaxSize = v, "px"));
        k.Row("Trades marker opacity", k.Num(() => s.MarkerOpacity, v => s.MarkerOpacity = v, "%"));
        DomSurfaceSettingsView.TradeSize(k, s);
        k.Row("Minimal trade size", k.Dec(() => s.MinimalTradeSize, v => s.MinimalTradeSize = v));
        DomSurfaceSettingsView.Level2Size(k, s);
        DomSurfaceSettingsView.CustomTick(k, s);
        var all = k.ActionButton("All settings", allSettings);
        all.HorizontalAlignment = HorizontalAlignment.Right;
        all.Margin = new Thickness(0, 10, 0, 0);
        k.Add(all);
        k.Building = false;
        k.Refresh();
        return card;
    }
}

/// <summary>Pełne ustawienia DOM Surface — grupy po lewej, zmiany od razu.</summary>
public sealed class DomSurfaceSettingsView : UserControl
{
    public static readonly string[] Groups = ["Level2", "Trades", "Volume", "Order Book", "View"];
    internal static readonly (Level2Coloring, string)[] Colorings = [(Level2Coloring.Monochrome, "Monochrome"), (Level2Coloring.Bichrome, "Bichrome"), (Level2Coloring.Heatmap, "Heatmap")];
    private static readonly (SurfaceSizeMode, string)[] SizeModes = [(SurfaceSizeMode.Auto, "Auto"), (SurfaceSizeMode.Custom, "Custom")];
    private static readonly (TradeMarkerShape, string)[] Shapes = [(TradeMarkerShape.Circle, "Circle"), (TradeMarkerShape.Rectangle, "Rectangle"), (TradeMarkerShape.Triangle, "Triangle")];
    private static readonly (TradeMarkerSizing, string)[] Sizings = [(TradeMarkerSizing.DependsOnSize, "Depends on trade size"), (TradeMarkerSizing.Fixed, "Fixed")];
    private static readonly (TradeColoring, string)[] Schemes = [(TradeColoring.SymbolDefault, "By symbol default (aggressor)"), (TradeColoring.Aggressor, "By Aggressor flag"), (TradeColoring.TickDirection, "By Tick direction")];
    private static readonly (SurfaceVolumeMode, string)[] VolModes = [(SurfaceVolumeMode.Combined, "Combined"), (SurfaceVolumeMode.Overlay, "Overlay"), (SurfaceVolumeMode.Mirror, "Mirror"), (SurfaceVolumeMode.Delta, "Delta")];

    private readonly DomSurfaceViewModel _vm;
    private readonly ContentControl _body = new();
    private readonly Dictionary<string, ChipItem> _nav = [];

    internal DomSurfaceSettingsView(DomSurfaceViewModel vm, string group = "Level2")
    {
        _vm = vm;
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nav = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };
        foreach (var g in Groups)
        {
            var name = g; var item = new ChipItem(name, name);
            var b = new Button { Style = (Style)Application.Current.FindResource("SettingsNavButton"), Content = name, DataContext = item, Margin = new Thickness(0, 1, 0, 1) };
            b.Click += (_, _) => ShowGroup(name);
            _nav[name] = item; nav.Children.Add(b);
        }
        grid.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = nav });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
        ShowGroup(group);
    }

    public void ShowGroup(string group)
    {
        if (Array.IndexOf(Groups, group) < 0) group = Groups[0];
        foreach (var (k, v) in _nav) v.IsSelected = k == group;
        var p = new StackPanel { Margin = new Thickness(20, 16, 20, 16), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var kit = new SettingsKit(p, _vm.Touch) { Building = true };
        var s = _vm.Settings;
        kit.Title(group, "Changes apply at once to this panel. Colors come from the theme (Appearance → DOM Surface, Buy / Sell).");
        switch (group)
        {
            case "Trades":
                kit.SwitchRow("Show trades", () => s.ShowTrades, v => s.ShowTrades = v);
                kit.SwitchRow("Show last line", () => s.ShowLastLine, v => s.ShowLastLine = v);
                kit.Row("Marker type", kit.Dropdown(Shapes, () => s.MarkerShape, v => s.MarkerShape = v));
                kit.Row("Marker size type", kit.Dropdown(Sizings, () => s.MarkerSizing, v => s.MarkerSizing = v, 180));
                kit.Row("Marker size (Fixed)", kit.Num(() => s.MarkerFixedSize, v => s.MarkerFixedSize = v, "px"));
                kit.Row("Markers maximal size", kit.Num(() => s.MarkerMaxSize, v => s.MarkerMaxSize = v, "px"));
                kit.Row("Minimal trade size", kit.Dec(() => s.MinimalTradeSize, v => s.MinimalTradeSize = v));
                TradeSize(kit, s);
                kit.Row("Markers opacity", kit.Num(() => s.MarkerOpacity, v => s.MarkerOpacity = v, "%"));
                kit.Row("Coloring scheme", kit.Dropdown(Schemes, () => s.TradeColoring, v => s.TradeColoring = v, 220));
                kit.Note("Trades come from the replay ticks: one marker per time column (size = sum, price = volume-weighted average), colored by the aggressor flag.");
                break;
            case "Volume":
                kit.SwitchRow("Visible", () => s.ShowVolume, v => s.ShowVolume = v);
                kit.Row("Draw mode", kit.Dropdown(VolModes, () => s.VolumeMode, v => s.VolumeMode = v));
                kit.Row("Height", kit.Num(() => s.VolumeHeightPercent, v => s.VolumeHeightPercent = v, "%"));
                kit.Row("Minimal volume width (aggregate mode)", kit.Num(() => s.MinAggregatedVolumeWidth, v => s.MinAggregatedVolumeWidth = v, "px"));
                break;
            case "Order Book":
                kit.SwitchRow("Show Order Book", () => s.ShowOrderBook, v => s.ShowOrderBook = v);
                kit.SwitchRow("Size/Cumulative", () => s.BookSizeCumulative, v => s.BookSizeCumulative = v);
                kit.SwitchRow("Size", () => s.BookSize, v => s.BookSize = v);
                kit.SwitchRow("Cumulative size", () => s.BookCumulative, v => s.BookCumulative = v);
                kit.SwitchRow("Imbalance", () => s.BookImbalance, v => s.BookImbalance = v);
                kit.SwitchRow("Show total bid/ask", () => s.ShowTotalBidAsk, v => s.ShowTotalBidAsk = v);
                kit.Note("Book at replay time, top 'DOM levels count' levels per side. Imbalance of level N = (bid − ask) / (bid + ask) of the sizes summed from the best price to level N.");
                break;
            case "View":
                kit.SwitchRow("Auto center", () => s.AutoCenter, v => s.AutoCenter = v);
                kit.Row("Time scale", kit.Dec(() => s.UsPerPx / 1000.0, v => s.UsPerPx = v * 1000, "ms/px"));
                kit.Row("Price scale", kit.Dec(() => s.PxPerTick, v => s.PxPerTick = v, "px/tick"));
                kit.Note("Ctrl + wheel or + / − zoom time and price, wheel alone zooms time, Shift + wheel zooms price. Arrows move the view. Dragging the chart turns auto center off; the 'Auto center' button turns it back on.");
                break;
            default:
                kit.SwitchRow("Show DOM levels", () => s.ShowDomLevels, v => s.ShowDomLevels = v);
                kit.SwitchRow("Extend DOM levels", () => s.ExtendPriceLevels, v => s.ExtendPriceLevels = v);
                kit.SwitchRow("Show Bid/Ask line", () => s.ShowBidAskLine, v => s.ShowBidAskLine = v);
                kit.Row("DOM levels count", kit.Num(() => s.DomLevelsCount, v => s.DomLevelsCount = v));
                kit.Row("DOM levels contrast", kit.Num(() => s.DomLevelsContrast, v => s.DomLevelsContrast = v, "%"));
                Level2Size(kit, s);
                kit.Row("Level2 coloring mode", kit.Dropdown(Colorings, () => s.Coloring, v => s.Coloring = v));
                CustomTick(kit, s);
                kit.Note("The heat map draws every recorded level of the book (the files hold 20 per side); 'DOM levels count' limits the Order Book on the right. One column = the book at the end of its time slice; empty = no data (gap or no snapshot for more than 3 s).");
                break;
        }
        kit.Building = false;
        kit.Refresh();
        _body.Content = p;
    }

    internal static void TradeSize(SettingsKit k, DomSurfaceSettings s)
    {
        k.Row("Maximal trade size", k.Dropdown(SizeModes, () => s.TradesSizeMode, v => s.TradesSizeMode = v, 100));
        var custom = k.Row("Custom trade size", k.Dec(() => s.CustomTradeSize, v => s.CustomTradeSize = v));
        k.OnRefresh(() => custom.Visibility = s.TradesSizeMode == SurfaceSizeMode.Custom ? Visibility.Visible : Visibility.Collapsed);
    }

    internal static void Level2Size(SettingsKit k, DomSurfaceSettings s)
    {
        k.Row("Maximal level2 size", k.Dropdown(SizeModes, () => s.Level2SizeMode, v => s.Level2SizeMode = v, 100));
        var mn = k.Row("Custom level2 min size", k.Dec(() => s.CustomLevel2MinSize, v => s.CustomLevel2MinSize = v));
        var mx = k.Row("Custom level2 max size", k.Dec(() => s.CustomLevel2MaxSize, v => s.CustomLevel2MaxSize = v));
        var up = k.Row("Upper cut-off", k.Num(() => s.Level2UpperCutOff, v => s.Level2UpperCutOff = v, "%"));
        var lo = k.Row("Lower cut-off", k.Num(() => s.Level2LowerCutOff, v => s.Level2LowerCutOff = v, "%"));
        k.OnRefresh(() =>
        {
            var c = s.Level2SizeMode == SurfaceSizeMode.Custom;
            mn.Visibility = mx.Visibility = c ? Visibility.Visible : Visibility.Collapsed;
            up.Visibility = lo.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    internal static void CustomTick(SettingsKit k, DomSurfaceSettings s)
    {
        k.SwitchRow("Use custom tick size", () => s.UseCustomTick, v => s.UseCustomTick = v);
        var r = k.Row("Custom tick size", k.Num(() => s.CustomTicks, v => s.CustomTicks = v, "ticks"));
        k.OnRefresh(() => r.Visibility = s.UseCustomTick ? Visibility.Visible : Visibility.Collapsed);
    }
}

/// <summary>Okno ustawień DOM Surface (jedno naraz, jak okno TPO).</summary>
public sealed class DomSurfaceSettingsWindow : Window
{
    private static DomSurfaceSettingsWindow? _current;
    private readonly DomSurfaceSettingsView _view;
    private readonly DomSurfaceViewModel _vm;

    internal static DomSurfaceSettingsWindow Open(DomSurfaceViewModel vm, Window? owner, string group = "Level2")
    {
        if (_current is { } w && w.IsLoaded && w._vm == vm) { w._view.ShowGroup(group); w.Activate(); return w; }
        _current?.Close();
        _current = new DomSurfaceSettingsWindow(vm, group) { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
        return _current;
    }

    internal DomSurfaceSettingsWindow(DomSurfaceViewModel vm, string group = "Level2")
    {
        _vm = vm;
        Width = 760; Height = 520; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 520; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "DOM Surface settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = Body(vm, group, out _view, Close);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }

    /// <summary>Zawartość okna (pasek tytułu + ustawienia) — też do zrzutów bez okna.</summary>
    internal static Grid Body(DomSurfaceViewModel vm, string group, out DomSurfaceSettingsView view, Action close)
    {
        var root = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Background = (Brush)Application.Current.FindResource("BackBrush") };
        bar.Children.Add(new TextBlock { Text = "DOM Surface settings", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("TextSoftBrush") });
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) Window.GetWindow(bar)?.DragMove(); };
        var closeBtn = new Button { Style = (Style)Application.Current.FindResource("CaptionCloseButton"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Close" };
        closeBtn.Content = new VdReplay.App.Theme.Icon { Data = (Geometry)Application.Current.FindResource("IconClose"), Width = 18, Height = 18 };
        closeBtn.Click += (_, _) => close();
        bar.Children.Add(closeBtn);
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        var body = new Border { Child = view = new DomSurfaceSettingsView(vm, group), BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(body, 1); root.Children.Add(body);
        return root;
    }
}
