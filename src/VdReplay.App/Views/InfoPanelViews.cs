using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>Wspólne drobiazgi widoków paneli informacyjnych (kolory wyłącznie z Palette.xaml).</summary>
internal static class InfoUi
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public static TextBlock Text(string s, double size = 12, string brush = "TextBrush", bool bold = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, Foreground = Res<Brush>(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        return t;
    }

    /// <summary>Pędzel z koloru palety z przezroczystością (tło wyróżnień).</summary>
    public static Brush Tint(string colorKey, double opacity)
    {
        var b = new SolidColorBrush(Res<Color>(colorKey)) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    public static string Signed(double v) => (v > 0 ? "+" : "") + TradePanelView.Money(v);
    public static Brush PnlBrush(double v) => Res<Brush>(v < 0 ? "DangerBrush" : v > 0 ? "AccentBrush" : "TextBrush");

    /// <summary>Pole liczby całkowitej z podpisem; Enter albo utrata fokusu zatwierdza.</summary>
    public static StackPanel IntField(string caption, long value, string tip, Action<long> commit, double width = 46)
    {
        var box = new TextBox { Width = width, Height = 24, Text = value.ToString(Inv), VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center, ToolTip = tip };
        void Apply() { if (long.TryParse(box.Text.Trim(), NumberStyles.Integer, Inv, out var v)) commit(v); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        box.LostKeyboardFocus += (_, _) => Apply();
        var lbl = Text(caption, 11, "MutedBrush"); lbl.Margin = new Thickness(0, 0, 5, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), Children = { lbl, box } };
    }

    public static Button Chip(string text, bool on, string tip, Action click)
    {
        var item = new ChipItem(text, text) { IsSelected = on };
        var b = new Button { Style = Res<Style>("ChipButton"), Content = text, DataContext = item, ToolTip = tip, Focusable = false };
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>
/// Widok Time &amp; Sales: pasek (symbol, Min size, Big size, Aggregate), kolumny Time (PL, ms) / Price / Size / Side, najnowsze na górze.
/// Kolor wiersza wg strony (kupno po ask zielone, sprzedaż po bid ciepła), duże wielkości pogrubione na tle koloru strony.
/// </summary>
internal sealed class TimeSalesView : Grid
{
    private sealed record Item(string T, string Price, string Size, string Side, Brush Fg, Brush Bg, FontWeight W);

    private readonly TimeSalesViewModel _vm;
    private readonly ListBox _list = new();
    private readonly TextBlock _msg = InfoUi.Text("", 12.5, "MutedBrush"), _sym = InfoUi.Text("", 12.5, "TextBrush", true), _footer = InfoUi.Text("", 11, "TextSoftBrush");
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal };
    private readonly Brush _buy, _sell, _neutral, _muted, _bigBuy, _bigSell;

    public TimeSalesView(TimeSalesViewModel vm)
    {
        _vm = vm;
        _buy = InfoUi.Res<Brush>("AccentBrush"); _sell = InfoUi.Res<Brush>("DangerBrush"); _neutral = InfoUi.Res<Brush>("TextSoftBrush"); _muted = InfoUi.Res<Brush>("MutedBrush");
        _bigBuy = InfoUi.Tint("AccentColor", 0.22); _bigSell = InfoUi.Tint("DangerColor", 0.22);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(10, 7, 8, 7), LastChildFill = false };
        _sym.Margin = new Thickness(0, 0, 12, 0);
        head.Children.Add(_sym); head.Children.Add(_bar);
        Children.Add(head);
        BuildBar();

        var cols = Columns(header: true);
        cols.Margin = new Thickness(10, 0, 14, 4);
        var colsBox = new Border { BorderBrush = InfoUi.Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = cols };
        SetRow(colsBox, 1); Children.Add(colsBox);

        _list.BorderThickness = new Thickness(0); _list.Background = null; _list.Padding = new Thickness(10, 0, 6, 0); _list.Focusable = false;
        _list.ItemContainerStyle = ItemStyle();
        _list.ItemTemplate = (DataTemplate)XamlReader.Parse(
            """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border Height="20" Background="{Binding Bg}" BorderBrush="{DynamicResource LineBrush}" BorderThickness="0,0,0,1">
                <Grid Typography.NumeralAlignment="Tabular" TextElement.FontWeight="{Binding W}">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="92"/><ColumnDefinition Width="*"/><ColumnDefinition Width="56"/><ColumnDefinition Width="52"/></Grid.ColumnDefinitions>
                  <TextBlock Text="{Binding T}" Foreground="{DynamicResource MutedBrush}" VerticalAlignment="Center" Margin="2,0,0,0"/>
                  <TextBlock Grid.Column="1" Text="{Binding Price}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="2" Text="{Binding Size}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right"/>
                  <TextBlock Grid.Column="3" Text="{Binding Side}" Foreground="{Binding Fg}" VerticalAlignment="Center" HorizontalAlignment="Right" Margin="0,0,4,0"/>
                </Grid>
              </Border>
            </DataTemplate>
            """);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        var body = new Grid();
        body.Children.Add(_list);
        _msg.HorizontalAlignment = HorizontalAlignment.Center; _msg.IsHitTestVisible = false;
        body.Children.Add(_msg);
        SetRow(body, 2); Children.Add(body);

        _footer.Margin = new Thickness(10, 5, 10, 6);
        var foot = new Border { BorderBrush = InfoUi.Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = _footer };
        SetRow(foot, 3); Children.Add(foot);

        // widok żyje tyle co panel (przenoszony między oknami)
        vm.RowsChanged += Render;
        ZoneWatch.On(this, Render);
        Render();
    }

    private (long, long, bool) _barKey;

    private void BuildBar()
    {
        _bar.Children.Clear();
        var o = _vm.Options;
        _barKey = (o.MinSize, o.BigSize, o.Aggregate);
        _bar.Children.Add(InfoUi.IntField("Min", o.MinSize, "Hide rows smaller than this (after aggregation)", v => _vm.SetOptions(_vm.Options with { MinSize = v })));
        _bar.Children.Add(InfoUi.IntField("Big", o.BigSize, "Highlight rows of at least this size", v => _vm.SetOptions(_vm.Options with { BigSize = v })));
        _bar.Children.Add(InfoUi.Chip("Aggregate", o.Aggregate, $"Join trades with the same price and aggressor within {o.DelayMs} ms of the first one",
            () => _vm.SetOptions(_vm.Options with { Aggregate = !_vm.Options.Aggregate })));
    }

    private static Grid Columns(bool header)
    {
        var g = new Grid();
        foreach (var w in new[] { 92.0, -1, 56, 52 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        string[] names = ["Time", "Price", "Size", "Side"];
        for (var i = 0; i < 4; i++)
        {
            var t = InfoUi.Text(names[i], 10.5, "MutedBrush");
            t.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            t.Margin = i == 0 ? new Thickness(2, 0, 0, 0) : i == 3 ? new Thickness(0, 0, 4, 0) : new Thickness(0);
            SetColumn(t, i); g.Children.Add(t);
        }
        return g;
    }

    private static Style ItemStyle()
    {
        var st = new Style(typeof(ListBoxItem));
        st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        st.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        st.Setters.Add(new Setter(FocusableProperty, false));
        st.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
        return st;
    }

    private void Render()
    {
        _sym.Text = _vm.Symbol;
        if (_barKey != (_vm.Options.MinSize, _vm.Options.BigSize, _vm.Options.Aggregate)) BuildBar();   // ustawienia zmienione z kodu / wczytane
        var rows = _vm.Rows;
        _msg.Text = _vm.Message; _msg.Visibility = _vm.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var fmt = _vm.TickSize < 0.5 ? "0.00" : "0.0";
        var big = _vm.Options.BigSize;
        var items = new List<Item>(rows.Count);
        long vol = 0;
        foreach (var r in rows)
        {
            vol += r.Size;
            var buy = r.Aggressor == TickDay.AggrBuy; var sell = r.Aggressor == TickDay.AggrSell;
            var isBig = r.Size >= big;
            var wa = MarketTime.ToDisplay(Math.DivRem(r.TimeUs, 1_000_000L, out var rem)).AddTicks(rem * 10);
            items.Add(new Item(wa.ToString("HH:mm:ss.fff", InfoUi.Inv), r.Price.ToString(fmt, InfoUi.Inv), r.Size.ToString(InfoUi.Inv), buy ? "Buy" : sell ? "Sell" : "—",
                buy ? _buy : sell ? _sell : _neutral, isBig ? (buy ? _bigBuy : sell ? _bigSell : Brushes.Transparent) : Brushes.Transparent, isBig ? FontWeights.Bold : FontWeights.Normal));
        }
        _list.ItemsSource = items;
        _footer.Text = rows.Count == 0 ? "Rows: 0" : $"Rows: {rows.Count}   Volume: {vol.ToString("#,0", InfoUi.Inv).Replace(',', ' ')}" + (_vm.Options.Aggregate ? "   aggregated" : "");
        _footer.Foreground = _muted;
    }

    // ───────────────────────── zrzuty i kontrola z kodu ─────────────────────────
    internal int ShownRows => (_list.ItemsSource as List<Item>)?.Count ?? 0;
    internal string FirstTime => (_list.ItemsSource as List<Item>) is { Count: > 0 } l ? l[0].T : "";
}

/// <summary>
/// Widok Account overview: konto SIM w czasie replaya — saldo startowe, saldo, equity, otwarty / zrealizowany / dzienny P/L, pozycje, zlecenia,
/// ryzyko przy SL i prowizje. Pól, których SIM nie ma (marża, kredyt, swapy), nie pokazuje.
/// </summary>
internal sealed class AccountOverviewView : ScrollViewer
{
    private readonly AccountOverviewViewModel _vm;
    private readonly TextBlock _head = InfoUi.Text("", 12.5, "TextBrush", true);
    private readonly TextBlock _equity = InfoUi.Text("", 20, "TextBrush", true), _open = InfoUi.Text("", 13, "TextBrush", true), _day = InfoUi.Text("", 13, "TextBrush", true);
    private readonly Dictionary<string, TextBlock> _vals = [];
    private static readonly string[] Lines = ["Start balance", "Balance", "Realized P/L", "Open positions", "Open trades", "Working orders", "Risk at stop", "Commissions", "Closed trades"];

    public AccountOverviewView(AccountOverviewViewModel vm)
    {
        _vm = vm;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto; HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var root = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        var sim = new Border { Background = InfoUi.Res<Brush>("PocBrush"), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "SIM", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = InfoUi.Res<Brush>("OnAccentBrush") }, ToolTip = "Simulated account - no broker, no margin" };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { sim, _head } });

        var top = new Grid { Margin = new Thickness(0, 12, 0, 6) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FrameworkElement Cap(string c, TextBlock v, int col) { var sp = new StackPanel { Children = { InfoUi.Text(c, 10.5, "MutedBrush"), v } }; Grid.SetColumn(sp, col); top.Children.Add(sp); return sp; }
        Cap("EQUITY", _equity, 0); Cap("OPEN P/L", _open, 1); Cap("DAY P/L", _day, 2);
        _open.VerticalAlignment = _day.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(top);

        foreach (var name in Lines)
        {
            var g = new Grid { Height = 26 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(InfoUi.Text(name, 12, "TextSoftBrush"));
            var v = InfoUi.Text("", 12.5, "TextBrush", true); Grid.SetColumn(v, 1); g.Children.Add(v);
            _vals[name] = v;
            root.Children.Add(new Border { BorderBrush = InfoUi.Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
        }
        Content = root;
        void Refresh() => Render();
        vm.Changed += Refresh; vm.Hub.Updated += Refresh;
        vm.Closed += () => { vm.Changed -= Refresh; vm.Hub.Updated -= Refresh; };
        Render();
    }

    internal void Render()
    {
        var s = _vm.Summary;
        _head.Text = s is null ? "No session - open one to trade" : "Replay account";
        if (s is null)
        {
            _equity.Text = _open.Text = _day.Text = "—";
            foreach (var v in _vals.Values) v.Text = "—";
            return;
        }
        _equity.Text = TradePanelView.Money(s.Equity);
        _open.Text = InfoUi.Signed(s.OpenPnl); _open.Foreground = InfoUi.PnlBrush(s.OpenPnl);
        _day.Text = InfoUi.Signed(s.DayPnl); _day.Foreground = InfoUi.PnlBrush(s.DayPnl);
        _vals["Start balance"].Text = TradePanelView.Money(s.StartBalance);
        _vals["Balance"].Text = TradePanelView.Money(s.Balance);
        _vals["Realized P/L"].Text = InfoUi.Signed(s.RealizedPnl); _vals["Realized P/L"].Foreground = InfoUi.PnlBrush(s.RealizedPnl);
        _vals["Open positions"].Text = s.Positions.ToString(InfoUi.Inv);
        _vals["Open trades"].Text = s.OpenTrades.ToString(InfoUi.Inv);
        _vals["Working orders"].Text = s.Orders.ToString(InfoUi.Inv);
        var pct = s.Balance > 0 ? s.RiskUsd / s.Balance * 100 : 0;
        _vals["Risk at stop"].Text = TradePanelView.Money(s.RiskUsd) + $"  ({pct.ToString("0.00", InfoUi.Inv)}%)" + (s.UnprotectedTrades > 0 ? $"  · {s.UnprotectedTrades} without SL" : "");
        _vals["Risk at stop"].Foreground = InfoUi.Res<Brush>(s.UnprotectedTrades > 0 ? "DangerBrush" : "TextBrush");
        _vals["Commissions"].Text = TradePanelView.Money(s.Commissions);
        _vals["Closed trades"].Text = s.ClosedTrades.ToString(InfoUi.Inv);
    }

    internal string EquityText => _equity.Text;
    internal string Value(string line) => _vals[line].Text;
}

/// <summary>Krzywa equity: linia salda po każdym zamknięciu w czasie replaya, przerywana linia salda startowego, kropki wyników (zielone / ciepłe).</summary>
internal sealed class EquityCurve : FrameworkElement
{
    public IReadOnlyList<(long Us, double Balance)> Points { get; set; } = [];
    public double StartBalance { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var pts = Points;
        var muted = InfoUi.Res<Brush>("MutedBrush");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pts.Count < 2)
        {
            var ft = new FormattedText("No closed trades yet", InfoUi.Inv, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, muted, dpi);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }
        const double padL = 6, padR = 70, padT = 10, padB = 10;
        double lo = Math.Min(StartBalance, pts.Min(p => p.Balance)), hi = Math.Max(StartBalance, pts.Max(p => p.Balance));
        if (hi - lo < 1) { hi += 1; lo -= 1; }
        long t0 = pts[0].Us, t1 = Math.Max(pts[^1].Us, t0 + 1);
        double X(long us) => padL + (us - t0) / (double)(t1 - t0) * (w - padL - padR);
        double Y(double v) => padT + (hi - v) / (hi - lo) * (h - padT - padB);
        var line = new Pen(InfoUi.Res<Brush>("LineStrongBrush"), 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(line, new Point(padL, Y(StartBalance)), new Point(w - padR, Y(StartBalance)));
        var up = InfoUi.Res<Brush>("AccentBrush"); var dn = InfoUi.Res<Brush>("DangerBrush");
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(X(pts[0].Us), Y(pts[0].Balance)), false, false);
            for (var i = 1; i < pts.Count; i++)
            {
                g.LineTo(new Point(X(pts[i].Us), Y(pts[i - 1].Balance)), true, true);   // schodek: saldo zmienia się w chwili zamknięcia
                g.LineTo(new Point(X(pts[i].Us), Y(pts[i].Balance)), true, true);
            }
        }
        geo.Freeze();
        var last = pts[^1].Balance;
        dc.DrawGeometry(null, new Pen(last >= StartBalance ? up : dn, 2) { LineJoin = PenLineJoin.Round }, geo);
        for (var i = 1; i < pts.Count; i++)
            dc.DrawEllipse(pts[i].Balance >= pts[i - 1].Balance ? up : dn, null, new Point(X(pts[i].Us), Y(pts[i].Balance)), 3, 3);
        void Label(double v, Brush b)
        {
            var ft = new FormattedText(TradePanelView.Money(v), InfoUi.Inv, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5, b, dpi);
            dc.DrawText(ft, new Point(w - padR + 6, Math.Clamp(Y(v) - ft.Height / 2, 0, h - ft.Height)));
        }
        Label(StartBalance, muted);
        if (Math.Abs(Y(last) - Y(StartBalance)) > 12) Label(last, last >= StartBalance ? up : dn);
    }
}

/// <summary>
/// Widok Account performance: krzywa equity, pas liczb (trade'y, WR, suma $, suma R, średnie R, PF, max DD, najlepszy / najgorszy)
/// i trzy rozkłady paskami (strona, sesja, godzina wejścia PL) — wynik $ jako pasek, liczba i WR obok. Bez tabel.
/// </summary>
internal sealed class PerformanceView : ScrollViewer
{
    private readonly PerformanceViewModel _vm;
    private readonly EquityCurve _curve = new() { Height = 170, Margin = new Thickness(0, 6, 0, 4) };
    private readonly WrapPanel _numbers = new();
    private readonly StackPanel _groups = new();
    private readonly TextBlock _head = InfoUi.Text("", 12.5, "TextBrush", true);

    public PerformanceView(PerformanceViewModel vm)
    {
        _vm = vm;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto; HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var root = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        root.Children.Add(_head);
        root.Children.Add(_curve);
        root.Children.Add(_numbers);
        root.Children.Add(_groups);
        Content = root;
        void Refresh() => Render();
        vm.Changed += Refresh;
        vm.Closed += () => vm.Changed -= Refresh;
        ZoneWatch.On(this, () => { vm.Refresh(force: true); Render(); });
        vm.Refresh(force: true);
        Render();
    }

    private static string R(double v) => (v > 0 ? "+" : "") + v.ToString("0.00", InfoUi.Inv) + "R";

    internal void Render()
    {
        var rep = _vm.Report;
        _numbers.Children.Clear(); _groups.Children.Clear();
        if (rep is null)
        {
            _head.Text = "No session - open one to trade";
            _curve.Points = []; _curve.InvalidateVisual();
            return;
        }
        var s = rep.Stats;
        _head.Text = s.Trades == 0 ? "Session trades: none yet" : $"Session trades: {s.Trades}";
        _curve.Points = s.Equity; _curve.StartBalance = _vm.StartBalance; _curve.InvalidateVisual();
        if (s.Trades == 0) return;
        void Num(string cap, string val, Brush? fg = null)
        {
            var v = InfoUi.Text(val, 14, "TextBrush", true); if (fg is not null) v.Foreground = fg;
            _numbers.Children.Add(new StackPanel { Width = 92, Margin = new Thickness(0, 6, 4, 4), Children = { InfoUi.Text(cap, 10.5, "MutedBrush"), v } });
        }
        Num("TRADES", s.Trades.ToString(InfoUi.Inv));
        Num("WIN RATE", (s.WinRate * 100).ToString("0", InfoUi.Inv) + "%");
        Num("NET", InfoUi.Signed(s.NetPnl), InfoUi.PnlBrush(s.NetPnl));
        Num("TOTAL R", s.RTrades > 0 ? R(s.TotalR) : "—", InfoUi.PnlBrush(s.TotalR));
        Num("AVG R", s.AvgR is { } ar ? R(ar) : "—", InfoUi.PnlBrush(s.AvgR ?? 0));
        Num("PROFIT FACTOR", s.ProfitFactor is { } pf ? (double.IsPositiveInfinity(pf) ? "∞" : pf.ToString("0.00", InfoUi.Inv)) : "—");
        Num("MAX DD", s.MaxDrawdown > 0 ? "-" + TradePanelView.Money(s.MaxDrawdown) : "0.00 $", s.MaxDrawdown > 0 ? InfoUi.Res<Brush>("DangerBrush") : null);
        Num("BEST", InfoUi.Signed(rep.Best ?? 0), InfoUi.PnlBrush(rep.Best ?? 0));
        Num("WORST", InfoUi.Signed(rep.Worst ?? 0), InfoUi.PnlBrush(rep.Worst ?? 0));
        Groups("BY SIDE", rep.BySide);
        Groups("BY SESSION", rep.BySession);
        Groups($"BY ENTRY HOUR ({MarketTime.DisplayLabel.ToUpperInvariant()})", rep.ByHour, hour: true);
    }

    private void Groups(string title, IReadOnlyList<PerfGroup> groups, bool hour = false)
    {
        var cap = InfoUi.Text(title, 10.5, "MutedBrush", true); cap.Margin = new Thickness(0, 12, 0, 4);
        _groups.Children.Add(cap);
        var max = Math.Max(1, groups.Count == 0 ? 1 : groups.Max(g => Math.Abs(g.Pnl)));
        foreach (var g in groups)
        {
            var row = new Grid { Height = 22 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(hour ? 46 : 74) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.Children.Add(InfoUi.Text(hour ? g.Name + ":00" : g.Name, 12, "TextSoftBrush"));
            // pasek wyniku $ od osi środkowej: zysk w prawo, strata w lewo
            var track = new Grid { Margin = new Thickness(4, 5, 8, 5) };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var frac = Math.Abs(g.Pnl) / max;
            var bar = new Border
            {
                Background = g.Pnl >= 0 ? InfoUi.Res<Brush>("AccentBrush") : InfoUi.Res<Brush>("DangerBrush"), CornerRadius = new CornerRadius(2),
            };
            var holder = new Grid();
            holder.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(g.Pnl >= 0 ? frac : 1 - frac, GridUnitType.Star) });
            holder.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(g.Pnl >= 0 ? 1 - frac : frac, GridUnitType.Star) });
            Grid.SetColumn(bar, g.Pnl >= 0 ? 0 : 1); holder.Children.Add(bar);
            Grid.SetColumn(holder, g.Pnl >= 0 ? 1 : 0); track.Children.Add(holder);
            var axis = new Border { Width = 1, Background = InfoUi.Res<Brush>("LineStrongBrush"), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumn(axis, 1); track.Children.Add(axis);
            Grid.SetColumn(track, 1); row.Children.Add(track);
            var txt = InfoUi.Text($"{g.Trades} · {(g.WinRate * 100).ToString("0", InfoUi.Inv)}% · {InfoUi.Signed(g.Pnl)}", 11.5, "TextBrush");
            txt.HorizontalAlignment = HorizontalAlignment.Right; txt.Foreground = g.Trades == 0 ? InfoUi.Res<Brush>("MutedBrush") : InfoUi.PnlBrush(g.Pnl);
            Grid.SetColumn(txt, 2); row.Children.Add(txt);
            _groups.Children.Add(row);
        }
    }

    internal int NumberTiles => _numbers.Children.Count;
    internal int GroupRows => _groups.Children.OfType<Grid>().Count();
}

/// <summary>
/// Widok News: pasek (strzałka w lewo dzień strzałka w prawo, Today, ważność Low / Medium / High = próg, Chart markers), odliczanie do najbliższego zdarzenia, lista dnia:
/// czas PL, ważność kropkami, nazwa + okres, Actual / Forecast / Previous. Actual = „—” do chwili publikacji (czas replaya).
/// </summary>
internal sealed class NewsView : Grid
{
    private readonly NewsViewModel _vm;
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _next = InfoUi.Text("", 12, "PocBrush", true), _msg = InfoUi.Text("", 12.5, "MutedBrush");
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Brush _nextBg = InfoUi.Tint("PocColor", 0.14);
    private string _rowsKey = "", _barKey = "";
    private static readonly double[] Cols = [52, 34, -1, 70, 70, 70];

    public NewsView(NewsViewModel vm)
    {
        _vm = vm;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _bar.Margin = new Thickness(8, 6, 8, 4);
        Children.Add(_bar);
        _next.Margin = new Thickness(12, 2, 12, 6);
        SetRow(_next, 1); Children.Add(_next);
        var head = Row(["Time", "", "Event", "Actual", "Forecast", "Previous"], header: true);
        var headBox = new Border { BorderBrush = InfoUi.Res<Brush>("LineStrongBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = head, Padding = new Thickness(10, 0, 14, 3) };
        SetRow(headBox, 2); Children.Add(headBox);
        _rows.Margin = new Thickness(10, 0, 6, 6);
        _scroll.Content = _rows;
        var body = new Grid(); body.Children.Add(_scroll);
        _msg.HorizontalAlignment = HorizontalAlignment.Center; _msg.TextWrapping = TextWrapping.Wrap; _msg.TextAlignment = TextAlignment.Center; _msg.Margin = new Thickness(16, 0, 16, 0);
        body.Children.Add(_msg);
        SetRow(body, 3); Children.Add(body);
        void Refresh() => Render();
        vm.Changed += Refresh;
        vm.Closed += () => vm.Changed -= Refresh;
        ZoneWatch.On(this, () => { _rowsKey = ""; _barKey = ""; Render(); });
        Render();
    }

    private static Grid Row(string[] cells, bool header)
    {
        var g = new Grid { MinHeight = header ? 20 : 34 };
        foreach (var w in Cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        for (var i = 0; i < cells.Length; i++)
        {
            if ((header || i is 1 or 2) && cells[i].Length == 0) continue;
            var t = InfoUi.Text(cells[i], header ? 10.5 : 12, header ? "MutedBrush" : "TextBrush");
            if (i >= 3) t.HorizontalAlignment = HorizontalAlignment.Right;
            SetColumn(t, i); g.Children.Add(t);
        }
        return g;
    }

    private void BuildBar()
    {
        _bar.Children.Clear();
        Button Nav(string icon, string tip, Action a)
        {
            var b = new Button { Style = InfoUi.Res<Style>("GhostButton"), Width = 26, Height = 24, Focusable = false, ToolTip = tip, Content = VdReplay.App.Theme.Icon.Of(icon, 15) };
            b.Click += (_, _) => a();
            return b;
        }
        _bar.Children.Add(Nav("IconChevronLeft", "Previous day with events", () => _vm.Step(-1)));
        var day = InfoUi.Text(VdReplay.Core.Replay.BlindDates.Format(_vm.Day.ToDateTime(TimeOnly.MinValue), "ddd dd.MM.yyyy"), 12.5, "TextBrush", true);
        day.Margin = new Thickness(6, 0, 6, 0); day.MinWidth = 104; day.TextAlignment = TextAlignment.Center;
        _bar.Children.Add(day);
        _bar.Children.Add(Nav("IconChevronRight", "Next day with events", () => _vm.Step(1)));
        var today = InfoUi.Chip("Today", _vm.PinnedDay is null, "Follow the replay day", _vm.Follow);
        today.Margin = new Thickness(6, 0, 12, 0);
        _bar.Children.Add(today);
        foreach (var (name, lvl) in new[] { ("Low", -1), ("Medium", 0), ("High", 1) })
        {
            var c = InfoUi.Chip(name, _vm.MinImportance <= lvl, lvl == -1 ? "Show all importance levels" : $"Show {name.ToLowerInvariant()} importance and above", () => _vm.SetMinImportance(lvl));
            c.Margin = new Thickness(0, 0, 4, 0);
            _bar.Children.Add(c);
        }
        var m = InfoUi.Chip("Chart markers", _vm.Markers, "Vertical lines of high-importance events on charts (upcoming dashed)", () => _vm.SetMarkers(!_vm.Markers));
        m.Margin = new Thickness(8, 0, 0, 0);
        _bar.Children.Add(m);
    }

    private static FrameworkElement Dots(int importance)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, ToolTip = importance switch { 1 => "High", 0 => "Medium", _ => "Low" } };
        var on = InfoUi.Res<Brush>(importance == 1 ? "DangerBrush" : importance == 0 ? "PocBrush" : "TextSoftBrush");
        var off = InfoUi.Res<Brush>("LineStrongBrush");
        for (var i = 0; i < 3; i++) sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 3, 0), Fill = i <= importance + 1 ? on : off });
        return sp;
    }

    private static string Countdown(long s)
    {
        var d = s / 86400; var h = s % 86400 / 3600; var m = s % 3600 / 60; var sec = s % 60;
        return (d > 0 ? $"{d}d " : "") + $"{h:00}:{m:00}:{sec:00}";
    }

    internal void Render()
    {
        var barKey = $"{_vm.Day}|{_vm.PinnedDay is null}|{_vm.MinImportance}|{_vm.Markers}";
        if (barKey != _barKey) { _barKey = barKey; BuildBar(); }
        var cal = _vm.Calendar;
        if (cal is null)
        {
            _msg.Text = "No calendar file\n" + NewsCalendar.FilePath + "\n(run tools/eksport_kalendarza.py)";
            _msg.Visibility = Visibility.Visible; _rows.Children.Clear(); _next.Text = ""; _rowsKey = "";
            return;
        }
        var now = _vm.NowSec;
        var next = _vm.Next;
        _next.Text = next is null ? "No upcoming events" : $"Next: {next.Title} in {Countdown(next.UtcSec - now)}  ·  {MarketTime.ToDisplay(next.UtcSec).ToString("ddd HH:mm", InfoUi.Inv)}";
        var events = _vm.Events;
        var released = events.Count(e => e.UtcSec <= now);
        var key = $"{_vm.Day}|{_vm.MinImportance}|{released}|{next?.Id}|{events.Count}";
        if (key == _rowsKey) return;
        _rowsKey = key;
        _rows.Children.Clear();
        _msg.Text = events.Count == 0 ? "No events on this day" : ""; _msg.Visibility = events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var e in events)
        {
            var actual = e.ActualAt(now);
            var g = Row([MarketTime.ToDisplay(e.UtcSec).ToString("HH:mm", InfoUi.Inv), "", "", e.Format(actual), e.Format(e.Forecast), e.Format(e.Previous)], header: false);
            var dots = Dots(e.Importance); SetColumn(dots, 1); g.Children.Add(dots);
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 6, 2) };
            name.Children.Add(InfoUi.Text(e.Title, 12, e.UtcSec <= now ? "TextBrush" : "TextSoftBrush", e.Importance == 1));
            if (e.Period.Length > 0) name.Children.Add(InfoUi.Text(e.Period, 10.5, "MutedBrush"));
            SetColumn(name, 2); g.Children.Add(name);
            var cells = g.Children.OfType<TextBlock>().ToList();
            if (actual is { } a && cells.Count >= 4)
            {
                // Actual wobec prognozy: lepszy / gorszy nie jest znany (zależy od wskaźnika) — tylko wyróżnienie, że już jest
                cells[1].FontWeight = FontWeights.SemiBold;
                cells[1].Foreground = InfoUi.Res<Brush>(e.Forecast is { } f && a != f ? "PocBrush" : "TextBrush");
            }
            if (e.UtcSec > now) foreach (var c in cells) c.Foreground = InfoUi.Res<Brush>(c == cells[1] ? "MutedBrush" : "TextSoftBrush");
            var box = new Border { Child = g, BorderBrush = InfoUi.Res<Brush>("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), Padding = new Thickness(0, 0, 8, 0) };
            if (next is not null && e.Id == next.Id) box.Background = _nextBg;
            _rows.Children.Add(box);
        }
    }

    internal string ActualOf(string id) => _vm.Events.FirstOrDefault(e => e.Id == id) is { } e ? e.Format(e.ActualAt(_vm.NowSec)) : "";
    internal string NextText => _next.Text;
    internal int RowCount => _rows.Children.Count;
}
