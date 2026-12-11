using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using VdReplay.App.Theme;
using VdReplay.Core.Theming;

namespace VdReplay.App.Views;

/// <summary>
/// zębatka → Appearance: wybór motywu, duplikat / zmiana nazwy / usunięcie / import / eksport, lista kolorów pogrupowana po ludzku
/// (próbnik HSV + HEX + przezroczystość, „Default” per kolor i dla całego motywu), wyszukiwarka i podgląd na żywo.
/// Wbudowane motywy są tylko do odczytu. Edycje własnego motywu zapisują się od razu do &lt;data&gt;/themes; całą apkę przemalowuje „Apply and restart”.
/// </summary>
internal sealed class AppearanceView : Border
{
    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private readonly ThemeCatalog _cat;
    private ThemeFile _theme;
    private Dictionary<string, uint> _colors = [];
    private IReadOnlyDictionary<string, uint> _base = ThemeCatalog.Defaults;
    private bool _editedActive;
    private string _query = "";

    private readonly ComboBox _themes = new() { Width = 230 };
    private readonly TextBox _name;
    private readonly TextBlock _note, _status, _active;
    private readonly Button _dup, _del, _import, _export, _resetAll, _apply;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 14, 0) };
    private readonly Border _previewHost = new();
    private readonly TextBox _search;
    private readonly Popup _popup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, VerticalOffset = 2 };
    private readonly List<Row> _rows = [];
    private bool _building;

    private sealed record Row(ThemeKeyInfo Info, FrameworkElement Root, SolidColorBrush Chip, Button Swatch, TextBlock Hex, Button Reset);

    public AppearanceView(ThemeCatalog cat, string selected)
    {
        _cat = cat;
        _theme = cat.Get(selected);
        Background = Res<Brush>("BackBrush");
        TextBlock.SetForeground(this, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(this, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(this, 12.5);

        var root = new Grid { Margin = new Thickness(20, 14, 20, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ── nagłówek: motyw i akcje ──
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "Appearance", FontSize = 14, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock { Text = "Colors of the whole app. Drawings, indicators and profiles with their own color keep it; new ones take defaults from the theme.", Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 10), TextWrapping = TextWrapping.Wrap });
        var bar = new WrapPanel();
        bar.Children.Add(Lbl("Theme"));
        _themes.SelectionChanged += (_, _) => { if (!_building && _themes.SelectedItem is ComboBoxItem { Tag: ThemeFile t }) Select(t); };
        bar.Children.Add(_themes);
        _dup = Btn("New theme", Duplicate, "Create your own theme, starting from the colors of this one");
        _del = Btn("Delete", Delete, "Delete this theme (built-in themes cannot be deleted)");
        _import = Btn("Import…", Import, "Add a theme from a .json file");
        _export = Btn("Export…", Export, "Save this theme to a .json file to share it");
        foreach (var b in new[] { _dup, _del, _import, _export }) bar.Children.Add(b);
        head.Children.Add(bar);

        var nameRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        var nl = Lbl("Name"); DockPanel.SetDock(nl, Dock.Left); nameRow.Children.Add(nl);
        _name = new TextBox { Style = Res<Style>("SettingsNum"), Width = 230, TextAlignment = TextAlignment.Left, MaxLength = 40, HorizontalAlignment = HorizontalAlignment.Left };
        _name.LostFocus += (_, _) => RenameCommit();
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { RenameCommit(); Keyboard.ClearFocus(); } };
        DockPanel.SetDock(_name, Dock.Left); nameRow.Children.Add(_name);
        _note = new TextBlock { Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        nameRow.Children.Add(_note);
        head.Children.Add(nameRow);

        _search = new TextBox { Style = Res<Style>("SettingsNum"), Width = 230, TextAlignment = TextAlignment.Left, MaxLength = 40, ToolTip = "Search colors by name, group or key" };
        _search.TextChanged += (_, _) => { _query = _search.Text; Filter(); };
        var sRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        sRow.Children.Add(Lbl("Search")); sRow.Children.Add(_search);
        head.Children.Add(sRow);
        root.Children.Add(head);

        // ── lista kolorów | podgląd ──
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        var pv = new StackPanel { Width = 350 };
        pv.Children.Add(new TextBlock { Text = "LIVE PREVIEW", Style = Res<Style>("SectionLabel"), Margin = new Thickness(0, 0, 0, 6) });
        pv.Children.Add(_previewHost);
        Grid.SetColumn(pv, 1); body.Children.Add(pv);
        Grid.SetRow(body, 1); root.Children.Add(body);

        // ── stopka: status, reset całego motywu, zastosowanie ──
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };
        _apply = new Button { Style = Res<Style>("PrimaryButton"), Content = "Apply and restart", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Save the theme choice and restart the app (layout and replay position are kept)" };
        _apply.Click += (_, _) => { _popup.IsOpen = false; ThemeService.ApplyAndRestart?.Invoke(_theme.Name); };
        _resetAll = Btn("Reset all colors", ResetAll, "Set every color of this theme back to its default");
        DockPanel.SetDock(_apply, Dock.Right); DockPanel.SetDock(_resetAll, Dock.Right);
        foot.Children.Add(_apply); foot.Children.Add(_resetAll);
        var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _active = new TextBlock { Foreground = Res<Brush>("TextSoftBrush"), FontSize = 12 };
        _status = new TextBlock { Foreground = Res<Brush>("DangerBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        st.Children.Add(_active); st.Children.Add(_status);
        foot.Children.Add(st);
        Grid.SetRow(foot, 2); root.Children.Add(foot);

        _popup.Closed += (_, _) => { _picker?.Commit(); SaveIfUser(); };
        Child = root;
        BuildRows();
        if (_cat.Errors.Count > 0) _status.Text = "Some theme files could not be read: " + string.Join("; ", _cat.Errors);
        Select(_theme);
    }

    private static TextBlock Lbl(string t) => new() { Text = t, Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center, Width = 54 };

    private static Button Btn(string text, Action click, string tip)
    {
        var b = new Button { Content = text, MinHeight = 26, Padding = new Thickness(10, 2, 10, 2), FontSize = 12, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    // ── wiersze kolorów ──

    private void BuildRows()
    {
        foreach (var g in ThemeKeys.Groups)
        {
            var section = new StackPanel { Tag = g };
            section.Children.Add(new TextBlock { Text = g.ToUpperInvariant(), Style = Res<Style>("SectionLabel"), Margin = new Thickness(0, 12, 0, 4) });
            foreach (var info in ThemeKeys.All.Where(k => k.Group == g)) section.Children.Add(BuildRow(info));
            _list.Children.Add(section);
        }
    }

    private FrameworkElement BuildRow(ThemeKeyInfo info)
    {
        var g = new Grid { MinHeight = 34 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fill = new SolidColorBrush();
        var swatch = new Button
        {
            Style = Res<Style>("GhostButton"), Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, Cursor = Cursors.Hand, ToolTip = "Pick a color", VerticalAlignment = VerticalAlignment.Center,
            Content = new Border { Width = 30, Height = 20, CornerRadius = new CornerRadius(5), Background = fill, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1) },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = info.Label, TextTrimming = TextTrimming.CharacterEllipsis });
        if (info.Hint.Length > 0) text.Children.Add(new TextBlock { Text = info.Hint, Foreground = Res<Brush>("MutedBrush"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        var hex = new TextBlock { Foreground = Res<Brush>("MutedBrush"), FontFamily = Res<FontFamily>("CodeFont"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var reset = new Button { Content = "Default", MinHeight = 24, Padding = new Thickness(8, 1, 8, 1), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Back to the theme's default color" };
        Grid.SetColumn(text, 1); Grid.SetColumn(hex, 2); Grid.SetColumn(reset, 3);
        g.Children.Add(swatch); g.Children.Add(text); g.Children.Add(hex); g.Children.Add(reset);
        var row = new Row(info, g, fill, swatch, hex, reset);
        swatch.Click += (_, _) => OpenPicker(row);
        reset.Click += (_, _) => SetColor(info.Key, _base[info.Key]);
        _rows.Add(row);
        return g;
    }

    private void SyncRows()
    {
        foreach (var r in _rows)
        {
            var c = _colors[r.Info.Key];
            r.Chip.Color = ThemeService.ToColor(c);
            r.Hex.Text = ThemeFile.FormatColor(c);
            r.Swatch.IsEnabled = !_theme.BuiltIn;
            r.Reset.IsEnabled = !_theme.BuiltIn && c != _base[r.Info.Key];
        }
    }

    private void Filter()
    {
        foreach (var r in _rows) r.Root.Visibility = ThemeKeys.Matches(r.Info, _query) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in _list.Children.OfType<StackPanel>())
            s.Visibility = s.Children.OfType<Grid>().Any(x => x.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Wyszukiwarka (też dla zrzutów).</summary>
    internal void Search(string q) => _search.Text = q;

    private ColorPalettePicker? _picker;

    private void OpenPicker(Row row)
    {
        var picker = new ColorPalettePicker(_colors[row.Info.Key]);
        _picker = picker;
        picker.ColorChanged += v => SetColor(row.Info.Key, v);
        var head = new TextBlock { Text = row.Info.Label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        var body = new StackPanel { Children = { head, picker } };
        _popup.PlacementTarget = row.Swatch;
        _popup.Child = new Border
        {
            Background = Res<Brush>("PanelBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 8), Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.5 },
        };
        TextBlock.SetForeground(_popup.Child, Res<Brush>("TextBrush"));   // popup nie dziedziczy z okna
        TextBlock.SetFontFamily(_popup.Child, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(_popup.Child, 12.5);
        _popup.IsOpen = true;
    }

    /// <summary>Treść otwartego próbnika (zrzuty ekranu rysują ją ręcznie — RenderTargetBitmap nie widzi popupów).</summary>
    internal (FrameworkElement Content, FrameworkElement Anchor)? PickerFor(string key)
    {
        var row = _rows.FirstOrDefault(r => r.Info.Key == key);
        if (row is null) return null;
        OpenPicker(row);
        var c = (FrameworkElement)_popup.Child;
        _popup.IsOpen = false;
        _popup.Child = null;
        return (c, row.Swatch);
    }

    // ── stan motywu ──

    private void Select(ThemeFile t)
    {
        _popup.IsOpen = false;
        _theme = t;
        _colors = ThemeCatalog.ColorsOf(t);
        _base = ThemeCatalog.BaseOf(t);
        _building = true;
        _themes.Items.Clear();
        foreach (var x in _cat.All)
        {
            var item = new ComboBoxItem { Content = x.BuiltIn ? x.Name + "  (built-in)" : x.Name, Tag = x };
            _themes.Items.Add(item);
            if (x == t) _themes.SelectedItem = item;
        }
        _building = false;
        _name.Text = t.Name;
        _name.IsEnabled = !t.BuiltIn;
        _note.Text = t.BuiltIn ? "Built-in theme, read-only. Click New theme to make your own and change its colors." : "Your theme. Changes are saved at once.";
        _del.IsEnabled = !t.BuiltIn;
        Refresh();
    }

    private void Refresh()
    {
        SyncRows();
        _resetAll.IsEnabled = !_theme.BuiltIn && _rows.Any(r => _colors[r.Info.Key] != _base[r.Info.Key]);
        var isActive = string.Equals(_theme.Name, ThemeService.ActiveName, StringComparison.OrdinalIgnoreCase);
        _active.Text = "Active theme: " + ThemeService.ActiveName + (isActive && _editedActive ? " (changed — restart to see it everywhere)" : "");
        _apply.IsEnabled = ThemeService.ApplyAndRestart is not null && (!isActive || _editedActive);
        _previewHost.Child = ThemePreview.Build(_colors);
    }

    /// <summary>Zmiana jednego koloru (próbnik, „Default”, zrzuty): od razu w wierszu i w podglądzie.</summary>
    internal void SetColor(string key, uint argb)
    {
        if (_theme.BuiltIn) return;
        _colors[key] = argb;
        _theme.Colors[key] = ThemeFile.FormatColor(argb);
        if (string.Equals(_theme.Name, ThemeService.ActiveName, StringComparison.OrdinalIgnoreCase)) _editedActive = true;
        _dirty = true;
        if (!_popup.IsOpen) SaveIfUser();   // przeciąganie w próbniku zapisuje raz, po zamknięciu okienka
        Refresh();
    }

    private bool _dirty;
    private void SaveIfUser()
    {
        if (!_dirty || _theme.BuiltIn) return;
        _dirty = false;
        Try(() => _cat.Save(_theme));
    }

    private void Try(Action a)
    {
        try { a(); _status.Text = ""; }
        catch (Exception ex) when (ex is ThemeFormatException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
    }

    internal ThemeFile Current => _theme;

    internal void Duplicate() => Try(() => { SaveIfUser(); Select(_cat.Duplicate(_theme)); });

    private void Delete()
    {
        if (_theme.BuiltIn) return;
        if (MessageBox.Show(Window.GetWindow(this), $"Delete the theme \"{_theme.Name}\"?", "Appearance", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        Try(() => { _cat.Delete(_theme); Select(_cat.Get(ThemeService.ActiveName)); });
    }

    private void RenameCommit()
    {
        if (_theme.BuiltIn || _name.Text.Trim() == _theme.Name) return;
        var wasActive = string.Equals(_theme.Name, ThemeService.ActiveName, StringComparison.OrdinalIgnoreCase);
        Try(() => { _cat.Rename(_theme, _name.Text); if (wasActive) _editedActive = true; Select(_theme); });
        _name.Text = _theme.Name;
    }

    private void ResetAll()
    {
        if (_theme.BuiltIn) return;
        foreach (var k in _base.Keys) _theme.Colors[k] = ThemeFile.FormatColor(_base[k]);
        _colors = ThemeCatalog.ColorsOf(_theme);
        if (string.Equals(_theme.Name, ThemeService.ActiveName, StringComparison.OrdinalIgnoreCase)) _editedActive = true;
        _dirty = true; SaveIfUser();
        Refresh();
    }

    private void Import()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "VD Replay theme (*.json)|*.json", Title = "Import theme" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Try(() => Select(_cat.Import(dlg.FileName)));
    }

    private void Export()
    {
        SaveIfUser();
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "VD Replay theme (*.json)|*.json", Title = "Export theme", FileName = ThemeCatalog.SafeFileName(_theme.Name) + ".json" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Try(() => ThemeCatalog.Export(_theme, dlg.FileName));
    }
}

/// <summary>Okno zębatka → Appearance (jedno na raz, bez paska systemowego — jak okno zębatka AI).</summary>
public sealed class AppearanceWindow : Window
{
    private static AppearanceWindow? _current;

    public static void Open(Window? owner)
    {
        if (ThemeService.Catalog is null) return;
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        _current = new AppearanceWindow { Owner = owner };
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private AppearanceWindow()
    {
        Width = 1080; Height = 780; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 820; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Appearance";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        ThemeService.Catalog!.Reload();
        Content = AiSettingsWindow.Frame(new AppearanceView(ThemeService.Catalog, ThemeService.ActiveName), "Appearance", Close, DragMove);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
    }
}

/// <summary>Mały podgląd motywu: panel z tekstami, przyciski, fragment wykresu (świece, wolumen, siatka, oś, POC/VA, TP/SL, kupno/sprzedaż), siatka kolorów i TPO.</summary>
internal static class ThemePreview
{
    // świece podglądu: (open, high, low, close) w punktach skali 0..100
    private static readonly (double O, double H, double L, double C)[] Bars =
    [
        (40, 46, 36, 44), (44, 50, 42, 48), (48, 49, 40, 42), (42, 45, 34, 36), (36, 41, 33, 40), (40, 52, 39, 51), (51, 58, 49, 56),
        (56, 57, 47, 49), (49, 55, 46, 54), (54, 63, 53, 61), (61, 64, 55, 57), (57, 60, 50, 52), (52, 59, 51, 58), (58, 66, 56, 64),
    ];

    public static FrameworkElement Build(IReadOnlyDictionary<string, uint> c)
    {
        SolidColorBrush B(string k, double op = 1) { var b = new SolidColorBrush(ThemeService.ToColor(c[k])) { Opacity = op }; b.Freeze(); return b; }
        TextBlock T(string s, string k, double size = 12, bool bold = false) => new() { Text = s, Foreground = B(k), FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        Border Chip(string s, string back, string fore, string? edge = null) => new()
        {
            Background = B(back), BorderBrush = edge is null ? null : B(edge), BorderThickness = new Thickness(edge is null ? 0 : 1), CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Child = T(s, fore, 12, true),
        };

        var root = new StackPanel();
        var shell = new Border { Background = B("BackColor"), BorderBrush = B("LineStrongColor"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Child = root };

        // panel z tekstami
        var panel = new StackPanel();
        panel.Children.Add(T("Panel title", "TextColor", 13, true));
        panel.Children.Add(T("Secondary text, labels", "TextSoftColor"));
        panel.Children.Add(T("Muted hint", "MutedColor", 11.5));
        panel.Children.Add(T("Error: connection lost", "DangerColor", 11.5));
        root.Children.Add(new Border { Background = B("PanelColor"), BorderBrush = B("LineColor"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Child = panel });

        // przyciski
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        buttons.Children.Add(Chip("Button", "ControlColor", "TextColor", "LineStrongColor"));
        buttons.Children.Add(Chip("Hover", "HoverColor", "TextColor"));
        buttons.Children.Add(Chip("Accent", "AccentColor", "OnAccentColor"));
        buttons.Children.Add(Chip("Input", "InsetColor", "TextSoftColor", "LineColor"));
        root.Children.Add(buttons);

        // fragment wykresu
        const double W = 328, H = 190, Axis = 52, VolH = 30;
        var cv = new Canvas { Width = W, Height = H, ClipToBounds = true, Background = B("InsetColor") };
        double plotW = W - Axis, plotH = H - VolH - 8;
        double Y(double p) => 8 + (100 - p) / 70 * plotH - 30 / 70.0 * plotH;   // skala 30..100
        for (var i = 1; i < 5; i++) cv.Children.Add(new Line { X1 = 0, X2 = plotW, Y1 = i * plotH / 5, Y2 = i * plotH / 5, Stroke = B("LineColor"), StrokeThickness = 1 });
        for (var i = 1; i < 5; i++) cv.Children.Add(new Line { X1 = i * plotW / 5, X2 = i * plotW / 5, Y1 = 0, Y2 = H, Stroke = B("LineColor"), StrokeThickness = 1 });
        var va = new Rectangle { Width = plotW, Height = Y(44) - Y(56), Fill = B("VaColor", 0.12) };
        Canvas.SetTop(va, Y(56)); cv.Children.Add(va);
        cv.Children.Add(new Line { X1 = 0, X2 = plotW, Y1 = Y(49), Y2 = Y(49), Stroke = B("PocColor"), StrokeThickness = 1.5 });
        cv.Children.Add(new Line { X1 = plotW * 0.55, X2 = plotW, Y1 = Y(66), Y2 = Y(66), Stroke = B("AccentColor"), StrokeThickness = 1.5, StrokeDashArray = [4, 3] });
        cv.Children.Add(new Line { X1 = plotW * 0.55, X2 = plotW, Y1 = Y(46), Y2 = Y(46), Stroke = B("ImbSellColor"), StrokeThickness = 1.5, StrokeDashArray = [4, 3] });
        var step = plotW / (Bars.Length + 1);
        for (var i = 0; i < Bars.Length; i++)
        {
            var (o, h, l, cl) = Bars[i];
            var up = cl >= o;
            var side = up ? "CandleUp" : "CandleDown";
            var x = step * (i + 0.6);
            cv.Children.Add(new Line { X1 = x + 5, X2 = x + 5, Y1 = Y(h), Y2 = Y(l), Stroke = B(side + "WickColor"), StrokeThickness = 1 });
            var body = new Rectangle { Width = 10, Height = Math.Max(1, Math.Abs(Y(o) - Y(cl))), Fill = B(side + "BodyColor"), Stroke = B(side + "BorderColor"), StrokeThickness = 1 };
            Canvas.SetLeft(body, x); Canvas.SetTop(body, Math.Min(Y(o), Y(cl))); cv.Children.Add(body);
            var vol = new Rectangle { Width = 10, Height = 6 + (i * 7 % 22), Fill = B(up ? "AccentColor" : "DownColor", 0.45) };
            Canvas.SetLeft(vol, x); Canvas.SetTop(vol, H - vol.Height); cv.Children.Add(vol);
        }
        void Tag(string s, double y, string back, string fore) { var t = Chip(s, back, fore); t.Padding = new Thickness(4, 1, 4, 1); t.CornerRadius = new CornerRadius(3); t.Child = T(s, fore, 10.5, true); Canvas.SetLeft(t, plotW * 0.57); Canvas.SetTop(t, y - 9); cv.Children.Add(t); }
        Tag("TP", Y(66), "AccentColor", "OnAccentColor");
        Tag("SL", Y(46), "ImbSellColor", "OnAccentColor");
        var buy = T("+412", "ImbBuyColor", 11, true); Canvas.SetLeft(buy, 8); Canvas.SetTop(buy, 4); cv.Children.Add(buy);
        var sell = T("-287", "ImbSellColor", 11, true); Canvas.SetLeft(sell, 48); Canvas.SetTop(sell, 4); cv.Children.Add(sell);
        cv.Children.Add(new Line { X1 = plotW, X2 = plotW, Y1 = 0, Y2 = H, Stroke = B("LineStrongColor"), StrokeThickness = 1 });
        foreach (var p in new[] { 90, 70, 50, 40 })
        {
            var t = T((29400 + p * 2).ToString(System.Globalization.CultureInfo.InvariantCulture), "TextSoftColor", 10.5);
            Canvas.SetLeft(t, plotW + 8); Canvas.SetTop(t, Y(p) - 7); cv.Children.Add(t);
        }
        var last = new Border { Background = B("ControlColor"), Padding = new Thickness(5, 1, 5, 1), Child = T("29528", "TextColor", 10.5, true) };
        Canvas.SetLeft(last, plotW + 2); Canvas.SetTop(last, Y(64) - 8); cv.Children.Add(last);
        root.Children.Add(new Border { BorderBrush = B("LineColor"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = cv });

        // footprint, siatka kolorów, TPO
        var fp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (k, op, s) in new[] { ("FpBidColor", 0.55, "128"), ("FpAskColor", 0.55, "311"), ("PocColor", 0.35, "POC"), ("ImbBuyColor", 0.3, "Imb+"), ("ImbSellColor", 0.3, "Imb-") })
            fp.Children.Add(new Border { Background = B(k, op), Width = 58, Height = 20, Margin = new Thickness(0, 0, 4, 0), Child = new TextBlock { Text = s, Foreground = B("TextColor"), FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        root.Children.Add(fp);
        var grid = new UniformGrid { Columns = 16, Margin = new Thickness(0, 8, 0, 0), Height = 14 };
        for (var i = 1; i <= 16; i++) grid.Children.Add(new Border { Background = B($"VaPick{i:00}"), Margin = new Thickness(1), CornerRadius = new CornerRadius(2) });
        root.Children.Add(grid);
        var heat = new UniformGrid { Columns = 7, Margin = new Thickness(0, 6, 0, 0), Height = 14 };
        for (var i = 1; i <= 6; i++) heat.Children.Add(new Border { Background = B($"TpoHeat{i}"), Margin = new Thickness(1), CornerRadius = new CornerRadius(2) });
        heat.Children.Add(new Border { Background = B("MinotauroExtColor"), Margin = new Thickness(1), CornerRadius = new CornerRadius(2) });
        root.Children.Add(heat);
        return shell;
    }
}
