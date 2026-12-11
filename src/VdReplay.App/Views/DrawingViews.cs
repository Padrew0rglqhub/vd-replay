using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.App.Theme;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;

namespace VdReplay.App.Views;

/// <summary>
/// Cienki pionowy pasek narzędzi rysowania przy lewej krawędzi wykresu: kursor, ulubione narzędzia, pełne menu „Drawing tools”,
/// magnes, „Stay in drawing mode”, ukryj wszystkie, usuń wszystkie. Ulubione i przełączniki są globalne (<see cref="DrawingPrefs"/>).
/// Wszystkie akcje na puszczeniu myszy (Button.Click), popupy otwierane tak samo.
/// </summary>
internal sealed class DrawingToolbar : Border
{
    private ChartViewModel _vm;
    private bool _off;
    private readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 0, 4) };
    private Popup? _menu, _confirm, _magPop;
    private Slider? _magSlider;
    private TextBlock? _magVal;
    private System.Windows.Threading.DispatcherTimer? _magTimer;
    private bool _magDirty;

    public const double BarWidth = 36;

    /// <summary>Jeden pasek dla całego okna: rysuje na wykresie <paramref name="vm"/> (aktywny panel); <see cref="SetTarget"/> przestawia go na inny.</summary>
    public DrawingToolbar(ChartViewModel vm)
    {
        _vm = vm;
        Width = BarWidth;
        Background = Res<Brush>("InsetBrush");
        BorderBrush = Res<Brush>("LineBrush"); BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Child = _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = _p };
        _shadow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black };
        SizeChanged += (_, _) => Layout();
        Hook(vm);
        Rebuild();
    }

    // ───────────────────────── odpięty pasek (e7h): pływa nad wykresami, poziomo albo pionowo ─────────────────────────
    private readonly ScrollViewer _scroll;
    private readonly System.Windows.Media.Effects.Effect _shadow;
    private ShellViewModel? _place;
    private FrameworkElement? _host;
    private (double X, double Y)? _frac;
    private bool _dragging;
    private Point _grab;

    /// <summary>Stan paska w ustawieniach (główne okno); null = pasek zawsze przypięty (odpięte okna paneli).</summary>
    internal ShellViewModel? Place
    {
        get => _place;
        set { _place = value; _frac = value?.DrawBarPosition; ApplyMode(); }
    }

    internal bool Floating => _place?.DrawBarFloating == true;
    internal bool Horizontal => Floating && _place!.DrawBarHorizontal;

    /// <summary>Układ wg trybu: przypięty = pełna wysokość lewej kolumny; pływający = rozmiar treści (najwyżej obszar), cień, położenie z ułamków.</summary>
    internal void ApplyMode()
    {
        var h = Horizontal;
        _p.Orientation = h ? Orientation.Horizontal : Orientation.Vertical;
        _p.Margin = h ? new Thickness(4, 0, 4, 0) : new Thickness(0, 4, 0, 4);
        _scroll.VerticalScrollBarVisibility = h ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        _scroll.HorizontalScrollBarVisibility = h ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        if (h) { Height = BarWidth; Width = double.NaN; } else { Width = BarWidth; Height = double.NaN; }
        Effect = Floating ? _shadow : null;
        HorizontalAlignment = Floating ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        VerticalAlignment = Floating ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        if (!Floating) Margin = new Thickness(0);
        CloseMagnet();
        if (_menu is not null) _menu.IsOpen = false;
        if (_confirm is not null) _confirm.IsOpen = false;
        Rebuild();
        Layout();
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        if (_host is not null) _host.SizeChanged -= OnHostSize;
        _host = VisualParent as FrameworkElement;
        if (_host is not null) _host.SizeChanged += OnHostSize;
        Layout();
    }

    private void OnHostSize(object sender, SizeChangedEventArgs e) => Layout();

    /// <summary>Wolne miejsce na przesunięcie (obszar minus pasek).</summary>
    private (double W, double H) Free() =>
        _host is null ? (0, 0) : (Math.Max(0, _host.ActualWidth - ActualWidth), Math.Max(0, _host.ActualHeight - ActualHeight));

    /// <summary>Pływający pasek: nie dłuższy niż obszar (reszta przewija się kółkiem) i zawsze w jego granicach.</summary>
    private void Layout()
    {
        if (!Floating || _host is null) { MaxWidth = MaxHeight = double.PositiveInfinity; return; }
        MaxWidth = Math.Max(BarWidth, _host.ActualWidth); MaxHeight = Math.Max(BarWidth, _host.ActualHeight);
        var (fw, fh) = Free();
        var f = _frac ?? (0, 0);
        Margin = new Thickness(Math.Round(Math.Clamp(f.X, 0, 1) * fw), Math.Round(Math.Clamp(f.Y, 0, 1) * fh), 0, 0);
    }

    /// <summary>Odległość od lewej / prawej krawędzi obszaru (px), przy której puszczony pasek staje się pionowy.</summary>
    private const double EdgeZone = 70;

    /// <summary>Uchwyt pływającego paska: przeciąganie (w granicach obszaru), dwuklik = lewy górny róg.</summary>
    private Border Grip()
    {
        var g = new Border
        {
            Width = Horizontal ? 18 : 28, Height = Horizontal ? 28 : 18, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Tag = "grip",
            Margin = Horizontal ? new Thickness(2, 4, 0, 4) : new Thickness(4, 2, 4, 0), ToolTip = "Drag to move (double-click: back to the corner)",
            Child = new Icon { Data = Res<Geometry>("IconGrip"), Width = 15, Height = 15, Foreground = Res<Brush>("MutedBrush"), RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = Horizontal ? Transform.Identity : new RotateTransform(90) },
        };
        g.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { _frac = null; if (_place is not null) _place.DrawBarPosition = null; Layout(); e.Handled = true; return; }
            _dragging = true; _grab = e.GetPosition(this); g.CaptureMouse(); e.Handled = true;
        };
        g.MouseMove += (_, e) =>
        {
            if (!_dragging || _host is null) return;
            var p = e.GetPosition(_host);
            var (fw, fh) = Free();
            var x = Math.Clamp(p.X - _grab.X, 0, fw); var y = Math.Clamp(p.Y - _grab.Y, 0, fh);
            _frac = (fw > 0 ? x / fw : 0, fh > 0 ? y / fh : 0);
            Layout();
        };
        g.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false; g.ReleaseMouseCapture();
            if (_place is null) return;
            // orientacja sama z położenia (user 11.12): przy lewej / prawej krawędzi pionowo, gdzie indziej poziomo
            if (_host is not null)
            {
                var px = e.GetPosition(_host).X;
                var vertical = px <= EdgeZone || px >= _host.ActualWidth - EdgeZone;
                if (vertical)
                {
                    var right = px >= _host.ActualWidth / 2;
                    _frac = (right ? 1 : 0, _frac?.Y ?? 0);   // pionowy: przyklejony do krawędzi, przy której puszczono
                }
                _place.DrawBarPosition = _frac;
                if (_place.DrawBarHorizontal == vertical) _place.DrawBarHorizontal = !vertical;   // przebudowa paska
                else Layout();
                return;
            }
            _place.DrawBarPosition = _frac;
        };
        g.LostMouseCapture += (_, _) => _dragging = false;
        return g;
    }

    /// <summary>Położenie pływającego paska (zrzuty): ułamki wolnego miejsca.</summary>
    internal void SetPosition((double X, double Y)? f) { _frac = f; Layout(); }

    /// <summary>Kierunek okienek paska: z pionowego w prawo, z poziomego w dół (WPF sam odwraca, gdy brak miejsca).</summary>
    private void Aim(Popup p)
    {
        p.Placement = Horizontal ? PlacementMode.Bottom : PlacementMode.Right;
        p.HorizontalOffset = Horizontal ? 0 : 6; p.VerticalOffset = Horizontal ? 6 : 0;
    }

    /// <summary>Wykres, na którym rysuje pasek (null = aktywny panel nie rysuje, np. Watchlist — przyciski wyszarzone).</summary>
    internal ChartViewModel? Target => _off ? null : _vm;

    internal void SetTarget(ChartViewModel? vm)
    {
        var off = vm is null;
        if (vm is not null && !ReferenceEquals(vm, _vm))
        {
            CloseMagnet();
            if (_menu is not null) _menu.IsOpen = false;
            if (_confirm is not null) _confirm.IsOpen = false;
            Unhook(_vm); _vm = vm; Hook(vm);
        }
        else if (off == _off) return;
        _off = off;
        Rebuild();
    }

    private void OnVmProp(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(ChartViewModel.DrawMode)) Rebuild(); }
    private void Hook(ChartViewModel vm) { vm.DrawToolChanged += Rebuild; vm.DrawingsRefresh += Rebuild; vm.PropertyChanged += OnVmProp; }
    private void Unhook(ChartViewModel vm) { vm.DrawToolChanged -= Rebuild; vm.DrawingsRefresh -= Rebuild; vm.PropertyChanged -= OnVmProp; }

    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    internal Button Btn(string icon, string tip, bool on, Action click, string? tag = null)
    {
        var b = new Button { Style = Res<Style>("GhostButton"), Width = 28, Height = 28, Margin = Horizontal ? new Thickness(1, 4, 1, 4) : new Thickness(4, 1, 4, 1), ToolTip = tip, Tag = tag,
            Content = new Icon { Data = Res<Geometry>(icon), Width = 17, Height = 17 } };
        if (on) { b.Foreground = Res<Brush>("AccentBrush"); b.Background = Res<Brush>("ControlBrush"); }
        b.Click += (_, _) => click();
        return b;
    }

    private void Sep() => _p.Children.Add(Horizontal
        ? new Border { Width = 1, Background = Res<Brush>("LineStrongBrush"), Margin = new Thickness(5, 8, 5, 8) }
        : new Border { Height = 1, Background = Res<Brush>("LineStrongBrush"), Margin = new Thickness(8, 5, 8, 5) });

    /// <summary>Przyciski paska (zrzuty i testy szukają po Tag).</summary>
    internal IEnumerable<Button> Buttons => _p.Children.OfType<Button>();

    private void Rebuild()
    {
        _p.Children.Clear();
        _p.IsEnabled = !_off; _p.Opacity = _off ? 0.35 : 1;
        ToolTip = _off ? "Drawing works on charts — click a chart first" : null;
        var prefs = _vm.DrawingPrefs;
        var tool = _vm.DrawTool;
        var cursorOn = tool is null && _vm.DrawMode is null;
        if (Floating) _p.Children.Add(Grip());
        _p.Children.Add(Btn("DrIconCursor", "Cursor (Esc)", cursorOn, () => { _vm.ArmTool(null); _vm.ArmDraw(null); }, "cursor"));
        Sep();
        foreach (var id in prefs.Favorites)
        {
            if (DrawingTools.Find(id) is not { } d) continue;
            var on = id == tool || (id == DrawingTools.CustomProfile && _vm.DrawMode == "profile");
            var tip = d.Implemented ? d.Name + (d.Temporary ? " (temporary: disappears at the next click)" : "") : d.Name + " — coming soon";
            var b = Btn(d.Icon, tip, on, () => _vm.ArmTool(on ? null : id), id);
            b.IsEnabled = d.Implemented;
            _p.Children.Add(b);
        }
        _p.Children.Add(Btn("DrIconTools", "All drawing tools", _menu is { IsOpen: true }, OpenMenu, "menu"));
        Sep();
        var mag = Btn("DrIconMagnet", "", prefs.Magnet,
            () => { prefs.Magnet = !prefs.Magnet; _vm.DrawingPrefsChanged(); }, "magnet");
        mag.ToolTip = null;   // opis siedzi w wysuwanym panelu z suwakiem (dymek zasłaniałby panel)
        if (prefs.Magnet) { mag.Background = Res<Brush>("AccentBrush"); mag.Foreground = Res<Brush>("OnAccentBrush"); }   // stan magnesu widać od razu: włączony = pełne tło akcentu
        mag.MouseEnter += (_, _) => OpenMagnet();
        if (_magPop is { IsOpen: true }) { _magPop.PlacementTarget = mag; ShowMagVal(); }   // Rebuild podczas otwartego panelu (klik w magnes) — panel zostaje przy nowym przycisku
        _p.Children.Add(mag);
        _p.Children.Add(Btn("DrIconStay", prefs.StayInDrawingMode ? "Stay in drawing mode: on (the tool stays active after a drawing)" : "Stay in drawing mode: off (hold Ctrl when finishing to draw another)", prefs.StayInDrawingMode,
            () => { prefs.StayInDrawingMode = !prefs.StayInDrawingMode; _vm.DrawingPrefsChanged(); }, "stay"));
        _p.Children.Add(Btn(_vm.DrawingsHidden ? "IconEyeOff" : "IconEye", _vm.DrawingsHidden ? "Show all drawings" : "Hide all drawings", _vm.DrawingsHidden,
            () => _vm.SetDrawingsHidden(!_vm.DrawingsHidden), "hide"));
        _p.Children.Add(Btn("IconTrash", "Remove all drawings of " + _vm.Instrument.UiName, false, OpenConfirm, "removeall"));
        if (_place is not { } pl) return;
        Sep();
        if (Floating)
        {
            _p.Children.Add(Btn(Horizontal ? "IconLayout2h" : "IconLayout2v", Horizontal ? "Vertical toolbar" : "Horizontal toolbar", false, () => pl.DrawBarHorizontal = !pl.DrawBarHorizontal, "orientation"));
            _p.Children.Add(Btn("IconPin", "Pin the toolbar to the left edge", false, () => pl.DrawBarFloating = false, "pin"));
        }
        else _p.Children.Add(Btn("IconPopOut", "Undock: the toolbar floats over the charts", false, () => pl.DrawBarFloating = true, "unpin"));
        _p.IsEnabled = true;   // przyciski trybu działają też bez wykresu (reszta wyszarzona niżej)
        if (_off) foreach (var c in _p.Children.OfType<FrameworkElement>()) if (c.Tag is not ("grip" or "orientation" or "pin" or "unpin")) c.IsEnabled = false;
    }

    private Button? Find(string tag) => Buttons.FirstOrDefault(b => Equals(b.Tag, tag));

    /// <summary>Panel siły magnesu: wysuwa się po najechaniu na magnes (user 08.12), suwak 0–30 px zasięgu słabego magnesu (0 = tylko tick).
    /// Znika, gdy mysz nie jest ani nad przyciskiem, ani nad panelem (i nie trzyma suwaka) — przejście z przycisku na suwak go nie zamyka.
    /// Wartość działa od razu (wykres czyta ten sam obiekt preferencji); zapis i odświeżenie dopiero przy zamknięciu panelu.</summary>
    internal void OpenMagnet()
    {
        var prefs = _vm.DrawingPrefs;
        if (_magPop is null)
        {
            _magPop = new Popup { StaysOpen = true, AllowsTransparency = true };
            var p = new StackPanel { Width = 230, Margin = new Thickness(12, 10, 12, 10) };
            var head = new DockPanel { LastChildFill = true };
            _magVal = new TextBlock { Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_magVal, Dock.Right);
            head.Children.Add(_magVal);
            head.Children.Add(new TextBlock { Text = "Magnet strength", FontWeight = FontWeights.SemiBold });
            p.Children.Add(head);
            _magSlider = new Slider { Style = Res<Style>("SettingsSlider"), Minimum = 0, Maximum = DrawingGeometry.MagnetMaxPx, SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(0, 6, 0, 4) };
            _magSlider.ValueChanged += (_, e) =>
            {
                var v = (int)Math.Round(e.NewValue);
                if (v == _vm.DrawingPrefs.MagnetStrength) { ShowMagVal(); return; }
                _vm.DrawingPrefs.MagnetStrength = v; _magDirty = true; ShowMagVal();
            };
            p.Children.Add(_magSlider);
            p.Children.Add(new TextBlock { Text = "A point snaps to the open/high/low/close of the candle only within this distance from the cursor; farther it stays where you put it, rounded to the tick. 0 = never snaps. Click the magnet to turn it on/off.",
                Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
            _magPop.Child = DrawingViews.Card(p);
            _magTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _magTimer.Tick += (_, _) =>
            {
                if (_magPop.IsOpen && (_magPop.Child.IsMouseOver || _magSlider.IsMouseCaptureWithin || Find("magnet") is { IsMouseOver: true })) return;
                CloseMagnet();
            };
        }
        _magPop.PlacementTarget = Find("magnet");
        Aim(_magPop); if (!Horizontal) _magPop.HorizontalOffset = 2;
        _magSlider!.Value = prefs.MagnetStrength;
        ShowMagVal();
        _magPop.IsOpen = true;
        _magTimer!.Start();
    }

    private void ShowMagVal()
    {
        var p = _vm.DrawingPrefs;
        _magVal!.Text = (p.MagnetStrength == 0 ? "tick only" : p.MagnetStrength + " px") + (p.Magnet ? "" : " (magnet off)");
    }

    private void CloseMagnet()
    {
        _magTimer?.Stop();
        if (_magPop is not null) _magPop.IsOpen = false;
        if (_magDirty) { _magDirty = false; _vm.DrawingPrefsChanged(); }   // zapis settings.json + odświeżenie pozostałych wykresów
    }

    private void OpenMenu()
    {
        _menu ??= new Popup { StaysOpen = false, AllowsTransparency = true };
        Aim(_menu);
        _menu.PlacementTarget = Find("menu");
        _menu.Child = DrawingViews.Menu(_vm, () => _menu.IsOpen = false);
        _menu.IsOpen = true;
    }

    private void OpenConfirm()
    {
        var n = _vm.Drawings.Count;
        _confirm ??= new Popup { StaysOpen = false, AllowsTransparency = true };
        Aim(_confirm);
        _confirm.PlacementTarget = Find("removeall");
        var p = new StackPanel { Width = 240, Margin = new Thickness(14, 12, 14, 12) };
        p.Children.Add(new TextBlock { Text = n == 0 ? "No drawings on " + _vm.Instrument.UiName : $"Remove all {n} drawing{(n == 1 ? "" : "s")} of {_vm.Instrument.UiName}?", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        p.Children.Add(new TextBlock { Text = "They disappear from every chart of this symbol in the session.", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => _confirm.IsOpen = false;
        var ok = new Button { Content = "Remove", MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), Style = Res<Style>("PrimaryButton"), IsEnabled = n > 0 };
        ok.Click += (_, _) => { _confirm.IsOpen = false; _vm.RemoveAllDrawings(); };
        row.Children.Add(cancel); row.Children.Add(ok);
        p.Children.Add(row);
        _confirm.Child = DrawingViews.Card(p);
        _confirm.IsOpen = true;
    }
}

/// <summary>Menu „Drawing tools”, pływający pasek zaznaczonego rysunku i okienko zębatka jednego rysunku.</summary>
internal static class DrawingViews
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    /// <summary>Powierzchnia okienka jak okienka legendy/paska VA (Popup nie dziedziczy koloru ani kroju tekstu).</summary>
    internal static Border Card(UIElement child)
    {
        var b = new Border { Style = Res<Style>("Card"), Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), Child = child };
        b.SetValue(TextElement.ForegroundProperty, Res<Brush>("TextBrush"));
        b.SetValue(TextElement.FontFamilyProperty, Res<FontFamily>("UiFont"));
        b.SetValue(TextElement.FontSizeProperty, 13.0);
        return b;
    }

    // ───────────────────────── menu Drawing tools ─────────────────────────

    /// <summary>Pełne menu narzędzi w grupach. gwiazdka dodaje/usuwa z ulubionych (lewy pasek); niezrobione narzędzia wyszarzone „Coming soon”.</summary>
    public static Border Menu(ChartViewModel vm, Action close, double maxHeight = 560)
    {
        var root = new StackPanel { Width = 300, Margin = new Thickness(10, 10, 10, 10) };
        root.Children.Add(new TextBlock { Text = "Drawing tools", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) });
        root.Children.Add(new TextBlock { Text = "Click a tool to draw. The star puts it on the toolbar.", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, Margin = new Thickness(6, 2, 0, 6) });
        var list = new StackPanel();
        foreach (var cat in Enum.GetValues<DrawCategory>())
        {
            list.Children.Add(new TextBlock { Text = DrawingTools.CategoryName(cat).ToUpperInvariant(), Style = Res<Style>("SectionLabel"), Margin = new Thickness(6, 10, 0, 3) });
            foreach (var d in DrawingTools.All.Where(t => t.Category == cat)) list.Children.Add(MenuRow(vm, d, close));
        }
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = maxHeight, Content = list });
        var k = new SettingsKit(root, () => vm.DrawingPrefsChanged()) { Building = true };
        var stay = k.Row("Stay in drawing mode", k.Switch(() => vm.DrawingPrefs.StayInDrawingMode, v => vm.DrawingPrefs.StayInDrawingMode = v));
        stay.Margin = new Thickness(6, 8, 2, 0);
        k.Building = false;
        return Card(root);
    }

    private static Border MenuRow(ChartViewModel vm, DrawingToolDef d, Action close)
    {
        var active = vm.DrawTool == d.Id || (d.Id == DrawingTools.CustomProfile && vm.DrawMode == "profile");
        var g = new Grid { Height = 30 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fg = Res<Brush>(active ? "AccentBrush" : d.Implemented ? "TextSoftBrush" : "MutedBrush");
        g.Children.Add(new Icon { Data = Res<Geometry>(d.Icon), Width = 16, Height = 16, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        name.Children.Add(new TextBlock { Text = d.Name, Foreground = fg, FontSize = 12.5 });
        if (!d.Implemented) name.Children.Add(new TextBlock { Text = "Coming soon", Foreground = Res<Brush>("MutedBrush"), FontSize = 10.5, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(name, 1); g.Children.Add(name);
        var fav = vm.DrawingPrefs.IsFavorite(d.Id);
        var star = new System.Windows.Shapes.Path { Data = Res<Geometry>("DrIconStar"), Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.3,
            Stroke = Res<Brush>(fav ? "TextSoftBrush" : "MutedBrush"), Fill = fav ? Res<Brush>("TextSoftBrush") : Brushes.Transparent };
        var starBtn = new Button { Style = Res<Style>("GhostButton"), Width = 26, Height = 24, Content = star, ToolTip = fav ? "Remove from the toolbar" : "Add to the toolbar", IsEnabled = d.Implemented, Tag = "star:" + d.Id };
        if (!d.Implemented) starBtn.Opacity = 0.35;
        starBtn.Click += (_, _) =>
        {
            vm.DrawingPrefs.ToggleFavorite(d.Id);
            vm.DrawingPrefsChanged();
            var on = vm.DrawingPrefs.IsFavorite(d.Id);
            star.Stroke = Res<Brush>(on ? "TextSoftBrush" : "MutedBrush"); star.Fill = on ? Res<Brush>("TextSoftBrush") : Brushes.Transparent;
            starBtn.ToolTip = on ? "Remove from the toolbar" : "Add to the toolbar";
        };
        Grid.SetColumn(starBtn, 2); g.Children.Add(starBtn);
        var row = new Border { Child = g, CornerRadius = new CornerRadius(6), Background = active ? Res<Brush>("HoverBrush") : Brushes.Transparent, Padding = new Thickness(2, 0, 2, 0), Cursor = d.Implemented ? Cursors.Hand : Cursors.Arrow, Tag = d.Id,
            ToolTip = d.Implemented ? null : "Not built yet (next wave of drawing tools)" };
        if (d.Implemented)
        {
            row.MouseEnter += (_, _) => row.Background = Res<Brush>("HoverBrush");
            row.MouseLeave += (_, _) => row.Background = active ? Res<Brush>("HoverBrush") : Brushes.Transparent;
            row.MouseLeftButtonUp += (_, e) => { if (e.Handled) return; vm.ArmTool(d.Id); close(); };
        }
        return row;
    }

    // ───────────────────────── pływający pasek zaznaczonego rysunku ─────────────────────────

    private static readonly (LineKind, string)[] LineStyles = [(LineKind.Solid, "Solid"), (LineKind.Dash, "Dash"), (LineKind.Dot, "Dot"), (LineKind.DashDot, "Dash dot")];

    private static Button Ghost(string icon, string tip, string tag)
    {
        return new Button { Style = Res<Style>("GhostButton"), Width = 28, Height = 26, ToolTip = tip, Tag = tag, Content = new Icon { Data = Res<Geometry>(icon), Width = 16, Height = 16 } };
    }

    /// <summary>
    /// Mały pasek przy zaznaczonym obiekcie: kolor, linia (grubość i styl), wypełnienie, kłódka, oko (ukryj), zębatka (okienko ustawień tylko tego rysunku), kosz.
    /// Zmiana działa od razu (rysunek przebudowuje się raz na zmianę).
    /// </summary>
    public static Border ObjectBar(DrawingObject d, CandleChart chart, Action<FrameworkElement> openSettings)
    {
        var def = d.Def!;
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(3) };
        var k = new SettingsKit(p, () => chart.DrawingEdited()) { Building = true };
        var color = k.ColorSwatch(() => d.Style.Color, v => d.Style.Color = v, () => 100, _ => { }, def.ColorKey, showOpacity: false);
        color.ToolTip = "Color"; color.Tag = "color"; color.Margin = new Thickness(1, 0, 1, 0);
        p.Children.Add(color);
        if (HasLine(def))
        {
            var lineBtn = new Button { Style = Res<Style>("GhostButton"), Width = 46, Height = 26, ToolTip = "Line width and style", Tag = "line" };
            var lbl = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            var lc = new StackPanel { Orientation = Orientation.Horizontal };
            lc.Children.Add(new Icon { Data = Res<Geometry>("DrIconLineStyle"), Width = 15, Height = 15 }); lc.Children.Add(lbl);
            lineBtn.Content = lc;
            void SyncLbl() => lbl.Text = d.Style.Width + "px";
            SyncLbl();
            var pop = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PlacementTarget = lineBtn, VerticalOffset = 4 };
            lineBtn.Click += (_, _) =>
            {
                var body = new StackPanel { Width = 230, Margin = new Thickness(12, 10, 12, 10) };
                var kk = new SettingsKit(body, () => { chart.DrawingEdited(); SyncLbl(); }) { Building = true };
                kk.Row("Width", kk.Segment([.. Enumerable.Range(1, 4).Select(w => ($"{w}", (Func<bool>)(() => d.Style.Width == w), (Action)(() => d.Style.Width = w)))]));
                kk.Row("Style", kk.Dropdown(LineStyles, () => d.Style.Line, v => d.Style.Line = v, 110));
                kk.Building = false;
                pop.Child = Card(body);
                pop.IsOpen = true;
            };
            lineBtn.Resources["popup"] = pop;
            p.Children.Add(lineBtn);
        }
        if (def.Fill)
        {
            var fill = k.ColorSwatch(() => d.Style.FillColor ?? d.Style.Color, v => { d.Style.FillColor = v; d.Style.Fill = true; }, () => d.Style.FillOpacity, v => { d.Style.FillOpacity = v; d.Style.Fill = true; }, def.ColorKey);
            fill.ToolTip = "Fill color and opacity"; fill.Tag = "fill"; fill.Margin = new Thickness(1, 0, 1, 0);
            p.Children.Add(new Icon { Data = Res<Geometry>("DrIconFill"), Width = 14, Height = 14, Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            p.Children.Add(fill);
        }
        p.Children.Add(new Border { Width = 1, Background = Res<Brush>("LineStrongBrush"), Margin = new Thickness(4, 4, 4, 4) });
        var lockBtn = Ghost(d.Locked ? "DrIconLock" : "DrIconUnlock", d.Locked ? "Unlock location" : "Lock location", "lock");
        if (d.Locked) lockBtn.Foreground = Res<Brush>("AccentBrush");
        lockBtn.Click += (_, _) =>
        {
            d.Locked = !d.Locked;
            ((Icon)lockBtn.Content).Data = Res<Geometry>(d.Locked ? "DrIconLock" : "DrIconUnlock");
            lockBtn.ToolTip = d.Locked ? "Unlock location" : "Lock location";
            if (d.Locked) lockBtn.Foreground = Res<Brush>("AccentBrush"); else lockBtn.ClearValue(Control.ForegroundProperty);
            chart.DrawingEdited();
        };
        var hide = Ghost("IconEyeOff", "Hide this drawing (Show all drawings on the left toolbar brings it back)", "hide");
        hide.Click += (_, _) => { d.Hidden = true; chart.DrawingEdited(); };
        var gear = Ghost("IconGear", "Settings of this drawing", "gear");
        gear.Click += (_, _) => openSettings(gear);
        var trash = Ghost("IconTrash", "Remove (Delete)", "trash");
        trash.Click += (_, _) => chart.RemoveSelectedDrawings();
        p.Children.Add(lockBtn); p.Children.Add(hide); p.Children.Add(gear); p.Children.Add(trash);
        k.Building = false;
        var bar = new Border
        {
            Background = Res<Brush>("ControlBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = p, Tag = d.Id,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.45 },
        };
        bar.SetValue(TextElement.ForegroundProperty, Res<Brush>("TextBrush"));
        bar.SetValue(TextElement.FontFamilyProperty, Res<FontFamily>("UiFont"));
        return bar;
    }

    private static bool HasLine(DrawingToolDef d) => d.Id is not (DrawingTools.Text or DrawingTools.UpArrow or DrawingTools.DownArrow or DrawingTools.PriceTargets
        or DrawingTools.FixedText or DrawingTools.Flag or DrawingTools.PriceMarker or DrawingTools.Note);

    // ───────────────────────── okienko zębatka jednego rysunku ─────────────────────────

    private static StackPanel Inline(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) { if (i is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(fe.Margin.Left + 6, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom); p.Children.Add(i); }
        return p;
    }

    /// <summary>Pełne ustawienia TYLKO tego rysunku (tabela 3b.1.9 przeniesiona sensem, nie 1:1). „Set as default” = styl nowych obiektów tego narzędzia (globalnie, settings.json).</summary>
    public static Border Settings(ChartViewModel vm, CandleChart chart, DrawingObject d, Action close)
    {
        var def = d.Def!;
        var p = new StackPanel { Width = 330, Margin = new Thickness(14, 12, 14, 14) };
        var k = new SettingsKit(p, () => chart.DrawingEdited(false)) { Building = true };
        k.Title(def.Name, "Changes apply at once to this drawing.");
        var s = d.Style;
        k.Section("Style");
        if (HasLine(def))
            k.Row("Line", Inline(k.Dropdown(LineStyles, () => s.Line, v => s.Line = v, 96), k.Num(() => s.Width, v => s.Width = v, "px", 60),
                k.ColorSwatch(() => s.Color, v => s.Color = v, () => 100, _ => { }, def.ColorKey, showOpacity: false)));
        else
            k.Row(d.Tool == DrawingTools.PriceTargets ? "Entry line" : d.Tool is DrawingTools.Flag or DrawingTools.Note or DrawingTools.PriceMarker ? "Marker color" : "Color", k.ColorSwatch(() => s.Color, v => s.Color = v, () => 100, _ => { }, def.ColorKey, showOpacity: false));
        if (def.Fill)
            k.Row(d.Tool == DrawingTools.PriceTargets ? "Fill zones" : "Fill", Inline(k.Switch(() => s.Fill, v => s.Fill = v),
                d.Tool == DrawingTools.PriceTargets ? k.Num(() => s.FillOpacity, v => s.FillOpacity = v, "%", 70) : k.ColorSwatch(() => s.FillColor ?? s.Color, v => s.FillColor = v, () => s.FillOpacity, v => s.FillOpacity = v, def.ColorKey)));

        switch (d.Tool)
        {
            case DrawingTools.HLine:
                k.SwitchRow(d.Pane is null ? "Price label on the axis" : "Value label on the axis", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Row("Text", k.TextField(() => s.Text, v => s.Text = v, 170));
                break;
            case DrawingTools.VLine:
                k.SwitchRow("Time label on the axis", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Row("Text", k.TextField(() => s.Text, v => s.Text = v, 170));
                break;
            case DrawingTools.Line:
                k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Row("Text", k.TextField(() => s.Text, v => s.Text = v, 170));
                k.Note("Hold Shift while drawing or dragging an end to keep the angle at multiples of 45°.");
                break;
            case DrawingTools.Rect:
                k.SwitchRow("Middle line", () => s.MiddleLine, v => s.MiddleLine = v);
                k.SwitchRow("Show prices", () => s.ShowLabel, v => s.ShowLabel = v);
                k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Row("Text inside", Inline(k.TextField(() => s.Text, v => s.Text = v, 130), k.Num(() => s.FontSize, v => s.FontSize = v, "px", 60)));
                break;
            case DrawingTools.FibRetracement: FibSettings(k, s); break;
            case DrawingTools.MinotauroUp or DrawingTools.MinotauroDown: MinotauroSettings(k, s, d.Tool == DrawingTools.MinotauroDown); break;
            // fala 2B
            case DrawingTools.FibExpansion or DrawingTools.FibExtension:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.SwitchRow("Reverse", () => s.Reverse, v => s.Reverse = v);
                k.Row("Labels", k.Dropdown(FibLabels, () => s.LabelMode, v => s.LabelMode = v, 140));
                k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Row("Fill between levels", Inline(k.Switch(() => s.FillLevels, v => s.FillLevels = v), k.Num(() => s.FillOpacity, v => s.FillOpacity = v, "%", 70)));
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "%", "Levels");
                k.Note(d.Tool == DrawingTools.FibExpansion
                    ? "0% sits at the second click; 100% repeats the move from the first to the second click beyond it (Reverse swaps the clicks)."
                    : "Three clicks: the move (first → second) is projected from the third click; 0% = the third click, 100% = the whole move repeated (Reverse flips it).");
                break;
            case DrawingTools.FibArc:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.Row("Labels", PercentLabels(k, s));
                k.SwitchRow("Show full arc", () => s.FullArc, v => s.FullArc = v);
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "%", "Levels");
                k.Note("Arcs are centred on the second click; the radius is the level × the length of the trend line (measured on the screen).");
                break;
            case DrawingTools.FibEllipse:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.Row("Labels", PercentLabels(k, s));
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "%", "Levels");
                k.Note("100% = the ellipse inside the box of the two clicks; other levels are scaled around its centre.");
                break;
            case DrawingTools.FibSpiral:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.SwitchRow("Counter-clockwise", () => s.Reverse, v => s.Reverse = v);
                k.Note("Golden spiral centred on the first click and running through the second; the radius grows × 1.618 every quarter turn.");
                break;
            case DrawingTools.FibFans:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.Row("Labels", PercentLabels(k, s));
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "%", "Levels");
                k.Note("Rays from the first click through the retracement levels on the vertical of the second click, to the edge of the chart.");
                break;
            case DrawingTools.FibPhi:
                k.Row("Labels", PercentLabels(k, s));
                k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "×", "Levels (× channel width)");
                k.Note("Two clicks set the base line, the third sets the channel width; each level is a parallel line at level × width.");
                break;
            case DrawingTools.FibTimeExpansion or DrawingTools.FibTimeExtension:
                k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
                k.Row("Labels", PercentLabels(k, s));
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "%", "Levels");
                k.Note(d.Tool == DrawingTools.FibTimeExpansion
                    ? "Vertical lines after the second click at level × the time between the two clicks (counted in candles of the interval shown)."
                    : "The time between the first and the second click projected from the third click (counted in candles of the interval shown).");
                break;
            case DrawingTools.FibTimeZone:
                k.SwitchRow("Labels", () => s.LabelMode != FibLabelMode.None, v => s.LabelMode = v ? FibLabelMode.Percent : FibLabelMode.None);
                k.Note("Vertical lines 0, 1, 2, 3, 5, 8, 13, 21… candles after the click — in candles of the interval shown, so the zones change with the interval.");
                break;
            case DrawingTools.GannLine:
                k.SwitchRow("Mirrored (down)", () => s.Mirrored, v => s.Mirrored = v);
                k.SwitchRow("Label 1×1", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Note("A 45° ray on the screen (1×1) from the click to the edge of the chart; the angle is measured on the screen, so it changes with zoom.");
                break;
            case DrawingTools.GannFan:
                k.SwitchRow("Mirrored", () => s.Mirrored, v => s.Mirrored = v);
                k.SwitchRow("Labels", () => s.LabelMode != FibLabelMode.None, v => s.LabelMode = v ? FibLabelMode.Percent : FibLabelMode.None);
                k.Row("Fill between levels", Inline(k.Switch(() => s.FillLevels, v => s.FillLevels = v), k.Num(() => s.FillOpacity, v => s.FillOpacity = v, "%", 70)));
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "", "Gann levels (price / time)");
                k.Note("The 1/1 line runs through the second click; 2/1 is twice as steep, 1/2 half as steep. Mirrored flips the fan upside down.");
                break;
            case DrawingTools.GannGrid:
                k.Note("A grid of lines with the slope of the two clicks (and its mirror), repeated every click-to-click distance to the right of the first click.");
                break;
            case DrawingTools.GannBox:
                k.SwitchRow("Labels", () => s.ShowLabel, v => s.ShowLabel = v);
                LevelGrid(k, s.Levels ??= DrawingTools.DefaultLevels(d.Tool)!, "", "Horizontal lines (part of the height)");
                LevelGrid(k, s.Levels2 ??= DrawingTools.DefaultLevels2(d.Tool)!, "", "Vertical lines (part of the width)");
                break;
            case DrawingTools.HeadShoulders:
                k.SwitchRow("Labels (LS, H, RS)", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Note("Seven clicks: start, left shoulder, neck, head, neck, right shoulder, end. The dashed neckline runs through the two neck points.");
                break;
            case DrawingTools.Abc:
                k.SwitchRow("Labels (A, B, C)", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Note("Four clicks: start, A, B, C. The dashed lines show the ratios AB / 0A and BC / AB (in price).");
                break;
            case DrawingTools.Gartley:
                k.SwitchRow("Labels (X A B C D)", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Note("Five clicks: X, A, B, C, D. Ratios (in price): AB / XA on XB, BC / AB on AC, CD / BC on BD, AD / XA on XD.");
                break;
            case DrawingTools.PriceTargets:
            {
                k.Section("Position size");
                k.Row("Risk", Inline(k.Dec(() => s.Risk, v => s.Risk = Math.Max(0, v), s.RiskUnit == RiskUnit.Money ? "$" : "ct", 90),
                    k.Segment(("$", () => s.RiskUnit == RiskUnit.Money, () => s.RiskUnit = RiskUnit.Money), ("Contracts", () => s.RiskUnit == RiskUnit.Contracts, () => s.RiskUnit = RiskUnit.Contracts))));
                k.Row("New target at", k.Dec(() => s.TargetR, v => s.TargetR = v, "R", 70));
                var inst = vm.Instrument;
                k.Note($"Not linked to an account. $: contracts = risk ÷ (stop ticks × tick value); Contracts: the risk in $ follows from the stop. {inst.UiName}: tick {inst.TickSize.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} = ${inst.TickValue.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} per contract. Drag the entry, stop and target handles; long or short follows the stop side.");
                break;
            }
            case DrawingTools.UpArrow or DrawingTools.DownArrow:
                k.Row("Size", k.Num(() => s.Size, v => s.Size = v, "px"));
                break;
            case DrawingTools.Text or DrawingTools.FixedText:
                TextRows(k, p, s);
                k.SwitchRow("Background", () => s.TextBack, v => s.TextBack = v);
                if (d.Tool == DrawingTools.FixedText) k.Note("Fixed text stays at this place of the window (it does not move with the candles or the price scale).");
                break;
            case DrawingTools.Comment:
                TextRows(k, p, s);
                k.SwitchRow("Background", () => s.TextBack, v => s.TextBack = v);
                k.Note("First click = the point the comment refers to, second = the text box. Drag either end.");
                break;
            case DrawingTools.Note:
                TextRows(k, p, s);
                k.Row("Marker size", k.Num(() => s.Size, v => s.Size = v, "px"));
                k.SwitchRow("Always show the text", () => s.AlwaysShowText, v => s.AlwaysShowText = v);
                k.Note("Off: the text shows when the mouse is over the pin or the note is selected.");
                break;
            case DrawingTools.CrossLine:
                k.SwitchRow(d.Pane is null ? "Price and time labels on the axes" : "Value and time labels on the axes", () => s.ShowLabel, v => s.ShowLabel = v);
                k.Row("Text", k.TextField(() => s.Text, v => s.Text = v, 170));
                break;
            case DrawingTools.AngledLine:
                k.SwitchRow("Show the angle", () => s.ShowLabel, v => s.ShowLabel = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Row("Text", k.TextField(() => s.Text, v => s.Text = v, 170));
                k.Note("The angle is measured on the screen (0° = horizontal, up = positive), so it changes when the chart is zoomed.");
                break;
            case DrawingTools.LineArrow:
                k.Note("The arrow head sits on the second point. Hold Shift while drawing or dragging an end to keep the angle at multiples of 45°.");
                break;
            case DrawingTools.PriceChannel:
                k.SwitchRow("Middle line", () => s.MiddleLine, v => s.MiddleLine = v);
                k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Note("Two clicks set the line, the third sets the width of the channel (a parallel line through it).");
                break;
            case DrawingTools.Regression:
                k.Row("Upper deviation", k.Dec(() => s.DevUp, v => s.DevUp = Math.Clamp(v, 0, 10), "σ", 80));
                k.Row("Lower deviation", k.Dec(() => s.DevDown, v => s.DevDown = Math.Clamp(v, 0, 10), "σ", 80));
                k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
                k.Note("Linear regression of the candle closes between the two points (on the interval shown); the bands are ± deviation × the standard deviation of the closes around the line. Only on the price chart.");
                break;
            case DrawingTools.Pitchfork:
                k.SwitchRow("Extend to the right edge", () => s.RightRay, v => s.RightRay = v);
                k.Note("First click = the pivot, second and third = the two reaction points; the median runs through the middle between them.");
                break;
            case DrawingTools.Elliott:
                k.Row("Labels", Inline(k.Switch(() => s.ShowLabel, v => s.ShowLabel = v),
                    k.Dropdown(new[] { (WaveLabels.Letters, "A B C D E"), (WaveLabels.LettersBrackets, "(A) (B) (C)"), (WaveLabels.Numbers, "1 2 3 4 5"), (WaveLabels.NumbersBrackets, "(1) (2) (3)"), (WaveLabels.Roman, "i ii iii iv v"), (WaveLabels.RomanBrackets, "(i) (ii) (iii)") }, () => s.Labels, v => s.Labels = v, 130)));
                k.Note("Six points: the start and waves A–E. Right-click finishes earlier (at least 2 points).");
                break;
            case DrawingTools.ThreeDrives or DrawingTools.TrianglePattern:
                k.SwitchRow("Labels", () => s.ShowLabel, v => s.ShowLabel = v);
                break;
            case DrawingTools.Polygon:
                k.Note("Click each corner; right-click finishes the polygon (at least 3 corners).");
                break;
            case DrawingTools.Ellipse:
                k.Note("First and second click = the long axis, third = a point on the ellipse.");
                break;
            case DrawingTools.Arc:
                k.Note("The arc runs from the first click through the second to the third.");
                break;
            case DrawingTools.Flag:
                k.Row("Size", k.Num(() => s.Size, v => s.Size = v, "px"));
                break;
            case DrawingTools.PriceMarker:
                k.Row("Font size", k.Num(() => s.FontSize, v => s.FontSize = v, "px"));
                break;
            case DrawingTools.Marker:
                k.Row("Opacity", k.Num(() => s.FillOpacity, v => s.FillOpacity = v, "%", 70));
                k.Note("Draw with the left button held down; release to finish.");
                break;
            case DrawingTools.Brush:
                k.Note("Draw with the left button held down; release to finish.");
                break;
            case DrawingTools.Circle:
                k.Note("First click = centre, second = a point on the circle (the circle keeps its size in pixels when the chart scales).");
                break;
        }
        k.Section("Object");
        k.SwitchRow("Lock location", () => d.Locked, v => d.Locked = v);
        var saved = new TextBlock { Foreground = Res<Brush>("AccentBrush"), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var def0 = k.ActionButton("Set as default", () =>
        {
            vm.DrawingPrefs.Defaults[d.Tool] = s.Clone();
            vm.DrawingPrefsChanged();
            saved.Text = $"Saved: new {def.Name} drawings will look like this.";
            saved.Visibility = Visibility.Visible;
        });
        def0.ToolTip = "Use this style for new " + def.Name + " drawings (all charts and sessions)";
        def0.Tag = "setdefault";
        var del = k.ActionButton("Remove", () => { close(); chart.RemoveSelectedDrawings(); });
        row.Children.Add(def0); row.Children.Add(del);
        p.Children.Add(row);
        p.Children.Add(saved);
        k.Building = false;
        var card = Card(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620, Content = p });
        card.Tag = p.Tag;
        return card;
    }

    /// <summary>Wieloliniowe pole tekstu i rozmiar czcionki (Text, Fixed text, Note, Comment); pole dostaje fokus po otwarciu okienka.</summary>
    private static void TextRows(SettingsKit k, StackPanel p, DrawingStyle s)
    {
        var box = new TextBox { Width = 300, Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = s.Text, Padding = new Thickness(6, 4, 6, 4), Tag = "text" };
        box.TextChanged += (_, _) => { if (k.Building || box.Text == s.Text) return; s.Text = box.Text; k.Changed(); };
        p.Children.Add(new TextBlock { Text = "Text", Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 6, 0, 4) });
        p.Children.Add(box);
        k.Row("Font size", k.Num(() => s.FontSize, v => s.FontSize = v, "px"));
        p.Tag = box;   // fokus na pole tekstu po otwarciu
    }

    private static readonly (FibLabelMode, string)[] FibLabels = [(FibLabelMode.PriceAndPercent, "Percent + price"), (FibLabelMode.Percent, "Percent"), (FibLabelMode.Price, "Price"), (FibLabelMode.None, "None")];

    /// <summary>Podpisy poziomów tylko w procentach albo wcale (Fib arc / ellipse / fans / phi / time — „Data format: None / Percent”).</summary>
    private static UIElement PercentLabels(SettingsKit k, DrawingStyle s) =>
        k.Dropdown(new[] { (FibLabelMode.Percent, "Percent"), (FibLabelMode.None, "None") }, () => s.LabelMode == FibLabelMode.None ? FibLabelMode.None : FibLabelMode.Percent, v => s.LabelMode = v, 140);

    /// <summary>Lista poziomów (włączony, wartość, kolor; „Default” = kolor linii) — wspólna dla narzędzi Fibonacci i Gann.</summary>
    private static void LevelGrid(SettingsKit k, List<FibLevel> levels, string unit, string title)
    {
        k.Section(title);
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var l in levels)
        {
            var lv = l;
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 8, 2) };
            var chk = k.Check("", () => lv.On, v => lv.On = v); chk.Margin = new Thickness(0, 0, 4, 0);
            cell.Children.Add(chk);
            cell.Children.Add(k.Dec(() => lv.Value, v => lv.Value = v, unit, 76));
            var sw = k.ColorSwatch(() => lv.Color, v => lv.Color = v, () => 100, _ => { }, "VaPick06Brush", showOpacity: false); sw.Margin = new Thickness(4, 0, 0, 0);
            cell.Children.Add(sw);
            grid.Children.Add(cell);
        }
        k.Add(grid);
    }

    /// <summary>
    /// Minotauro Move Up / Down: jak Fibonacci retracement bez „Reverse” (kierunek wynika z narzędzia), a przy każdym poziomie pudełko i linia extension
    /// i „Add level”.
    /// </summary>
    private static void MinotauroSettings(SettingsKit k, DrawingStyle s, bool down)
    {
        k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
        k.Row("Labels", k.Dropdown(FibLabels, () => s.LabelMode, v => s.LabelMode = v, 140));
        k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
        k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
        var levels = s.Levels ??= DrawingTools.DefaultMinotauroLevels();
        void All(Action<FibLevel> f) { foreach (var l in levels) f(l); k.Changed(); }
        k.Row("Extension boxes", Inline(k.ActionButton("Show all", () => All(l => l.ExtBox = l.ExtLevel != 0)), k.ActionButton("Hide all", () => All(l => l.ExtBox = false))));
        k.Row("Extension lines", Inline(k.ActionButton("Show all", () => All(l => l.ExtLine = true)), k.ActionButton("Hide all", () => All(l => l.ExtLine = false))));
        k.Section("Levels");
        var list = new StackPanel();
        k.Add(list);
        void LevelRow(FibLevel lv)
        {
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var chk = k.Check("", () => lv.On, v => lv.On = v); chk.Margin = new Thickness(0, 0, 4, 0); chk.ToolTip = "Show the level line";
            top.Children.Add(chk);
            top.Children.Add(k.Dec(() => lv.Value, v => lv.Value = v, "%", 76));
            var sw = k.ColorSwatch(() => lv.Color, v => lv.Color = v, () => 100, _ => { }, "VaPick06Brush", showOpacity: false); sw.Margin = new Thickness(4, 0, 0, 0);
            top.Children.Add(sw);
            top.Children.Add(new TextBlock { Text = "ext", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
            var ext = k.Dec(() => lv.ExtLevel, v => lv.ExtLevel = v, "%", 76); ext.ToolTip = "Extension level (0 = none)";
            top.Children.Add(ext);
            var esw = k.ColorSwatch(() => lv.ExtColor, v => lv.ExtColor = v, () => 100, _ => { }, "MinotauroExtBrush", showOpacity: false); esw.Margin = new Thickness(4, 0, 0, 0);
            top.Children.Add(esw);
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 2) };
            bottom.Children.Add(k.Check("Box", () => lv.ExtBox, v => lv.ExtBox = v));
            bottom.Children.Add(k.Check("Line", () => lv.ExtLine, v => lv.ExtLine = v));
            var lab = k.TextField(() => lv.ExtLabel ?? "", v => lv.ExtLabel = v.Length == 0 ? null : v, 140, 60); lab.ToolTip = "Text under the extension box";
            bottom.Children.Add(lab);
            list.Children.Add(top); list.Children.Add(bottom);
        }
        foreach (var l in levels) LevelRow(l);
        var add = k.ActionButton("Add level", () =>
        {
            if (levels.Count >= 24) return;
            var lv = new FibLevel(100, true) { ExtLine = true };
            levels.Add(lv);
            var was = k.Building; k.Building = true; LevelRow(lv); k.Building = was;
            k.Changed();
        });
        add.Margin = new Thickness(0, 8, 0, 0); add.HorizontalAlignment = HorizontalAlignment.Left;
        k.Add(add);
        k.Note(down
            ? "Move Down: 0% sits at the first click, 100% at the second; 129–429% continue beyond the second. Clicks 3 and 4 set the width of the extension boxes."
            : "Move Up: 0% sits at the second click, 100% at the first; 129–429% continue beyond the first. Clicks 3 and 4 set the width of the extension boxes.");
    }

    private static void FibSettings(SettingsKit k, DrawingStyle s)
    {
        k.SwitchRow("Trend line", () => s.ShowTrendLine, v => s.ShowTrendLine = v);
        k.SwitchRow("Reverse", () => s.Reverse, v => s.Reverse = v);
        k.Row("Labels", k.Dropdown(new[] { (FibLabelMode.PriceAndPercent, "Percent + price"), (FibLabelMode.Percent, "Percent"), (FibLabelMode.Price, "Price"), (FibLabelMode.None, "None") }, () => s.LabelMode, v => s.LabelMode = v, 140));
        k.SwitchRow("Extend left", () => s.LeftRay, v => s.LeftRay = v);
        k.SwitchRow("Extend right", () => s.RightRay, v => s.RightRay = v);
        k.Row("Fill between levels", Inline(k.Switch(() => s.FillLevels, v => s.FillLevels = v), k.Num(() => s.FillOpacity, v => s.FillOpacity = v, "%", 70)));
        k.Section("Levels");
        s.Levels ??= DrawingTools.DefaultFibLevels();
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var l in s.Levels)
        {
            var lv = l;
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 8, 2) };
            var chk = k.Check("", () => lv.On, v => lv.On = v); chk.Margin = new Thickness(0, 0, 4, 0);
            cell.Children.Add(chk);
            cell.Children.Add(k.Dec(() => lv.Value, v => lv.Value = v, "%", 76));
            var sw = k.ColorSwatch(() => lv.Color, v => lv.Color = v, () => 100, _ => { }, "VaPick06Brush", showOpacity: false); sw.Margin = new Thickness(4, 0, 0, 0);
            cell.Children.Add(sw);
            grid.Children.Add(cell);
        }
        k.Add(grid);
        k.Note("Level colour „Default” = the line colour. 0% sits at the second click, 100% at the first (Reverse swaps them).");
    }
}
