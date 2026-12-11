using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VdReplay.App.Views;

/// <summary>
/// Wspólne klocki okienek szybkich ustawień paska VA i okna zębatka (wzór: okna ustawień VDterminala): wiersz = etykieta po lewej,
/// kontrolka wyrównana do prawej; przełącznik (Enabled), lista rozwijana, kontrolka segmentowa, pole liczbowe z jednostką,
/// pola wyboru (wiele z listy) i zwijane sekcje instancji #1–#5. Zmiana wartości wywołuje <c>changed</c> i odświeża stany kontrolek.
/// </summary>
internal sealed class SettingsKit(Panel host, Action changed)
{
    private readonly Panel root = host;
    private readonly List<Action> _refresh = [];
    private readonly List<(StackPanel Body, Action<bool> SetOpen)> _instances = [];
    private Panel _target = host;
    public bool Building;

    private static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    public void Reset() { root.Children.Clear(); _refresh.Clear(); _instances.Clear(); _target = root; OpenInstance = -1; }

    /// <summary>Indeks (od 0) rozwiniętej instancji #1–#5 w okienku; -1 = żadna (zębatka prowadzi wtedy do #1).</summary>
    public int OpenInstance { get; private set; } = -1;

    public void Changed() { if (Building) return; changed(); Refresh(); }

    public void Refresh() { var was = Building; Building = true; foreach (var r in _refresh) r(); Building = was; }

    public void Title(string text, string sub = "Changes apply at once to this chart.")
    {
        _target.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold });
        if (sub.Length > 0) _target.Children.Add(new TextBlock { Text = sub, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 4) });
    }

    /// <summary>Nagłówek grupy jak w klonie (WINDOW, CROSSHAIR): małe wersaliki, odstęp nad.</summary>
    public void Section(string text) =>
        _target.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), Style = Res<Style>("SectionLabel"), Margin = new Thickness(0, 14, 0, 4) });

    public void Note(string text) =>
        _target.Children.Add(new TextBlock { Text = text, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), LineHeight = 16 });

    public void Add(UIElement e) => _target.Children.Add(e);

    /// <summary>Klocki dodane w <paramref name="body"/> trafiają do <paramref name="panel"/> (podsekcja pokazywana warunkowo).</summary>
    public void Into(Panel panel, Action body)
    {
        var was = _target;
        _target = panel;
        try { body(); } finally { _target = was; }
    }

    /// <summary>Wiersz: etykieta po lewej, kontrolka przy prawej krawędzi (stała wysokość 32 px).</summary>
    public Grid Row(string label, UIElement content)
    {
        var g = new Grid { MinHeight = 32 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = label, Foreground = Res<Brush>("TextSoftBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        if (content is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.HorizontalAlignment = HorizontalAlignment.Right; }
        Grid.SetColumn(content, 1);
        g.Children.Add(content);
        _target.Children.Add(g);
        return g;
    }

    /// <summary>Dodatkowa akcja odświeżenia (np. pokazanie/ukrycie wiersza zależnego od innego pola) po każdej zmianie.</summary>
    public void OnRefresh(Action a) { _refresh.Add(a); a(); }

    // ───────────────────────── kontrolki ─────────────────────────

    public CheckBox Switch(Func<bool> get, Action<bool> set) => Bind(new CheckBox { Style = Res<Style>("SettingsSwitch") }, get, set);

    public CheckBox Check(string text, Func<bool> get, Action<bool> set) =>
        Bind(new CheckBox { Style = Res<Style>("SettingsCheck"), Content = text, Margin = new Thickness(0, 5, 12, 5) }, get, set);

    private CheckBox Bind(CheckBox c, Func<bool> get, Action<bool> set)
    {
        c.IsChecked = get();
        void On(object? _, RoutedEventArgs __) { if (Building) return; set(c.IsChecked == true); Changed(); }
        c.Checked += On; c.Unchecked += On;
        _refresh.Add(() => c.IsChecked = get());
        return c;
    }

    public void SwitchRow(string label, Func<bool> get, Action<bool> set) => Row(label, Switch(get, set));

    /// <summary>Wiele pozycji z listy: pola wyboru w dwóch kolumnach.</summary>
    public void Checks(IEnumerable<(string Text, Func<bool> Get, Action<bool> Set)> items, int columns = 2)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = columns, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var (t, get, set) in items) g.Children.Add(Check(t, get, set));
        _target.Children.Add(g);
    }

    /// <summary>
    /// Lista z własną kolejnością: wiersz = uchwyt (przeciąganie myszą) + pole wyboru z nazwą + strzałki trójkąt w górętrójkąt w dół (klik albo klawiatura: Enter/Spacja na strzałce, Alt+↑/↓ na wierszu).
    /// Kolejność listy jest kolejnością w modelu (<paramref name="order"/>); <paramref name="move"/> przenosi element na nowy indeks, miejsce upuszczenia podświetla linia.
    /// </summary>
    public void ReorderList<T>(Func<List<T>> order, Func<T, string> name, Func<T, bool> get, Action<T, bool> set, Action<T, int> move) where T : notnull
    {
        const double RowH = 30;
        var list = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        var rows = new Dictionary<T, Grid>();
        var bars = new Dictionary<T, (Rectangle Top, Rectangle Bottom)>();
        var dragging = false; T dragItem = default!;
        foreach (var item in order()) rows[item] = BuildRow(item);
        foreach (var item in order()) list.Children.Add(rows[item]);

        Grid BuildRow(T item)
        {
            var g = new Grid { Height = RowH, Background = Brushes.Transparent, Focusable = false };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dots = new GeometryGroup();
            foreach (var cx in new[] { 1.5, 6.5 }) foreach (var cy in new[] { 1.5, 6.5, 11.5 }) dots.Children.Add(new EllipseGeometry(new Point(cx, cy), 1.3, 1.3));
            var grip = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag to reorder", Child = new Path { Data = dots, Fill = Res<Brush>("MutedBrush"), Width = 8, Height = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Stretch = Stretch.None } };
            g.Children.Add(grip);

            var chk = Check(name(item), () => get(item), v => set(item, v)); chk.Margin = new Thickness(2, 0, 8, 0); chk.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chk, 1); g.Children.Add(chk);

            Button Arrow(string geo, string tip, int delta)
            {
                var b = new Button { Style = Res<Style>("GhostButton"), Width = 26, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), ToolTip = tip, Margin = new Thickness(1, 0, 0, 0),
                    Content = new Path { Data = Geometry.Parse(geo), Stroke = Res<Brush>("MutedBrush"), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 9, Height = 6, Stretch = Stretch.None } };
                b.Click += (_, _) => Step(item, delta, b);
                return b;
            }
            var up = Arrow("M0.5,5 L4.5,1 L8.5,5", "Move up", -1); var down = Arrow("M0.5,1 L4.5,5 L8.5,1", "Move down", +1);
            Grid.SetColumn(up, 2); Grid.SetColumn(down, 3); g.Children.Add(up); g.Children.Add(down);

            var top = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Top, Fill = Res<Brush>("AccentBrush"), Visibility = Visibility.Hidden, IsHitTestVisible = false, RadiusX = 1, RadiusY = 1 };
            var bot = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Fill = Res<Brush>("AccentBrush"), Visibility = Visibility.Hidden, IsHitTestVisible = false, RadiusX = 1, RadiusY = 1 };
            Grid.SetColumnSpan(top, 4); Grid.SetColumnSpan(bot, 4); g.Children.Add(top); g.Children.Add(bot);
            bars[item] = (top, bot);

            g.MouseEnter += (_, _) => { if (!dragging) g.Background = Res<Brush>("HoverBrush"); };
            g.MouseLeave += (_, _) => g.Background = Brushes.Transparent;
            g.KeyDown += (_, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) return;
                var k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k is Key.Up or Key.Down) { Step(item, k == Key.Up ? -1 : 1, e.OriginalSource as IInputElement); e.Handled = true; }
            };

            // przeciąganie uchwytem: pozycja myszy względem listy → miejsce wstawienia (przed wierszem p), linia pokazuje cel
            grip.MouseLeftButtonDown += (_, e) => { dragging = true; dragItem = item; g.Opacity = 0.55; grip.CaptureMouse(); e.Handled = true; };
            grip.MouseMove += (_, e) => { if (dragging && dragItem.Equals(item)) ShowDrop(Slot(e.GetPosition(list).Y), item); };
            grip.MouseLeftButtonUp += (_, e) =>
            {
                if (!dragging) return;
                var p = Slot(e.GetPosition(list).Y);
                dragging = false; g.Opacity = 1; grip.ReleaseMouseCapture(); HideDrops();
                var from = order().IndexOf(item); var to = p > from ? p - 1 : p;
                if (to != from) { move(item, to); ApplyOrder(); Changed(); }
            };
            grip.LostMouseCapture += (_, _) => { if (!dragging) return; dragging = false; g.Opacity = 1; HideDrops(); };
            return g;
        }

        int Slot(double y) => Math.Clamp((int)Math.Round(y / RowH), 0, list.Children.Count);
        void HideDrops() { foreach (var (t, b) in bars.Values) { t.Visibility = Visibility.Hidden; b.Visibility = Visibility.Hidden; } }
        void ShowDrop(int slot, T item)
        {
            HideDrops();
            var o = order(); var from = o.IndexOf(item); var to = slot > from ? slot - 1 : slot;
            if (to == from) return;   // upuszczenie nie zmieni kolejności
            if (slot < o.Count) bars[o[slot]].Top.Visibility = Visibility.Visible; else bars[o[^1]].Bottom.Visibility = Visibility.Visible;
        }
        void ApplyOrder()
        {
            var o = order();
            var same = o.Count == list.Children.Count;
            for (var i = 0; same && i < o.Count; i++) same = ReferenceEquals(list.Children[i], rows[o[i]]);
            if (same) return;
            list.Children.Clear();
            foreach (var item in o) list.Children.Add(rows[item]);
        }
        void Step(T item, int delta, IInputElement? focusBack)
        {
            var o = order(); var from = o.IndexOf(item); var to = from + delta;
            if (from < 0 || to < 0 || to >= o.Count) return;
            move(item, to); ApplyOrder(); Changed();
            if (focusBack is UIElement fe) fe.Focus();
        }
        _refresh.Add(ApplyOrder);
        _target.Children.Add(list);
    }

    /// <summary>Lista rozwijana (jedna wartość z wielu).</summary>
    public ComboBox Dropdown<T>(IEnumerable<(T Value, string Label)> items, Func<T> get, Action<T> set, double width = 150)
    {
        var list = items.ToList();
        var cb = new ComboBox { Width = width };
        foreach (var (_, l) in list) cb.Items.Add(new ComboBoxItem { Content = l });
        int Index() => list.FindIndex(x => EqualityComparer<T>.Default.Equals(x.Value, get()));
        cb.SelectedIndex = Index();
        cb.SelectionChanged += (_, _) => { if (Building || cb.SelectedIndex < 0) return; set(list[cb.SelectedIndex].Value); Changed(); };
        _refresh.Add(() => cb.SelectedIndex = Index());
        return cb;
    }

    /// <summary>Kontrolka segmentowa: krótki wybór jednej z kilku opcji, wybrana podświetlona.</summary>
    public Border Segment(params (string Text, Func<bool> Sel, Action Click)[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (t, sel, click) in items)
        {
            var item = new ChipItem(t, t) { IsSelected = sel() };
            var b = new Button { Style = Res<Style>("SegmentButton"), Content = t, DataContext = item };
            b.Click += (_, _) => { click(); Changed(); };
            _refresh.Add(() => item.IsSelected = sel());
            p.Children.Add(b);
        }
        return new Border { Style = Res<Style>("SegmentTrack"), Child = p };
    }

    /// <summary>Pole liczbowe z jednostką wpisaną w pole po prawej (muted) — prawa krawędź równa z przełącznikami i listami.
    /// Enter lub utrata fokusu zatwierdza; zła wartość wraca do poprzedniej.</summary>
    public Grid Num(Func<int> get, Action<int> set, string unit = "", double width = 0)
    {
        var unitW = unit.Length == 0 ? 0 : Math.Ceiling(unit.Length * 6.2) + 6;
        if (width <= 0) width = 56 + unitW;
        var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = width, Text = get().ToString(CultureInfo.InvariantCulture), Padding = new Thickness(8, 0, 8 + unitW, 0) };
        void Commit()
        {
            if (int.TryParse(tb.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) { set(v); Changed(); }
            tb.Text = get().ToString(CultureInfo.InvariantCulture);
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        _refresh.Add(() => { if (!tb.IsKeyboardFocused) tb.Text = get().ToString(CultureInfo.InvariantCulture); });
        var g = new Grid { Width = width };
        g.Children.Add(tb);
        if (unitW > 0) g.Children.Add(new TextBlock { Text = unit, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 1) });
        return g;
    }

    /// <summary>Pole liczby dziesiętnej (kropka albo przecinek) z jednostką po prawej; Enter lub utrata fokusu zatwierdza, zła wartość wraca do poprzedniej.</summary>
    public Grid Dec(Func<double> get, Action<double> set, string unit = "", double width = 0, string format = "0.###")
    {
        var unitW = unit.Length == 0 ? 0 : Math.Ceiling(unit.Length * 6.2) + 6;
        if (width <= 0) width = 64 + unitW;
        string Show() => get().ToString(format, CultureInfo.InvariantCulture);
        var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = width, Text = Show(), Padding = new Thickness(8, 0, 8 + unitW, 0) };
        void Commit()
        {
            if (double.TryParse(tb.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) && !double.IsInfinity(v)) { set(v); Changed(); }
            tb.Text = Show();
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        _refresh.Add(() => { if (!tb.IsKeyboardFocused) tb.Text = Show(); });
        var g = new Grid { Width = width };
        g.Children.Add(tb);
        if (unitW > 0) g.Children.Add(new TextBlock { Text = unit, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 1) });
        return g;
    }

    /// <summary>Pole godziny „HH:mm” (minuty od północy) z jednostką po prawej (np. „PL”). Enter/utrata fokusu zatwierdza; zły zapis wraca do poprzedniego.</summary>
    public Grid Time(Func<int> get, Action<int> set, string? unit = null, double width = 78)
    {
        unit ??= VdReplay.Core.Charting.MarketTime.DisplayLabel;
        var unitW = Math.Ceiling(unit.Length * 6.2) + 6;
        var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = width, Text = VdReplay.Core.OrderFlow.VaSessions.Hhmm(get()), Padding = new Thickness(8, 0, 8 + unitW, 0) };
        void Commit()
        {
            if (VdReplay.Core.OrderFlow.VaSessions.TryParseHhmm(tb.Text, out var v)) { set(v); Changed(); }
            tb.Text = VdReplay.Core.OrderFlow.VaSessions.Hhmm(get());
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        _refresh.Add(() => { if (!tb.IsKeyboardFocused) tb.Text = VdReplay.Core.OrderFlow.VaSessions.Hhmm(get()); });
        var g = new Grid { Width = width };
        g.Children.Add(tb);
        g.Children.Add(new TextBlock { Text = unit, Foreground = Res<Brush>("MutedBrush"), FontSize = 11.5, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 1) });
        return g;
    }

    /// <summary>Przełącznik + pole liczbowe (np. Value area 70 %, Level 1 300 %).</summary>
    public StackPanel SwitchNum(Func<bool> on, Action<bool> setOn, Func<int> get, Action<int> set, string unit = "%")
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var sw = Switch(on, setOn); sw.Margin = new Thickness(0, 0, 12, 0);
        p.Children.Add(sw);
        p.Children.Add(Num(get, set, unit));
        return p;
    }

    /// <summary>Pole liczbowe + lista (np. okres: 1 + Hours).</summary>
    public StackPanel NumDropdown<T>(Func<int> get, Action<int> set, IEnumerable<(T, string)> items, Func<T> getU, Action<T> setU, double numW = 52, double listW = 104)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(Num(get, set, "", numW));
        var d = Dropdown(items, getU, setU, listW); d.Margin = new Thickness(6, 0, 0, 0);
        p.Children.Add(d);
        return p;
    }

    private static readonly (VdReplay.Core.OrderFlow.HistoryUnit, string)[] HistoryUnits =
        [(VdReplay.Core.OrderFlow.HistoryUnit.Hours, "Hours"), (VdReplay.Core.OrderFlow.HistoryUnit.Days, "Days"), (VdReplay.Core.OrderFlow.HistoryUnit.Weeks, "Weeks"), (VdReplay.Core.OrderFlow.HistoryUnit.Months, "Months")];

    /// <summary>
    /// Pole „History” narzędzia: liczba + jednostka (Hours / Days / Weeks / Months) + „All” (bez ograniczenia). Narzędzie liczy i rysuje tylko to, co leży nie dalej
    /// niż ta wartość od ostatnich danych wykresu (w replayu od T). Przy „All” liczba i jednostka są wyszarzone.
    /// </summary>
    public StackPanel History(Func<VdReplay.Core.OrderFlow.HistorySpan> get)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var num = Num(() => get().Value, v => get().Value = v, "", 48);
        var unit = Dropdown(HistoryUnits, () => get().Unit, u => get().Unit = u, 88); unit.Margin = new Thickness(6, 0, 0, 0);
        var all = Check("All", () => get().All, v => get().All = v); all.Margin = new Thickness(10, 0, 0, 0);
        void Sync() { var on = !get().All; num.IsEnabled = unit.IsEnabled = on; num.Opacity = unit.Opacity = on ? 1 : 0.45; }
        OnRefresh(Sync);
        p.Children.Add(num); p.Children.Add(unit); p.Children.Add(all);
        return p;
    }

    public Button ActionButton(string text, Action click)
    {
        var b = new Button { Content = text, MinHeight = 28, Padding = new Thickness(12, 3, 12, 3), FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    // ───────────────────────── próbka koloru z popupem ─────────────────────────

    /// <summary>Liczba gotowych kolorów w siatce (klucze <c>VaPick01Brush</c>…<c>VaPick16Brush</c> w Palette.xaml).</summary>
    public const int PickCount = 16;

    /// <summary>
    /// Próbka koloru (mały prostokąt) — klik otwiera popup: siatka gotowych kolorów, suwak krycia, pole HEX i „Default”. Kolor jest zapisywany jako tekst HEX
    /// (<c>null</c> = kolor domyślny z palety, <paramref name="defaultKey"/>), zmiana działa od razu. Pole HEX przyjmuje 6 lub 3 cyfry, z „#” lub bez.
    /// </summary>
    public Button ColorSwatch(Func<string?> get, Action<string?> set, Func<int> getOpacity, Action<int> setOpacity, string defaultKey = "VaBrush", bool showOpacity = true)
    {
        Color Current() => VdReplay.Core.OrderFlow.ProfileColor.TryParse(get(), out var r, out var g, out var b) ? System.Windows.Media.Color.FromRgb(r, g, b) : Res<SolidColorBrush>(defaultKey).Color;
        var fill = new SolidColorBrush(Current());
        var chip = new Border { Width = 22, Height = 16, CornerRadius = new CornerRadius(4), Background = fill, BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1) };
        var btn = new Button { Style = Res<Style>("GhostButton"), Content = chip, Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, ToolTip = "Color", Cursor = Cursors.Hand };

        uint Argb() { var c = Current(); return ((uint)Math.Round(Math.Clamp(getOpacity(), 0, 100) * 2.55) << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B; }
        var picker = new ColorPalettePicker(Argb(), showOpacity, 5, () => { set(null); Changed(); });
        picker.ColorChanged += v =>
        {
            if (Building) return;
            set(VdReplay.Core.OrderFlow.ProfileColor.Format((byte)(v >> 16), (byte)(v >> 8), (byte)v));
            if (showOpacity) setOpacity((int)Math.Round((v >> 24) / 2.55));
            Changed();
        };
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = btn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 2,
            Child = new Border { Background = Res<Brush>("PanelBrush"), BorderBrush = Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 12, 8, 12), Margin = new Thickness(0, 0, 8, 8), Child = picker,
                                 Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.5 } },
        };
        TextBlock.SetForeground(popup.Child, Res<Brush>("TextBrush"));
        popup.Closed += (_, _) => picker.Commit();
        btn.Tag = popup;   // zrzuty ekranu biorą stąd zawartość popupu
        btn.Click += (_, _) => popup.IsOpen = !popup.IsOpen;

        void Sync()
        {
            var was = Building; Building = true;
            fill.Color = Current();
            picker.SetColor(Argb());
            Building = was;
        }
        _refresh.Add(Sync);
        Sync();
        return btn;
    }

    /// <summary>Zwijana sekcja strony ustawień (GENERAL, ADVANCE…): nagłówek z strzałką; <paramref name="body"/> dodaje wiersze do jej wnętrza.</summary>
    public void Fold(string title, Action body, bool open = true)
    {
        var chevron = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L4,4 L0,8"), Stroke = Res<Brush>("MutedBrush"), StrokeThickness = 1.5, Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(chevron);
        head.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Style = Res<Style>("SectionLabel"), VerticalAlignment = VerticalAlignment.Center });
        var btn = new Button { Style = Res<Style>("SettingsHeaderButton"), Content = head, Height = 30, Padding = new Thickness(4, 0, 8, 0), Margin = new Thickness(0, 10, 0, 2) };
        var content = new StackPanel();
        var save = _target; _target = content; body(); _target = save;
        void SetOpen(bool o) { content.Visibility = o ? Visibility.Visible : Visibility.Collapsed; chevron.RenderTransform = new RotateTransform(o ? 90 : 0); }
        SetOpen(open);
        btn.Click += (_, _) => SetOpen(content.Visibility != Visibility.Visible);
        _target.Children.Add(btn); _target.Children.Add(content);
    }

    /// <summary>
    /// Zwijana grupa z przełącznikiem w nagłówku: strzałka + nazwa + przełącznik po prawej; <paramref name="body"/> dodaje wiersze do wnętrza.
    /// Grupy rozwijają się niezależnie. Wyłączona grupa ma przygaszoną nazwę.
    /// </summary>
    public void Group(string title, Func<bool> on, Action<bool> setOn, Action body, bool open = false)
    {
        var box = new Border { BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 2, 0, 2) };
        var outer = new StackPanel();
        var chevron = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L4,4 L0,8"), Stroke = Res<Brush>("MutedBrush"), StrokeThickness = 1.5, Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
        var name = new TextBlock { Text = title.ToUpperInvariant(), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(chevron); head.Children.Add(name);
        var btn = new Button { Style = Res<Style>("SettingsHeaderButton"), Content = head, Height = 32, Padding = new Thickness(4, 0, 8, 0) };
        var sw = Switch(on, setOn);
        var headRow = new Grid();
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headRow.Children.Add(btn);
        Grid.SetColumn(sw, 1); headRow.Children.Add(sw);
        outer.Children.Add(headRow);
        var content = new StackPanel { Margin = new Thickness(26, 0, 0, 6) };
        var save = _target; _target = content; body(); _target = save;
        outer.Children.Add(content);
        box.Child = outer;
        _target.Children.Add(box);
        void SetOpen(bool o) { content.Visibility = o ? Visibility.Visible : Visibility.Collapsed; chevron.RenderTransform = new RotateTransform(o ? 90 : 0); }
        SetOpen(open);
        _refresh.Add(() => name.Foreground = on() ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush"));
        name.Foreground = on() ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush");
        btn.Click += (_, _) => SetOpen(content.Visibility != Visibility.Visible);
    }

    /// <summary>Pole tekstowe (krótki tekst własny); Enter lub utrata fokusu zatwierdza.</summary>
    public TextBox TextField(Func<string> get, Action<string> set, double width = 150, int maxLength = 40)
    {
        var tb = new TextBox { Style = Res<Style>("SettingsNum"), Width = width, TextAlignment = TextAlignment.Left, MaxLength = maxLength, Text = get() };
        void Commit() { if (tb.Text != get()) { set(tb.Text); Changed(); } }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        _refresh.Add(() => { if (!tb.IsKeyboardFocused) tb.Text = get(); });
        return tb;
    }

    /// <summary>Wybór pliku dźwiękowego WAV: nazwa pliku (albo „System sound”) i przycisk „…”; pusty zapis = dźwięk systemowy.</summary>
    public StackPanel FilePick(Func<string> get, Action<string> set)
    {
        var name = new TextBlock { Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Width = 120, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
        var pick = new Button { Content = "…", MinHeight = 26, MinWidth = 30, Padding = new Thickness(8, 2, 8, 2), ToolTip = "Choose a WAV file (empty = system sound)" };
        var clear = new Button { Content = "×", MinHeight = 26, MinWidth = 26, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Back to the system sound" };
        void Sync() { var f = get(); name.Text = f.Length == 0 ? "System sound" : System.IO.Path.GetFileName(f); name.ToolTip = f.Length == 0 ? null : f; clear.IsEnabled = f.Length > 0; }
        pick.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "WAV sound (*.wav)|*.wav", Title = "Alert sound" };
            if (dlg.ShowDialog() == true) { set(dlg.FileName); Changed(); }
        };
        clear.Click += (_, _) => { set(""); Changed(); };
        _refresh.Add(Sync); Sync();
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(name); p.Children.Add(pick); p.Children.Add(clear);
        return p;
    }

    // ───────────────────────── zwijane sekcje instancji (#1–#5) ─────────────────────────

    /// <summary>
    /// Zwijana sekcja instancji: nagłówek „#1 · Volume · 1 Hour” (skrót aktualnych ustawień) + przełącznik Enabled po prawej;
    /// rozwinięta jest najwyżej jedna. <paramref name="body"/> dodaje wiersze treści (kit pisze wtedy do sekcji).
    /// </summary>
    public void Instance(string number, Func<string> summary, Func<bool> on, Action<bool> setOn, Action body, bool open, UIElement? headExtra = null)
    {
        var box = new Border { BorderBrush = Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 2, 0, 2) };
        var outer = new StackPanel();
        var chevron = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L4,4 L0,8"), Stroke = Res<Brush>("MutedBrush"), StrokeThickness = 1.5, Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
        var num = new TextBlock { Text = number, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 26 };
        var sum = new TextBlock { Foreground = Res<Brush>("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(chevron); Grid.SetColumn(num, 1); head.Children.Add(num); Grid.SetColumn(sum, 2); head.Children.Add(sum);
        var btn = new Button { Style = Res<Style>("SettingsHeaderButton"), Content = head, Height = 32, Padding = new Thickness(4, 0, 8, 0) };
        var sw = Switch(on, setOn);
        var headRow = new Grid();
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headRow.Children.Add(btn);
        if (headExtra is FrameworkElement hx) { hx.VerticalAlignment = VerticalAlignment.Center; hx.Margin = new Thickness(0, 0, 10, 0); Grid.SetColumn(hx, 1); headRow.Children.Add(hx); }
        Grid.SetColumn(sw, 2); headRow.Children.Add(sw);
        outer.Children.Add(headRow);

        var content = new StackPanel { Margin = new Thickness(26, 0, 0, 6) };
        var save = _target; _target = content; body(); _target = save;
        outer.Children.Add(content);
        box.Child = outer;
        _target.Children.Add(box);

        void Summary() { sum.Text = summary(); num.Foreground = on() ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush"); }
        void SetOpen(bool o) { content.Visibility = o ? Visibility.Visible : Visibility.Collapsed; chevron.RenderTransform = new RotateTransform(o ? 90 : 0); }
        var index = _instances.Count;
        Summary(); SetOpen(open);
        if (open) OpenInstance = index;
        _refresh.Add(Summary);
        _instances.Add((content, SetOpen));
        btn.Click += (_, _) =>
        {
            var wasOpen = content.Visibility == Visibility.Visible;
            foreach (var (_, s) in _instances) s(false);   // rozwinięta tylko jedna
            SetOpen(!wasOpen);
            OpenInstance = wasOpen ? -1 : index;
        };
    }
}
