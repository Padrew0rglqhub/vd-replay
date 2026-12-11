using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Replay;
using VdReplay.Core.Trading;
using VdReplay.Core.Trading.Prop;

namespace VdReplay.App.Views;

/// <summary>
/// Treść dolnego paska: zakładka „Closed trades” (zamknięte trade'y sesji, czas PL, wiersz podsumowania: liczba, WR, suma $, suma R, max DD $;
/// klik w wiersz = aktywny wykres przewija się do trade'u, replay stoi, a z prawej otwierają się szczegóły TRADE: zrzuty i notatka;
/// ikonka notatki przy trade'ach, które ją mają; „Session note” = notatka i ręczne zrzuty sesji) i „Positions &amp; orders” (otwarte pozycje z P/L i zlecenia).
/// </summary>
internal sealed class TradeHistoryTable : DockPanel
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private static readonly (string Head, double W, bool Right)[] ClosedCols =
    [
        ("", 22, false), ("ENTRY TIME", 104, false), ("EXIT TIME", 104, false), ("SYMBOL", 58, false), ("SIDE", 50, false), ("QTY", 36, true), ("ENTRY", 76, true), ("EXIT", 76, true),
        ("SL", 76, true), ("TP", 76, true), ("REASON", 64, false), ("P/L $", 84, true), ("R", 54, true), ("COMM.", 56, true),
    ];
    private static readonly (string Head, double W, bool Right)[] OpenCols =
    [
        ("TIME", 104, false), ("SYMBOL", 58, false), ("TYPE", 70, false), ("SIDE", 50, false), ("QTY", 36, true), ("PRICE", 76, true), ("SL", 76, true), ("TP", 76, true), ("P/L $", 84, true),
    ];
    private readonly Button _tabClosed, _tabOpen;
    private readonly StackPanel _rows = new();
    private readonly Grid _head = new();
    private readonly TextBlock _summary = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private TradingHub? _hub;
    private bool _open;
    private int _ver = int.MinValue;
    private long _lastOpenRefresh;
    private int _bookVer = int.MinValue;
    private readonly TradeDetailsPane _details = new();
    private readonly Button _sessionNote;

    public TradeHistoryTable()
    {
        Margin = new Thickness(6, 4, 6, 4);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _tabClosed = Tab("Closed trades", false); _tabOpen = Tab("Positions & orders", true);
        _sessionNote = new Button { Style = Res<Style>("ChipButton"), Height = 24, Margin = new Thickness(12, 0, 0, 0), Focusable = false, ToolTip = "Session note and manual screenshots" };
        _sessionNote.Click += (_, _) => { if (_hub is { HasSession: true } h) { if (_details.ShowsSession) _details.Close(); else _details.ShowSession(h); Rebuild(true); } };
        top.Children.Add(_tabClosed); top.Children.Add(_tabOpen); top.Children.Add(_summary); top.Children.Add(_sessionNote);
        SetDock(top, Dock.Top); Children.Add(top);
        SetDock(_details, Dock.Right); Children.Add(_details);
        _details.ClosedByUser += () => Rebuild(true);
        SetDock(_head, Dock.Top); Children.Add(_head);
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows });
        Loaded += (_, _) => Rebuild(true);
        ZoneWatch.On(this, () => Rebuild(true));
    }

    public TradingHub? Hub
    {
        get => _hub;
        set
        {
            if (ReferenceEquals(_hub, value)) return;
            if (_hub is not null) { _hub.Updated -= OnUpdated; _hub.NotesChanged -= OnNotes; _hub.Closing -= _details.Flush; }
            if (_details.IsOpen) _details.Close();
            _hub = value;
            if (_hub is not null) { _hub.Updated += OnUpdated; _hub.NotesChanged += OnNotes; _hub.Closing += _details.Flush; }
            Rebuild(true);
        }
    }

    /// <summary>Zrzuty: wybór zakładki.</summary>
    internal void ShowOpen(bool open) { _open = open; Rebuild(true); }
    /// <summary>Zrzuty: szczegóły TRADE / sesji jak po kliknięciu.</summary>
    internal TradeDetailsPane Details => _details;
    internal void OpenDetails(string? tradeId) { if (_hub is null) return; if (tradeId is null) _details.ShowSession(_hub); else _details.ShowTrade(_hub, tradeId); Rebuild(true); }

    private void OnNotes() => Rebuild(true);

    private Button Tab(string text, bool open)
    {
        var b = new Button { Style = Res<Style>("ChipButton"), Height = 24, Margin = new Thickness(0, 0, 4, 0), Focusable = false, Content = text };
        b.Click += (_, _) => { _open = open; Rebuild(true); };
        return b;
    }

    private void OnUpdated()
    {
        if (!IsVisible) return;
        if (_details.IsOpen) _details.Refresh();
        if (_open)
        {
            var now = Environment.TickCount64;
            if (now - _lastOpenRefresh < 200 && _hub?.Broker?.Version == _ver) return;   // P/L pozycji odświeżany najwyżej 5×/s
            _lastOpenRefresh = now;
            Rebuild(true);
            return;
        }
        Rebuild(false);
    }

    private void Rebuild(bool force)
    {
        var b = _hub?.Broker;
        var ver = b?.Version ?? -1;
        var bookVer = _hub?.Notebook.Version ?? -1;
        if (!force && ver == _ver && bookVer == _bookVer) return;
        _ver = ver; _bookVer = bookVer;
        _sessionNote.Content = _hub is { } hb && !string.IsNullOrWhiteSpace(hb.Notebook.SessionNote) ? NoteWithPencil() : "Session note";
        _sessionNote.Style = Res<Style>(_details.ShowsSession ? "PrimaryButton" : "ChipButton");
        _sessionNote.Visibility = b is null ? Visibility.Collapsed : Visibility.Visible;
        _tabClosed.Style = Res<Style>(_open ? "ChipButton" : "PrimaryButton");
        _tabOpen.Style = Res<Style>(_open ? "PrimaryButton" : "ChipButton");
        _tabClosed.Content = $"Closed trades ({b?.History.Count ?? 0})";
        _tabOpen.Content = $"Positions & orders ({(b?.Trades.Count ?? 0) + (b?.Orders.Count ?? 0)})";
        var cols = _open ? OpenCols : ClosedCols;
        _head.Children.Clear(); _head.ColumnDefinitions.Clear();
        Fill(_head, cols, cols.Select(c => c.Head).ToArray(), null, header: true);
        _rows.Children.Clear();
        if (b is null) { _summary.Text = "No session"; _summary.Foreground = Res<Brush>("MutedBrush"); Empty("Open a replay session to trade on the SIM account"); return; }
        var st = SimStats.Of(b.History, b.StartBalance);
        _summary.Text = $"{st.Trades} trades · WR {(st.Trades > 0 ? (st.WinRate * 100).ToString("0", Inv) + "%" : "—")} · {Signed(st.NetPnl)} · {st.TotalR.ToString("+0.00;-0.00;0.00", Inv)} R · max DD {Money(st.MaxDrawdown)}";
        _summary.Foreground = Res<Brush>(st.NetPnl < 0 ? "DangerBrush" : st.NetPnl > 0 ? "AccentBrush" : "TextSoftBrush");
        if (_open) { BuildOpen(b); return; }
        var events = b.Prop?.Events ?? [];
        if (b.History.Count == 0 && events.Count == 0) { Empty("No closed trades yet"); return; }
        var ej = events.Count - 1;
        for (var i = b.History.Count - 1; i >= 0; i--)
        {
            var h = b.History[i];
            // zdarzenia propa wplecione w czasie (najnowsze na górze; zdarzenie nad trade'em, który zamknęło)
            for (; ej >= 0 && events[ej].Us >= h.ExitUs; ej--) _rows.Children.Add(EventRow(events[ej]));
            var s = b.Spec(h.Symbol);
            var row = Row(ClosedCols,
            [
                "", Time(h.EntryUs), Time(h.ExitUs), h.Symbol, h.Side == 1 ? "Long" : "Short", h.Qty.ToString(Inv), Sizing.FormatPrice(s, h.Entry), Sizing.FormatPrice(s, h.Exit),
                h.Sl is { } sl ? Sizing.FormatPrice(s, sl) : "—", h.Tp is { } tp ? Sizing.FormatPrice(s, tp) : "—", h.Reason.ToString().ToUpperInvariant(),
                Signed(h.Pnl), h.R is { } r ? r.ToString("+0.00;-0.00;0.00", Inv) : "—", h.Commission.ToString("0.00", Inv),
            ], h.Pnl);
            row.Cursor = Cursors.Hand;
            row.ToolTip = "Show this trade on the active chart, its screenshots and note";
            var hh = h;
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (_hub is not { } hub) return;
                hub.ShowTrade(hh);
                _details.ShowTrade(hub, hh.TradeId);
                Rebuild(true);
            };
            if (_hub!.Notebook.HasNote(h.TradeId) && row.Child is Grid rg)
            {
                var ic = new Theme.Icon { Data = Res<Geometry>("IconNote"), Width = 14, Height = 14, Foreground = Res<Brush>("AccentBrush"), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Has a note" };
                rg.Children.Add(ic);
            }
            if (_details.IsOpen && _details.TradeId == h.TradeId) Select(row);
            _rows.Children.Add(row);
        }
        for (; ej >= 0; ej--) _rows.Children.Add(EventRow(events[ej]));
    }

    /// <summary>Wiersz-zdarzenie propa: czas replaya, plakietka rodzaju (kolor z palety) i opis przez resztę kolumn.</summary>
    private static Border EventRow(PropEvent e)
    {
        var (label, brush) = e.Kind switch
        {
            PropEventKind.Failed => ("FAILED", "DangerBrush"),
            PropEventKind.Passed => ("PASSED", "AccentBrush"),
            PropEventKind.DailyLimit => ("DAILY LIMIT", "WarnBrush"),
            PropEventKind.HoursClose => ("HOURS", "WarnBrush"),
            PropEventKind.OvernightClose => ("END OF DAY", "WarnBrush"),
            PropEventKind.Unlocked => ("UNLOCKED", "MutedBrush"),
            _ => ("START", "MutedBrush"),
        };
        var g = new Grid { Height = 24 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ClosedCols[0].W) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ClosedCols[1].W) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ClosedCols.Skip(2).Sum(c => c.W)) });
        var mark = VdReplay.App.Theme.Icon.Of("IconDiamond", 12, Res<Brush>(brush));
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        var time = new TextBlock { Text = Time(e.Us), Foreground = Res<Brush>("TextBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        var pill = new Border { Background = Res<Brush>(brush), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = label, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Res<Brush>(brush == "MutedBrush" ? "BackBrush" : "OnAccentBrush") } };
        var text = new TextBlock { Text = e.Text, Foreground = Res<Brush>("TextSoftBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(time, 1);
        var rest = new StackPanel { Orientation = Orientation.Horizontal, Children = { pill, text } };
        Grid.SetColumn(rest, 2);
        g.Children.Add(mark); g.Children.Add(time); g.Children.Add(rest);
        time.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        return new Border { Child = g, Background = Res<Brush>("InsetBrush"), CornerRadius = new CornerRadius(4), ToolTip = "Prop mode event" };
    }

    private void BuildOpen(SimBroker b)
    {
        if (b.Trades.Count == 0 && b.Orders.Count == 0) { Empty("No open positions or working orders"); return; }
        foreach (var t in b.Trades)
        {
            var s = b.Spec(t.Symbol); var pnl = b.TradePnl(t);
            _rows.Children.Add(Row(OpenCols, [Time(t.EntryUs), t.Symbol, "Position", t.Side == 1 ? "Long" : "Short", t.Qty.ToString(Inv), Sizing.FormatPrice(s, t.Entry),
                t.Sl is { } sl ? Sizing.FormatPrice(s, sl) : "—", t.Tp is { } tp ? Sizing.FormatPrice(s, tp) : "—", Signed(pnl)], pnl));
        }
        foreach (var o in b.Orders)
        {
            var s = b.Spec(o.Symbol);
            _rows.Children.Add(Row(OpenCols, [Time(o.PlacedUs), o.Symbol, o.Type == OrderType.Limit ? "Limit" : "Stop", o.Side == 1 ? "Buy" : "Sell", o.Qty.ToString(Inv),
                Sizing.FormatPrice(s, o.Price!.Value), o.Sl is { } sl ? Sizing.FormatPrice(s, sl) : "—", o.Tp is { } tp ? Sizing.FormatPrice(s, tp) : "—", ""], 0));
        }
    }

    private void Empty(string text) =>
        _rows.Children.Add(new TextBlock { Text = text, Foreground = Res<Brush>("MutedBrush"), FontSize = 12.5, Margin = new Thickness(8, 10, 0, 0) });

    private static Border Row((string Head, double W, bool Right)[] cols, string[] cells, double pnl)
    {
        var g = new Grid();
        Fill(g, cols, cells, pnl, header: false);
        var b = new Border { Child = g, Background = Brushes.Transparent, CornerRadius = new CornerRadius(4) };
        b.MouseEnter += (_, _) => b.Background = Res<Brush>("HoverBrush");
        b.MouseLeave += (_, _) => b.Background = b.Tag is true ? Res<Brush>("InsetBrush") : Brushes.Transparent;
        return b;
    }

    /// <summary>Wiersz trade'u otwartego w szczegółach (wszystkie częściowe zamknięcia TRADE).</summary>
    private static void Select(Border row) { row.Tag = true; row.Background = Res<Brush>("InsetBrush"); row.BorderBrush = Res<Brush>("AccentEdgeBrush"); row.BorderThickness = new Thickness(1, 0, 0, 0); }

    private static void Fill(Grid g, (string Head, double W, bool Right)[] cols, string[] cells, double? pnl, bool header)
    {
        g.Height = header ? 20 : 24;
        for (var i = 0; i < cols.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cols[i].W) });
            var brush = header ? "MutedBrush" : cols[i].Head is "P/L $" or "R" && pnl is { } p && p != 0 ? (p > 0 ? "AccentBrush" : "DangerBrush") : "TextBrush";
            var t = new TextBlock
            {
                Text = cells[i], FontSize = header ? 10.5 : 12, FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Res<Brush>(brush),
                VerticalAlignment = VerticalAlignment.Center, TextAlignment = cols[i].Right ? TextAlignment.Right : TextAlignment.Left, Margin = new Thickness(6, 0, 6, 0),
            };
            t.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            Grid.SetColumn(t, i); g.Children.Add(t);
        }
    }

    /// <summary>„Session note” + ołówek (notatka sesji już jest).</summary>
    private static StackPanel NoteWithPencil()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "Session note", VerticalAlignment = VerticalAlignment.Center });
        var i = VdReplay.App.Theme.Icon.Of("IconEdit", 13);
        i.Margin = new Thickness(5, 0, 0, 0);
        sp.Children.Add(i);
        return sp;
    }

    private static string Time(long us) => VdReplay.Core.Replay.BlindDates.Format(PlTime.ToLocal(us), "dd.MM HH:mm:ss");
    private static string Money(double v) => (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("#,0.00", Inv);
    private static string Signed(double v) => (v < 0 ? "-$" : v > 0 ? "+$" : "$") + Math.Abs(v).ToString("#,0.00", Inv);
}
