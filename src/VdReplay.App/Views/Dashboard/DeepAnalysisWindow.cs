using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VdReplay.Core.Charting;
using VdReplay.Core.Stats;

namespace VdReplay.App.Views.Dashboard;

/// <summary>Deep analysis (e7g C) — osobne okno jak ustawienia, dla jednej sesji albo wszystkich sesji razem.</summary>
internal sealed class DeepAnalysisWindow : Window
{
    private DeepAnalysisWindow(DeepAnalysisView view)
    {
        Width = 1280; Height = 900; MinWidth = 900; MinHeight = 500; ShowInTaskbar = true;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ink.B("BackBrush");
        Title = view.TitleText;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Content = DeepAnalysisView.Frame(view, Close, DragMove);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>Otwiera okno dla sesji (<paramref name="session"/>) albo dla wszystkich (<paramref name="session"/> = null, <paramref name="all"/> = lista sesji).</summary>
    public static void Open(Window? owner, SessionEntry? session, IReadOnlyList<SessionEntry> all, double be, IReadOnlyList<SessionDef>? sessions)
    {
        var w = new DeepAnalysisWindow(new DeepAnalysisView(session, all, be, sessions));
        if (owner is { IsLoaded: true }) w.Owner = owner;
        w.Show();
    }
}

/// <summary>
/// Treść Deep analysis wg makiety deep-analysis-v1: kalendarz miesiąca ze strzałkami (klik w dzień = trade'y dnia), wynik wg godziny (NY),
/// dnia tygodnia i miesiąca, częstotliwość, strona (pierścień udziału + podwójny pierścień WR) i sesja rynkowa (4 radary). Przełącznik metryki R / $.
/// </summary>
internal sealed class DeepAnalysisView : UserControl
{
    private readonly SessionEntry? _session;
    private readonly IReadOnlyList<SessionEntry> _entries;
    private readonly TradeStats _st;
    private readonly StackPanel _page = new() { Margin = new Thickness(18, 6, 18, 24) };
    private bool _usd;
    private DateOnly _month;
    private DateOnly? _day;
    internal Action? MetricChanged;

    public DeepAnalysisView(SessionEntry? session, IReadOnlyList<SessionEntry> all, double be, IReadOnlyList<SessionDef>? sessions)
    {
        _session = session;
        _entries = session is null ? all : [session];
        _st = TradeStats.Of(_entries.SelectMany(e => e.Trades), be, sessions);
        var last = _st.Calendar.Count > 0 ? _st.Calendar.Keys.Max() : DateOnly.FromDateTime(DateTime.Today);
        _month = new DateOnly(last.Year, last.Month, 1);
        Foreground = Ink.Text; FontFamily = Kit.Res<FontFamily>("UiFont"); FontSize = 13;
        Background = Ink.B("BackBrush");
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page };
        Build();
    }

    public string TitleText => "Deep analysis — " + (_session?.Name ?? "All sessions");
    public string SubText => _session is { } s
        ? $"{s.Symbol} · {s.Period} · {_st.Count} trades"
        : $"{_entries.Count} sessions · {_st.Count} trades";
    public bool Usd => _usd;

    public void SetMetric(bool usd) { if (_usd == usd) return; _usd = usd; Build(); MetricChanged?.Invoke(); }

    /// <summary>Zrzuty: dzień z największą liczbą trade'ów, z listą trade'ów pod kalendarzem.</summary>
    internal void PickBusiestDay()
    {
        if (_st.Calendar.Count == 0) return;
        var d = _st.Calendar.Values.OrderByDescending(c => c.Trades).ThenBy(c => c.Day).First().Day;
        _month = new DateOnly(d.Year, d.Month, 1); _day = d;
        Build();
    }

    private double V(Bucket b) => _usd ? b.NetUsd : b.NetR;
    private string M(double v) => _usd ? Fmt.Usd(v) : Fmt.R(v);

    private void Build()
    {
        _page.Children.Clear();
        _page.Children.Add(Kit.Heading("Calendar"));
        _page.Children.Add(Kit.Card(Calendar(), 14));

        _page.Children.Add(Kit.Heading("Performance by time"));
        var hours = _st.ByHour.Where(b => b.Name != TradeStats.OtherHours || b.Trades > 0).ToList();
        var labels = hours.Select(b => b.Name.EndsWith(":00", StringComparison.Ordinal) ? b.Name[..^3] : b.Name).ToList();
        _page.Children.Add(Pair(
            ChartCard($"Net {(_usd ? "$" : "R")} by hour (NY)", hours.Select(V).ToList(), labels, true, i => $"{hours[i].Name}: {M(V(hours[i]))} · {hours[i].Trades} trades"),
            ChartCard("Win rate by hour (%)", hours.Select(b => b.WinRate * 100).ToList(), labels, false, i => $"{hours[i].Name}: {Fmt.Pct(hours[i].Trades > 0 ? hours[i].WinRate : null)} of {hours[i].Trades}")));

        _page.Children.Add(Kit.Heading("Performance by day"));
        var days = _st.ByWeekday.Where((b, i) => i < 5 || b.Trades > 0).ToList();
        _page.Children.Add(Pair(
            ChartCard($"Net {(_usd ? "$" : "R")} by weekday", days.Select(V).ToList(), days.Select(b => b.Name).ToList(), true, i => $"{days[i].Name}: {M(V(days[i]))}"),
            ChartCard("Trades by weekday", days.Select(b => (double)b.Trades).ToList(), days.Select(b => b.Name).ToList(), false, i => $"{days[i].Name}: {days[i].Trades} trades")));

        _page.Children.Add(Kit.Heading("Performance by month"));
        var mo = _st.ByMonth;
        _page.Children.Add(ChartCard($"Net {(_usd ? "$" : "R")} by month (market time)", mo.Select(V).ToList(), mo.Select(b => b.Name).ToList(), true, i => $"{mo[i].Name}: {M(V(mo[i]))} · {mo[i].Trades} trades"));

        _page.Children.Add(Kit.Heading("Average trade frequency"));
        _page.Children.Add(FrequencyRow());

        _page.Children.Add(Kit.Heading("Performance by side"));
        _page.Children.Add(SideRow());

        _page.Children.Add(Kit.Heading("Performance by session"));
        _page.Children.Add(SessionRow());
        var note = Kit.Small("Sessions: Asia and London from the chart's session list (Time separators), New York 9:30–16:00 NY, Off-session = 16:00 NY until the Asia open.", null, 10.5);
        note.Margin = new Thickness(2, 8, 0, 0);
        _page.Children.Add(note);
    }

    // ───────────────────────── kalendarz ─────────────────────────
    private StackPanel Calendar()
    {
        var sp = new StackPanel();
        var head = Kit.Cols(0, 0, 0, 1);
        Button Nav(string icon, int delta)
        {
            var b = new Button { Style = Kit.Res<Style>("GhostButton"), Content = Kit.Icon(icon, 15), Width = 28, Height = 26, ToolTip = delta < 0 ? "Previous month" : "Next month" };
            b.Click += (_, _) => { _month = _month.AddMonths(delta); _day = null; Build(); };
            return b;
        }
        head.Children.Add(Kit.At(Nav("IconChevronLeft", -1), 0));
        head.Children.Add(Kit.At(new TextBlock { Text = _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, 1));
        head.Children.Add(Kit.At(Nav("IconChevronRight", 1), 2));
        var cells = _st.Calendar.Values.Where(c => c.Day.Year == _month.Year && c.Day.Month == _month.Month).ToList();
        var sum = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink.Soft, FontSize = 12 };
        var tot = cells.Sum(c => _usd ? c.Usd : c.R);
        sum.Inlines.Add(new System.Windows.Documents.Run("Month: "));
        sum.Inlines.Add(new System.Windows.Documents.Run(M(tot)) { Foreground = Ink.Of(tot), FontWeight = FontWeights.SemiBold });
        sum.Inlines.Add(new System.Windows.Documents.Run($" · {cells.Sum(c => c.Trades)} trades · {cells.Count(c => (_usd ? c.Usd : c.R) > 0)}/{cells.Count} green days"));
        head.Children.Add(Kit.At(sum, 3));
        sp.Children.Add(head);

        var names = new UniformGrid { Columns = 7, Margin = new Thickness(-3, 10, -3, 0) };
        sp.Children.Add(names);
        var grid = new UniformGrid { Columns = 7, Margin = new Thickness(-3, 0, -3, 0) };
        foreach (var n in TradeStats.WeekdayNames) names.Children.Add(new TextBlock { Text = n.ToUpperInvariant(), Foreground = Ink.Muted, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) });
        var lead = ((int)_month.DayOfWeek + 6) % 7;
        for (var i = 0; i < lead; i++) grid.Children.Add(new FrameworkElement());
        var dim = DateTime.DaysInMonth(_month.Year, _month.Month);
        for (var d = 1; d <= dim; d++)
        {
            var day = new DateOnly(_month.Year, _month.Month, d);
            grid.Children.Add(DayCellView(day, _st.Calendar.GetValueOrDefault(day)));
        }
        sp.Children.Add(grid);
        if (_day is { } sel) sp.Children.Add(DayTrades(sel));
        return sp;
    }

    private Border DayCellView(DateOnly day, DayCell? c)
    {
        var v = c is null ? 0 : _usd ? c.Usd : c.R;
        var g = new Grid();
        Kit.Rows(g, 3);
        g.Children.Add(new TextBlock { Text = day.Day.ToString(CultureInfo.InvariantCulture), Foreground = Ink.Muted, FontSize = 10.5 });
        if (c is not null)
        {
            var n = new TextBlock { Text = c.Trades + "×", Foreground = Ink.Muted, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right };
            g.Children.Add(n);
            g.Children.Add(Kit.At(new TextBlock { Text = M(v), Foreground = Ink.Of(v), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) }, 0, 1));
            g.Children.Add(Kit.At(new TextBlock { Text = _usd ? Fmt.R(c.R) : Fmt.Usd(c.Usd), Foreground = Ink.Of(v), FontSize = 10.5, Opacity = 0.85 }, 0, 2));
        }
        var colorKey = v < 0 ? "LossColor" : "AccentColor";
        var b = new Border
        {
            Child = g, Height = 72, Margin = new Thickness(3), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6),
            Background = c is null ? Ink.B("ControlBrush") : Ink.Alpha(colorKey, 0.16),
            BorderBrush = _day == day ? Ink.Text : c is null ? Ink.Line : Ink.Alpha(colorKey, 0.6), BorderThickness = new Thickness(_day == day ? 1.5 : 1),
            Cursor = c is null ? null : Cursors.Hand,
            ToolTip = c is null ? null : $"{day:ddd dd.MM.yyyy}: {c.Trades} trades, {c.Wins} wins — click for the list",
        };
        if (c is not null) b.MouseLeftButtonUp += (_, _) => { _day = _day == day ? null : day; Build(); };
        return b;
    }

    private Border DayTrades(DateOnly day)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = $"Trades on {day.ToString("dddd dd.MM.yyyy", CultureInfo.InvariantCulture)}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var sessions = _entries.ToDictionary(e => e.Id, e => e.Name);
        foreach (var t in _st.TradesOn(day).OrderBy(t => t.EntryUs))
        {
            var g = Kit.Cols(-130, -60, -60, -90, -90, -70, 1);
            g.Margin = new Thickness(0, 3, 0, 0);
            void C(int col, string s, Brush? b = null) => g.Children.Add(Kit.At(new TextBlock { Text = s, FontSize = 12, Foreground = b ?? Ink.Text, TextTrimming = TextTrimming.CharacterEllipsis }, col));
            C(0, MarketTime.ToDisplay(t.EntryUs / 1_000_000).ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " → " + MarketTime.ToDisplay(t.ExitUs / 1_000_000).ToString("HH:mm", CultureInfo.InvariantCulture));
            C(1, t.Symbol);
            C(2, t.Side > 0 ? "Buy" : "Sell", t.Side > 0 ? Ink.Profit : Ink.Loss);
            C(3, Fmt.R(t.R), t.R is { } r ? Ink.Of(r) : Ink.Muted);
            C(4, Fmt.Usd(t.Pnl), Ink.Of(t.Pnl));
            C(5, Fmt.Dur(t.DurationSec), Ink.Soft);
            if (_session is null) C(6, sessions.GetValueOrDefault(t.SessionId, ""), Ink.Muted);
            sp.Children.Add(g);
        }
        return new Border { Background = Ink.B("InsetBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0), Child = sp };
    }

    // ───────────────────────── wykresy ─────────────────────────
    private static Grid Pair(UIElement a, UIElement b)
    {
        var g = Kit.Cols(1, 1);
        g.Children.Add(Kit.At(a, 0));
        if (a is FrameworkElement fa) fa.Margin = new Thickness(0, 0, 6, 0);
        if (b is FrameworkElement fb) fb.Margin = new Thickness(6, 0, 0, 0);
        g.Children.Add(Kit.At(b, 1));
        return g;
    }

    private static Border ChartCard(string title, List<double> values, List<string> labels, bool signed, Func<int, string> tip)
    {
        var sp = new StackPanel();
        sp.Children.Add(Kit.Label(title));
        sp.Children.Add(new BarChart { Height = 170, Margin = new Thickness(0, 12, 0, 0), Values = values, Labels = labels, Signed = signed, Tip = tip });
        return Kit.Card(sp, 14);
    }

    private Grid FrequencyRow()
    {
        var days = new HashSet<long>();
        foreach (var e in _entries) days.UnionWith(e.Activity.MarketDaySet);
        var secs = _entries.Select(e => e.Activity.BacktestSec).Where(s => s is not null).ToList();
        double? hours = secs.Count > 0 ? secs.Sum(s => s!.Value) / 3600 : null;
        var f = _st.FrequencyOf(days.Count, hours);
        var est = _entries.Any(e => e.Activity.Estimated);
        var g = new UniformGrid { Columns = 4 };
        void T(string l, string v, string tip) { var c = Kit.Card(Kit.Kpi(l.ToUpperInvariant(), v, null, null, 22), 14, new Thickness(g.Children.Count == 0 ? 0 : 6, 0, g.Children.Count == 3 ? 0 : 6, 0)); c.ToolTip = tip; g.Children.Add(c); }
        string N(double? v) => v is { } x ? x.ToString(x >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture) : Fmt.Dash;
        var e1 = est ? "\nIncludes estimated market days of older sessions." : "";
        T("Per market day", N(f.PerMarketDay), $"Trades / market days the replay went through ({days.Count})." + e1);
        T("Per week", N(f.PerWeek), "Trades per 5 market days." + e1);
        T("Per hour of backtest", N(f.PerBacktestHour), hours is null ? "No backtest time recorded yet." : $"Trades / hours in backtest ({hours:0.0} h).");
        T("Days without trade", Fmt.Pct(f.DaysWithoutTrade), "Market days the replay went through without any trade entry." + e1);
        return new Grid { Children = { g } };
    }

    private Grid SideRow()
    {
        var st = _st;
        var g = Kit.Cols(1, 1);
        var a = Kit.Cols(0, 1);
        var share = st.Count > 0 ? (double)st.Longs / st.Count : 0;
        a.Children.Add(Kit.At(new RingChart { Width = 130, Height = 130, Value = share, Track = st.Count > 0 ? Ink.Loss : Ink.B("ControlBrush"), Center = Fmt.Pct(st.Count > 0 ? share : null), Sub = "BUY", Thickness = 13, Margin = new Thickness(0, 0, 26, 0) }, 0));
        var at = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var l = st.BySide[0]; var s = st.BySide[1];
        at.Children.Add(new TextBlock { Text = $"Buy {l.Trades} · {M(V(l))}", Foreground = Ink.Profit, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        at.Children.Add(new TextBlock { Text = $"Sell {s.Trades} · {M(V(s))}", Foreground = Ink.Loss, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, 6, 0, 0) });
        a.Children.Add(Kit.At(at, 1));
        var ca = new StackPanel(); ca.Children.Add(Kit.Label("Total trades")); a.Margin = new Thickness(0, 12, 0, 0); ca.Children.Add(a);
        g.Children.Add(Kit.At(Kit.Card(ca, 14, new Thickness(0, 0, 6, 0)), 0));

        var b = Kit.Cols(0, 1);
        b.Children.Add(Kit.At(new RingChart
        {
            Width = 130, Height = 130, Value = l.WinRate, Inner = s.WinRate, Track = Ink.Alpha("LineStrongColor", 0.9), Thickness = 10, Margin = new Thickness(0, 0, 26, 0),
            ToolTip = "Outer ring: buy win rate; inner ring: sell win rate.",
        }, 0));
        var bt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bt.Children.Add(new TextBlock { Text = "Buy WR " + Fmt.Pct(l.Trades > 0 ? l.WinRate : null), Foreground = Ink.Profit, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
        bt.Children.Add(new TextBlock { Text = "Sell WR " + Fmt.Pct(s.Trades > 0 ? s.WinRate : null), Foreground = Ink.Loss, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, 6, 0, 0) });
        b.Children.Add(Kit.At(bt, 1));
        var cb = new StackPanel(); cb.Children.Add(Kit.Label("Win rate")); b.Margin = new Thickness(0, 12, 0, 0); cb.Children.Add(b);
        g.Children.Add(Kit.At(Kit.Card(cb, 14, new Thickness(6, 0, 0, 0)), 1));
        return g;
    }

    private UniformGrid SessionRow()
    {
        // kolejność osi jak w makiecie: Asia (góra), London (prawo), New York (dół), Off-session (lewo)
        var order = new[] { "Asia", "London", "New York", "Off-session" };
        var b = order.Select(n => _st.BySession.First(x => x.Name == n)).ToList();
        var g = new UniformGrid { Columns = 4 };
        void R(string title, Func<Bucket, double> raw, Func<double, string> fmt, bool share)
        {
            var vals = b.Select(raw).ToList();
            var max = vals.Count > 0 ? vals.Max(v => Math.Max(0, v)) : 0;
            var norm = vals.Select(v => share ? Math.Clamp(v, 0, 1) : max > 0 ? Math.Max(0, v) / max : 0).ToList();
            var sp = new StackPanel();
            sp.Children.Add(Kit.Label(title));
            sp.Children.Add(new RadarChart { Height = 260, Axes = order, Values = norm, Caption = i => fmt(vals[i]), Margin = new Thickness(0, 8, 0, 0) });
            var i0 = g.Children.Count;
            g.Children.Add(Kit.Card(sp, 14, new Thickness(i0 == 0 ? 0 : 6, 0, i0 == 3 ? 0 : 6, 0)));
        }
        R("Win rate", x => x.WinRate, v => Fmt.Pct(v), true);
        R("Total trades", x => x.Trades, v => v.ToString("0", CultureInfo.InvariantCulture), false);
        R("Avg RR", x => x.AvgR ?? 0, v => Fmt.R(v), false);
        R(_usd ? "Profit ($)" : "Profit (R)", V, M, false);
        return g;
    }

    // ───────────────────────── rama okna ─────────────────────────
    /// <summary>Pasek tytułu (logo, tytuł, podtytuł, Metric R / $, zamknij) + treść — też do zrzutów bez okna.</summary>
    internal static Grid Frame(DeepAnalysisView view, Action? close = null, Action? drag = null)
    {
        var root = new Grid { Background = Ink.B("BackBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = Kit.Cols(0, 0, 0, 1, 0, 0);
        bar.Background = Ink.B("BackBrush");
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo-vd-jasne-320.png")), Width = 28, Height = 20, Margin = new Thickness(12, 0, 12, 0) };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        bar.Children.Add(Kit.At(logo, 0));
        bar.Children.Add(Kit.At(new TextBlock { Text = view.TitleText, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink.Text }, 1));
        bar.Children.Add(Kit.At(new TextBlock { Text = view.SubText, Foreground = Ink.Muted, FontSize = 12, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, 2));
        var metric = new Button { Style = Kit.Res<Style>("GhostButton"), Width = double.NaN, Padding = new Thickness(8, 0, 8, 0), ToolTip = "Show results in R or in dollars" };
        void Label()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 0) };
            sp.Children.Add(new TextBlock { Text = "Metric: " + (view.Usd ? "$" : "R"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(Kit.Icon("IconChevronDown", 13));
            metric.Content = sp;
        }
        Label();
        view.MetricChanged += Label;
        metric.Click += (_, _) =>
        {
            var m = new ContextMenu { PlacementTarget = metric, Placement = PlacementMode.Bottom };
            foreach (var (txt, usd) in new[] { ("R (risk multiples)", false), ("$ (dollars)", true) })
            {
                var mi = new MenuItem { Header = txt, IsChecked = view.Usd == usd };
                mi.Click += (_, _) => view.SetMetric(usd);
                m.Items.Add(mi);
            }
            m.IsOpen = true;
        };
        bar.Children.Add(Kit.At(metric, 4));
        var x = new Button { Style = Kit.Res<Style>("CaptionCloseButton"), Content = Kit.Icon("IconClose", 14), ToolTip = "Close (Esc)", Width = 40, Height = 34 };
        x.Click += (_, _) => close?.Invoke();
        bar.Children.Add(Kit.At(x, 5));
        if (drag is not null) bar.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1 && !(e.OriginalSource is DependencyObject o && (o is Button || DashboardView.FindParent<Button>(o) is not null))) drag(); };
        root.Children.Add(bar);
        root.Children.Add(Kit.At(new Border { BorderBrush = Ink.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = view }, 0, 1));
        return root;
    }
}
