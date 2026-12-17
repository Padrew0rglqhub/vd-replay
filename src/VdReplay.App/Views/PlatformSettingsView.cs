using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using VdReplay.Core.Settings;

namespace VdReplay.App.Views;

/// <summary>
/// Okno ustawień platformy (e7h, makieta <c>design/makieta/ustawienia-*.png</c>): z lewej kategorie z ikonami, z prawej treść kategorii,
/// u góry wyszukiwarka (nazwy i opisy wszystkich ustawień), na dole „Reset this page” i „Close”. Zmiany działają od razu i od razu idą do
/// settings.json (<see cref="ReplayViewModel.MarkSettingsDirty"/>). Okna, które już były (Appearance, AI, Get data, Prop mode), zostają osobne:
/// kategoria pokazuje opis i „Open…”.
/// </summary>
internal sealed partial class PlatformSettingsView : Border
{
    /// <summary>Kategorie: nazwa, ikona, podtytuł strony.</summary>
    internal static readonly (string Name, string Icon, string Sub)[] Categories =
    [
        ("General", "IconAdjust", "Basic behaviour of the app."),
        ("Replay", "IconPlay", "How the replay clock and the replay bar behave."),
        ("Charts", "IconCandles", "Defaults shared by all charts. One chart's own settings: the gear on that chart."),
        ("Trading (SIM)", "IconTrade", "Simulated account defaults — nothing here touches a real broker."),
        ("Prop mode", "IconShield", "Prop firm challenge on the simulated account."),
        ("Appearance", "IconBrush", "Theme and colors of the whole app."),
        ("Windows & workspaces", "IconLayout", "How panels behave inside the workspace."),
        ("Data", "IconDatabase", "Market data on this computer."),
        ("AI & MCP", "IconAiChat", "Assistant, AI journal and the MCP server for your AI app."),
        ("Hotkeys", "IconKeyboard", "Keyboard and mouse shortcuts (read only)."),
        ("About", "IconInfo", "Version, licenses and the data folder."),
    ];

    private sealed record RowInfo(string Category, string Name, string Desc);

    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private readonly ShellViewModel _vm;
    private readonly AppSettings _s;
    private readonly StackPanel _page = new() { Margin = new Thickness(26, 18, 26, 24) };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _nav = new() { Margin = new Thickness(10, 10, 10, 10) };
    private readonly TextBox _search;
    private readonly Button _reset;
    private readonly List<(string Name, ChipItem Item)> _navItems = [];
    private readonly List<RowInfo> _index = [];
    private readonly List<(string Name, Border El)> _rows = [];
    private SettingsKit _k;
    private string _cat = "General";
    private string _buildCat = "";
    private bool _indexing;

    /// <summary>Okno-właściciel (dla okien „Open…”); null w zrzutach.</summary>
    internal Window? OwnerWindow { get; set; }
    internal string Category => _cat;

    public PlatformSettingsView(ShellViewModel vm, Action? close = null, Action? drag = null)
    {
        _vm = vm;
        _s = vm.Replay.Settings ?? new AppSettings();
        _k = new SettingsKit(_page, OnChanged);
        Background = Res<Brush>("BackBrush");
        BorderBrush = Res<Brush>("LineStrongBrush");
        BorderThickness = new Thickness(1);
        TextBlock.SetForeground(this, Res<Brush>("TextBrush"));
        TextBlock.SetFontFamily(this, Res<FontFamily>("UiFont"));
        TextBlock.SetFontSize(this, 12.5);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });

        // ── nagłówek: tytuł, wyszukiwarka, krzyżyk ──
        var head = new Grid { Background = Res<Brush>("BackBrush") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = "Settings", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) });
        _search = new TextBox { Style = Res<Style>("SettingsNum"), TextAlignment = TextAlignment.Left, Height = 32, Padding = new Thickness(30, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search all settings by name and description" };
        var hint = new TextBlock { Text = "Search settings...", Foreground = Res<Brush>("MutedBrush"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(31, 0, 0, 1) };
        var sbox = new Grid { MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, Width = 420, VerticalAlignment = VerticalAlignment.Center };
        sbox.Children.Add(_search);
        sbox.Children.Add(new Theme.Icon { Data = Res<Geometry>("IconSearch"), Width = 15, Height = 15, Foreground = Res<Brush>("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false });
        sbox.Children.Add(hint);
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Show(); };
        _search.KeyDown += (_, e) => { if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Text = ""; e.Handled = true; } };
        Grid.SetColumn(sbox, 1); head.Children.Add(sbox);
        var x = new Button { Style = Res<Style>("CaptionCloseButton"), ToolTip = "Close (Esc)", Content = new Theme.Icon { Data = Res<Geometry>("IconClose"), Width = 18, Height = 18 } };
        x.Click += (_, _) => close?.Invoke();
        Grid.SetColumn(x, 2); head.Children.Add(x);
        if (drag is not null) head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) drag(); };
        var headB = new Border { Child = head, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
        root.Children.Add(headB);

        // ── treść: kategorie + strona ──
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (name, icon, _) in Categories)
        {
            var item = new ChipItem(name, name);
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Theme.Icon { Data = Res<Geometry>(icon), Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Style = Res<Style>("SettingsNavButton"), Content = sp, DataContext = item, Height = 34, Margin = new Thickness(0, 1, 0, 1) };
            var n = name;
            b.Click += (_, _) => { _search.Text = ""; Select(n); };
            _nav.Children.Add(b);
            _navItems.Add((name, item));
        }
        var navB = new Border { Child = _nav, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 1, 0) };
        body.Children.Add(navB);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page };
        Grid.SetColumn(_scroll, 1); body.Children.Add(_scroll);
        Grid.SetRow(body, 1); root.Children.Add(body);

        // ── stopka ──
        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rsp = new StackPanel { Orientation = Orientation.Horizontal };
        rsp.Children.Add(new Theme.Icon { Data = Res<Geometry>("IconReset"), Width = 15, Height = 15, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        rsp.Children.Add(new TextBlock { Text = "Reset this page", VerticalAlignment = VerticalAlignment.Center });
        _reset = new Button { Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(10, 0, 0, 0), Content = rsp, Foreground = Res<Brush>("TextSoftBrush"), ToolTip = "Back to the default values of this page" };
        _reset.Click += (_, _) => ResetPage();
        foot.Children.Add(_reset);
        var note = new TextBlock { Text = "Changes apply right away.", Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        Grid.SetColumn(note, 1); foot.Children.Add(note);
        var ok = new Button { Style = Res<Style>("PrimaryButton"), Content = "Close", Width = 78, Height = 32, Margin = new Thickness(0, 0, 18, 0) };
        ok.Click += (_, _) => close?.Invoke();
        Grid.SetColumn(ok, 2); foot.Children.Add(ok);
        var footB = new Border { Child = foot, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(footB, 2); root.Children.Add(footB);

        Child = root;
        BuildIndex();
        Select(_cat);
    }

    // ───────────────────────── nawigacja ─────────────────────────

    /// <summary>Pokazuje kategorię (wyszukiwanie czyszczone przez wołającego).</summary>
    internal void Select(string category)
    {
        if (!Categories.Any(c => c.Name == category)) category = "General";
        _cat = category;
        foreach (var (n, it) in _navItems) it.IsSelected = n == category;
        Show();
    }

    /// <summary>Wyszukiwanie (zrzuty i testy): wpisuje tekst do pola.</summary>
    internal void Search(string text) => _search.Text = text;

    private void Show()
    {
        var q = _search.Text.Trim();
        if (q.Length > 0) { ShowResults(q); return; }
        _rows.Clear();
        _k.Building = true;
        _k.Reset();
        _buildCat = _cat;
        var (name, _, sub) = Categories.First(c => c.Name == _cat);
        PageTitle(name, sub);
        Build(_cat);
        _k.Building = false;
        _reset.IsEnabled = HasReset(_cat);
        _reset.Opacity = _reset.IsEnabled ? 1 : 0.45;
        _scroll.ScrollToTop();
    }

    private void PageTitle(string title, string sub)
    {
        _k.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold });
        if (sub.Length > 0) _k.Add(new TextBlock { Text = sub, Foreground = Res<Brush>("TextSoftBrush"), Margin = new Thickness(0, 3, 0, 6), TextWrapping = TextWrapping.Wrap });
    }

    /// <summary>Indeks wyszukiwarki: wszystkie strony budowane raz do niewidocznego panelu (same nazwy i opisy wierszy).</summary>
    private void BuildIndex()
    {
        var real = _k;
        _indexing = true;
        try
        {
            foreach (var (name, _, _) in Categories)
            {
                _k = new SettingsKit(new StackPanel(), () => { }) { Building = true };
                _buildCat = name;
                Build(name);
            }
        }
        finally { _indexing = false; _k = real; _rows.Clear(); }
    }

    /// <summary>Wyniki wyszukiwania: wiersze pasujące nazwą, opisem albo nazwą kategorii; klik = kategoria i podświetlony wiersz.</summary>
    private void ShowResults(string q)
    {
        _rows.Clear();
        _k.Building = true;
        _k.Reset();
        foreach (var (_, it) in _navItems) it.IsSelected = false;
        var hits = _index.Where(r => Has(r.Name, q) || Has(r.Desc, q) || Has(r.Category, q)).ToList();
        PageTitle("Search results", hits.Count == 0 ? $"Nothing matches “{q}”." : $"{hits.Count} setting{(hits.Count == 1 ? "" : "s")} match “{q}”.");
        string? lastCat = null;
        foreach (var h in hits)
        {
            if (h.Category != lastCat) { _k.Section(h.Category); lastCat = h.Category; }
            var sp = new StackPanel { Margin = new Thickness(10, 7, 10, 7) };
            var name = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Highlight(name, h.Name, q);
            sp.Children.Add(name);
            if (h.Desc.Length > 0)
            {
                var d = new TextBlock { Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                Highlight(d, h.Desc, q);
                sp.Children.Add(d);
            }
            // wynik = wiersz do kliknięcia (nie Button: szablon przycisku centruje treść)
            var b = new Border { Child = sp, Background = Brushes.Transparent, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, ToolTip = "Go to this setting in " + h.Category };
            b.MouseEnter += (_, _) => b.Background = Res<Brush>("HoverBrush");
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            var hit = h;
            b.MouseLeftButtonUp += (_, _) => Reveal(hit.Category, hit.Name);
            _k.Add(b);
        }
        _k.Building = false;
        _reset.IsEnabled = false; _reset.Opacity = 0.45;
        _scroll.ScrollToTop();
    }

    private static bool Has(string text, string q) => text.Contains(q, StringComparison.OrdinalIgnoreCase);

    /// <summary>Zrzuty / kontrole: liczba wierszy w indeksie, trafienia zapytania, reset bieżącej strony.</summary>
    internal int IndexCount => _index.Count;
    internal IEnumerable<string> Matches(string q) => _index.Where(r => Has(r.Name, q) || Has(r.Desc, q) || Has(r.Category, q)).Select(r => r.Category + " / " + r.Name);
    internal void ResetForTest() => ResetPage();

    /// <summary>Tekst z podświetlonymi wystąpieniami <paramref name="q"/> (tło = akcent motywu, przygaszony).</summary>
    private static void Highlight(TextBlock tb, string text, string q)
    {
        var mark = Res<Brush>("AccentBrush").Clone(); mark.Opacity = 0.28; mark.Freeze();
        var i = 0;
        while (i < text.Length)
        {
            var j = text.IndexOf(q, i, StringComparison.OrdinalIgnoreCase);
            if (j < 0) { tb.Inlines.Add(new Run(text[i..])); break; }
            if (j > i) tb.Inlines.Add(new Run(text[i..j]));
            tb.Inlines.Add(new Run(text.Substring(j, q.Length)) { Background = mark, Foreground = Res<Brush>("TextBrush") });
            i = j + q.Length;
        }
    }

    /// <summary>Przejście do wiersza: kategoria, przewinięcie i podświetlenie na chwilę.</summary>
    internal void Reveal(string category, string name)
    {
        _search.Text = "";
        Select(category);
        if (_rows.FirstOrDefault(r => r.Name == name).El is not { } el) return;
        var mark = Res<Brush>("AccentBrush").Clone(); mark.Opacity = 0.14; mark.Freeze();
        el.Background = mark;
        Dispatcher.BeginInvoke(() => el.BringIntoView(), DispatcherPriority.Loaded);
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        t.Tick += (_, _) => { t.Stop(); el.Background = Brushes.Transparent; };
        t.Start();
    }

    // ───────────────────────── wiersze ─────────────────────────

    /// <summary>Wiersz jak w makiecie: nazwa (pogrubiona) i opis pod nią po lewej, kontrolka po prawej, linia pod spodem.</summary>
    private Border Row(string name, string desc, UIElement? control)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
        left.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (desc.Length > 0) left.Children.Add(new TextBlock { Text = desc, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(left);
        if (control is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.HorizontalAlignment = HorizontalAlignment.Right; }
        if (control is not null) { Grid.SetColumn(control, 1); g.Children.Add(control); }
        var b = new Border { Child = g, BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 9, 4, 9), MinHeight = 46, Background = Brushes.Transparent };
        _k.Add(b);
        _rows.Add((name, b));
        if (_indexing) _index.Add(new RowInfo(_buildCat, name, desc));
        return b;
    }

    /// <summary>Zmiana wartości: zapis ustawień (settings.json) — skutki uboczne robią setery stron.</summary>
    private void OnChanged() => _vm.Replay.MarkSettingsDirty();

    /// <summary>Przycisk akcji w stylu linku (zielony tekst, jak „Open” / „Manage…” w makiecie).</summary>
    private static Button Link(string text, Action click, bool enabled = true, string? tip = null)
    {
        var b = new Button
        {
            Style = Res<Style>("GhostButton"), Width = double.NaN, Height = 28, Padding = new Thickness(8, 0, 8, 0), IsEnabled = enabled, ToolTip = tip,
            Content = new TextBlock { Text = text, Foreground = Res<Brush>(enabled ? "AccentBrush" : "MutedBrush"), FontWeight = FontWeights.SemiBold },
        };
        ToolTipService.SetShowOnDisabled(b, true);
        b.Click += (_, _) => click();
        return b;
    }

    private static TextBlock Value(string text) =>
        new() { Text = text, Foreground = Res<Brush>("TextSoftBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380, TextAlignment = TextAlignment.Right };
}

/// <summary>Okno ustawień platformy (jedno na raz, bez paska systemowego, przeciągane za nagłówek, Esc zamyka) — ⚙ na górnym pasku i „Platform settings” na dashboardzie.</summary>
internal sealed class PlatformSettingsWindow : Window
{
    private static PlatformSettingsWindow? _current;
    internal PlatformSettingsView View { get; }
    /// <summary>Otwarte okno ustawień albo null (przewodnik: krok „Add your data”).</summary>
    internal static PlatformSettingsWindow? Current => _current is { IsLoaded: true } w ? w : null;

    public static void Open(Window? owner, ShellViewModel vm, string? category = null)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); if (category is not null) w.View.Select(category); return; }
        _current = new PlatformSettingsWindow(vm) { Owner = owner };
        if (category is not null) _current.View.Select(category);
        _current.Closed += (_, _) => _current = null;
        _current.Show();
    }

    private PlatformSettingsWindow(ShellViewModel vm)
    {
        Width = 1060; Height = 720; ShowInTaskbar = false;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize; MinWidth = 760; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackBrush");
        Title = "Settings";
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        View = new PlatformSettingsView(vm, Close, DragMove) { OwnerWindow = this };
        Content = View;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            if (Keyboard.FocusedElement is TextBox tb && tb.Text.Length > 0) return;   // Esc w wyszukiwarce czyści tekst (pole samo)
            Close();
        };
    }
}
