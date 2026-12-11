using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Trading;
using UniformGrid = System.Windows.Controls.Primitives.UniformGrid;

namespace VdReplay.App.Views;

/// <summary>
/// DOM trader na symulatorze (spec klona §1 i §5.5), z tym, co da się uczciwie pokazać bez księgi zleceń: drabinka cen, wolumen na cenie
/// bieżącej sesji z podziałem na sprzedaż po bid / kupno po ask (agresor), ostatnia cena z podświetleniem, nasze zlecenia i pozycja.
/// Klik w Buy / Sell = limit po stronie pasywnej, stop po aktywnej; przeciąganie zlecenia = zmiana ceny; prawy klik = anuluj.
/// Gdy dla symbolu i czasu replaya są dane księgi (e7d, <see cref="DepthHub"/>), kolumny 2 i 4 to Bid size / Ask size ze stanu księgi w tej chwili
/// (paski wg rozmiaru); bez danych — wolumen po agresorze i „No order book data”. Obok wbudowany OE (ilość, ASK / BID / MKT, Flatten, Reverse, BE, Cancel).
/// </summary>
internal sealed class DomPanelView : DockPanel
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    private readonly TradingHub _hub;
    private readonly DomLadder _ladder;
    private readonly TextBlock _pos = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _msg = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _sym = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _qty = new() { Height = 26, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _auto = new() { Content = new TextBlock { Text = "Auto center", FontSize = 12, Foreground = Res<Brush>("TextSoftBrush") }, IsChecked = true, Margin = new Thickness(0, 6, 0, 0), Focusable = false };

    public DomPanelView(TradingHub hub, DomViewModel? owner = null)
    {
        _hub = hub;
        _ladder = new DomLadder(hub);
        var oe = new StackPanel { Width = 140, Margin = new Thickness(8, 6, 8, 6) };
        var sim = new Border { Background = Res<Brush>("PocBrush"), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock { Text = "SIM", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Res<Brush>("OnAccentBrush") }, ToolTip = "Simulated account - no broker, no real orders" };
        oe.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { sim, _sym } });
        oe.Children.Add(_pos);
        oe.Children.Add(new TextBlock { Text = "QUANTITY", Style = Res<Style>("SectionLabel"), Margin = new Thickness(0, 10, 0, 4) });
        _qty.LostFocus += (_, _) => { if (int.TryParse(_qty.Text, NumberStyles.Integer, Inv, out var q) && q > 0) { _hub.Settings.QuickQuantity = Math.Min(q, 99); _hub.TouchSettings(); } };
        oe.Children.Add(_qty);
        var qb = new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var q in new[] { 1, 2, 5, 10 }) { var v = q; qb.Children.Add(Btn(q.ToString(Inv), () => { _hub.Settings.QuickQuantity = v; _hub.TouchSettings(); })); }
        oe.Children.Add(qb);
        var bs = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
        bs.Children.Add(Btn("Buy ASK", () => Quick(1, QuickPrice.Ask), "AccentBrush"));
        bs.Children.Add(Btn("Sell BID", () => Quick(-1, QuickPrice.Bid), "DangerBrush"));
        bs.Children.Add(Btn("Buy MKT", () => Quick(1, QuickPrice.Market), "AccentBrush"));
        bs.Children.Add(Btn("Sell MKT", () => Quick(-1, QuickPrice.Market), "DangerBrush"));
        oe.Children.Add(bs);
        var acts = new UniformGrid { Columns = 1, Margin = new Thickness(0, 4, 0, 0) };
        acts.Children.Add(Btn("Flatten", () => _hub.Run(d => d.Flatten(_hub.ActiveContract))));
        acts.Children.Add(Btn("Reverse", () => _hub.Run(d => d.Reverse(_hub.ActiveContract))));
        acts.Children.Add(Btn("Break even", () => _hub.Run(d => d.BreakEven(_hub.ActiveContract))));
        acts.Children.Add(Btn("Cancel orders", () => _hub.Run(d => d.Cancel(_hub.ActiveContract))));
        acts.Children.Add(Btn("Cancel limits", () => _hub.Run(d => d.Cancel(_hub.ActiveContract, OrderType.Limit))));
        acts.Children.Add(Btn("Cancel stops", () => _hub.Run(d => d.Cancel(_hub.ActiveContract, OrderType.Stop))));
        oe.Children.Add(acts);
        oe.Children.Add(Btn("Center (Space)", () => _ladder.CenterNow()));
        _auto.Checked += (_, _) => _ladder.AutoCenter = true; _auto.Unchecked += (_, _) => _ladder.AutoCenter = false;
        oe.Children.Add(_auto);
        oe.Children.Add(_msg);
        var side = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = oe, BorderBrush = Res<Brush>("LineBrush") };
        SetDock(side, Dock.Right);
        Children.Add(side);
        var sep = new Border { Width = 1, Background = Res<Brush>("LineBrush") };
        SetDock(sep, Dock.Right);
        Children.Add(sep);
        Children.Add(_ladder);
        _ladder.AutoCenterChanged += () => _auto.IsChecked = _ladder.AutoCenter;
        _ladder.Focusable = true;
        _ladder.KeyDown += (_, e) => { if (e.Key == Key.Space) { _ladder.CenterNow(); e.Handled = true; } };
        _hub.Updated += Refresh;
        if (owner is not null) owner.Closed += () => _hub.Updated -= Refresh;
        Refresh();
    }

    internal DomLadder Ladder => _ladder;

    private void Quick(int side, QuickPrice how) =>
        _hub.Order(TradingHub.Describe(side, _hub.Settings.QuickQuantity, _hub.ActiveContract, how == QuickPrice.Market ? "at market" : "at " + how.ToString().ToLowerInvariant()),
            d => d.QuickEntry(_hub.ActiveContract, side, how, _hub.Settings.QuickQuantity));

    private void Refresh()
    {
        var c = _hub.ActiveContract;
        _sym.Text = c + " · " + _hub.ActiveUnderlying;
        if (!_qty.IsKeyboardFocusWithin) _qty.Text = _hub.Settings.QuickQuantity.ToString(Inv);
        if (_hub.Broker is not { } b) { _pos.Text = "No session"; _pos.Foreground = Res<Brush>("MutedBrush"); }
        else
        {
            var (q, avg) = b.Position(c);
            var pnl = b.Trades.Where(t => t.Symbol == c).Sum(b.TradePnl);
            _pos.Text = q == 0 ? "Flat" : $"{(q > 0 ? "LONG" : "SHORT")} {Math.Abs(q)} @ {avg.ToString("0.00", Inv)}\n{(pnl >= 0 ? "+" : "-")}${Math.Abs(pnl).ToString("#,0.00", Inv)}";
            _pos.Foreground = Res<Brush>(q == 0 ? "TextSoftBrush" : pnl < 0 ? "DangerBrush" : "AccentBrush");
        }
        _msg.Text = _hub.Message;
        _msg.Foreground = Res<Brush>(_hub.MessageIsError ? "DangerBrush" : "MutedBrush");
        _ladder.InvalidateVisual();
    }

    private static Button Btn(string s, Action a, string? ink = null)
    {
        var b = new Button { Content = new TextBlock { Text = s, FontSize = 12, Foreground = Res<Brush>(ink ?? "TextBrush"), FontWeight = ink is null ? FontWeights.Normal : FontWeights.SemiBold }, Height = 26, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 4, 4), Focusable = false };
        b.Click += (_, _) => a();
        return b;
    }
}

/// <summary>Drabinka DOM (rysowana): Buy | Sold @ bid | Price | Bought @ ask | Sell | Volume.</summary>
internal sealed class DomLadder : FrameworkElement
{
    private const double RowH = 18, HeadH = 22, FootH = 20;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Heads = ["Buy", "Sold @ bid", "Price", "Bought @ ask", "Sell", "Volume"];
    private static readonly string[] HeadsBook = ["Buy", "Bid size", "Price", "Ask size", "Sell", "Volume"];
    private static readonly double[] Widths = [54, 70, 78, 70, 54];
    private readonly TradingHub _hub;
    private readonly PriceVolumes _pv = new();
    private readonly Typeface _face, _bold;
    private long? _center;
    private (int Col, long Key, IReadOnlyList<string> Ids)? _drag;
    private long _dragKey;
    private Point? _mouse;
    private readonly Brush _bg, _text, _muted, _soft, _line, _up, _danger, _poc, _hover, _onAccent, _upDim, _downDim, _control, _bidBar, _askBar;
    private readonly Pen _gridPen, _lastPen;

    public DomLadder(TradingHub hub)
    {
        _hub = hub;
        var ff = (FontFamily)(Application.Current?.TryFindResource("UiFont") ?? new FontFamily("Segoe UI"));
        _face = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _bold = new Typeface(ff, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        Brush R(string k) => (Brush)Application.Current.FindResource(k);
        _bg = R("InsetBrush"); _text = R("TextBrush"); _muted = R("MutedBrush"); _soft = R("TextSoftBrush"); _line = R("LineBrush"); _up = R("AccentBrush");
        _danger = R("DangerBrush"); _poc = R("PocBrush"); _hover = R("HoverBrush"); _onAccent = R("OnAccentBrush"); _control = R("ControlBrush");
        _upDim = Dim(R("AccentBrush"), 0.35); _downDim = Dim(R("DownBrush"), 0.45);
        _bidBar = Dim(R("DepthBidBrush"), 0.35); _askBar = Dim(R("DepthAskBrush"), 0.35);
        _gridPen = new Pen(_line, 1); _gridPen.Freeze();
        _lastPen = new Pen(R("TextBrush"), 1); _lastPen.Freeze();
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        Loaded += (_, _) => DepthHub.Changed += InvalidateVisual;
        Unloaded += (_, _) => DepthHub.Changed -= InvalidateVisual;
    }

    /// <summary>Stan księgi dla symbolu wykresu na czas replaya (null = brak danych / luka / dzień jeszcze się wczytuje).</summary>
    internal Core.Depth.DepthBook? Book(string underlying, long tUs)
    {
        if (tUs <= 0) return null;
        var sym = Core.Charting.Instrument.ByUiName(underlying).DataName;
        return DepthHub.Day(sym, Core.Depth.DepthStore.UtcDay(tUs))?.At(tUs);
    }

    /// <summary>Ostatnio narysowany stan księgi (zrzuty, testy).</summary>
    internal Core.Depth.DepthBook? LastBook { get; private set; }

    /// <summary>Auto centrowanie: gdy ostatnia cena wychodzi poza widoczne wiersze (z marginesem 3), drabinka wraca na środek.</summary>
    public bool AutoCenter { get; set; } = true;
    /// <summary>Przewinięcie kółkiem wyłączyło auto centrowanie (pole w OE się odznacza).</summary>
    public event Action? AutoCenterChanged;

    private static Brush Dim(Brush b, double o) { var c = b.Clone(); c.Opacity = o; c.Freeze(); return c; }

    public void CenterNow() { _center = null; if (!AutoCenter) { AutoCenter = true; AutoCenterChanged?.Invoke(); } InvalidateVisual(); }

    private int Rows => Math.Max(1, (int)((ActualHeight - HeadH - FootH) / RowH));

    private long TopKey(long center) => center + Rows / 2;

    private FormattedText Txt(string s, Brush b, double size = 11.5, bool bold = false) =>
        new(s, Inv, FlowDirection.LeftToRight, bold ? _bold : _face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(_bg, null, new Rect(0, 0, w, h));
        if (w < 60 || h < 60) return;
        var under = _hub.ActiveUnderlying;
        var spec = Contracts.Get(_hub.ActiveContract);
        var src = _hub.SourceOf(under);
        if (src is not null && _hub.TimeUs > 0) _pv.Sync(src.Ticks, spec.TickSize, _hub.TimeUs);
        var mark = _hub.Mark(under);
        var book = LastBook = Book(under, _hub.TimeUs);
        var heads = book is null ? Heads : HeadsBook;
        // nagłówek
        var x = 0.0;
        for (var c = 0; c < heads.Length; c++)
        {
            var cw = c < Widths.Length ? Widths[c] : Math.Max(40, w - x);
            var t = Txt(heads[c], _muted, 10.5, true);
            dc.DrawText(t, new Point(x + (cw - t.Width) / 2, (HeadH - t.Height) / 2));
            x += cw;
        }
        dc.DrawLine(_gridPen, new Point(0, HeadH - 0.5), new Point(w, HeadH - 0.5));
        var foot = Txt(mark is null ? "No price - open a session" : (book is null ? "No order book data" : "Order book at replay time") + " · volume = traded this session" + (_pv.Complete ? "" : " (partial: earlier ticks not in memory)"), _muted, 10.5);
        dc.DrawText(foot, new Point(6, h - FootH + (FootH - foot.Height) / 2));
        if (mark is not { } last) return;

        var lastKey = _pv.Key(last);
        var rows = Rows;
        if (_center is null || (AutoCenter && Math.Abs(lastKey - _center.Value) > rows / 2 - 3)) _center = lastKey;
        var top = TopKey(_center.Value);
        // nasze zlecenia i ochrona: kolumna Buy = zlecenia kupna, Sell = sprzedaży (SL/TP longa stoją w Sell)
        var cells = new Dictionary<(int, long), (string Text, List<string> Ids, Brush Ink)>();
        double? posPrice = null; var posSide = 0;
        foreach (var l in _hub.Lines(under))
        {
            if (l.Kind is LevelKind.ProposalEntry or LevelKind.ProposalSl or LevelKind.ProposalTp) continue;
            if (l.Kind == LevelKind.PositionEntry) { posPrice = l.Price; posSide = l.Side; continue; }
            var exitSide = l.Kind is LevelKind.OrderEntry ? l.Side : -l.Side;
            var col = exitSide == 1 ? 0 : 4;
            var key = _pv.Key(l.Price);
            var label = l.Kind switch { LevelKind.OrderEntry => l.Text.Contains(" STP ") ? "STP" : "LMT", LevelKind.OrderSl or LevelKind.PositionSl => "SL", _ => "TP" };
            var qty = l.Text.Split(' ').FirstOrDefault(s => s.StartsWith('x'))?.TrimStart('x') ?? "";
            var ink = label == "SL" ? _danger : label == "TP" ? _up : exitSide == 1 ? _up : _danger;
            if (cells.TryGetValue((col, key), out var have)) { have.Ids.AddRange(l.Ids); cells[(col, key)] = (have.Text + "+", have.Ids, have.Ink); }
            else cells[(col, key)] = ($"{label} {qty}", [.. l.Ids], ink);
        }
        var posKey = posPrice is { } pp ? _pv.Key(pp) : long.MinValue;
        var maxV = Math.Max(1, _pv.MaxLevel);
        Dictionary<long, int>? bidSz = null, askSz = null; var maxBook = 1;
        if (book is not null)
        {
            bidSz = []; askSz = [];
            foreach (var l in book.Bids) { var kk = _pv.Key(l.Price); bidSz[kk] = bidSz.GetValueOrDefault(kk) + l.Size; maxBook = Math.Max(maxBook, bidSz[kk]); }
            foreach (var l in book.Asks) { var kk = _pv.Key(l.Price); askSz[kk] = askSz.GetValueOrDefault(kk) + l.Size; maxBook = Math.Max(maxBook, askSz[kk]); }
        }
        for (var r = 0; r < rows; r++)
        {
            var key = top - r;
            var y = HeadH + r * RowH;
            var price = _pv.PriceOf(key);
            var vol = _pv.ByTick.GetValueOrDefault(key);
            var isLast = key == lastKey;
            if (isLast) dc.DrawRectangle(_hover, null, new Rect(0, y, w, RowH));
            if (_mouse is { } m && m.Y >= y && m.Y < y + RowH && (m.X < Widths[0] || (m.X >= Sum(4) && m.X < Sum(5)))) dc.DrawRectangle(_control, null, new Rect(m.X < Widths[0] ? 0 : Sum(4), y, Widths[0], RowH));
            // cena
            var priceInk = key == posKey ? (posSide == 1 ? _up : _danger) : isLast ? _text : _soft;
            if (key == posKey) dc.DrawRectangle(Dim(priceInk, 0.25), null, new Rect(Sum(2), y + 1, Widths[2], RowH - 2));
            var pt = Txt(price.ToString("F" + Sizing.Decimals(spec.TickSize), Inv), priceInk, 11.5, isLast || key == posKey);
            dc.DrawText(pt, new Point(Sum(2) + (Widths[2] - pt.Width) / 2, y + (RowH - pt.Height) / 2));
            if (isLast) dc.DrawRectangle(null, _lastPen, new Rect(Sum(2) + 0.5, y + 0.5, Widths[2] - 1, RowH - 1));
            if (bidSz is not null && askSz is not null)
            {
                // księga: rozmiar na poziomie w chwili replaya, pasek od ceny na zewnątrz
                if (bidSz.TryGetValue(key, out var bs))
                {
                    var bw = (Widths[1] - 4) * bs / maxBook;
                    dc.DrawRectangle(_bidBar, null, new Rect(Sum(2) - 2 - bw, y + 2, bw, RowH - 4));
                    var t = Txt(bs.ToString(Inv), _text); dc.DrawText(t, new Point(Sum(2) - 6 - t.Width, y + (RowH - t.Height) / 2));
                }
                if (askSz.TryGetValue(key, out var asz))
                {
                    var aw = (Widths[3] - 4) * asz / maxBook;
                    dc.DrawRectangle(_askBar, null, new Rect(Sum(3) + 2, y + 2, aw, RowH - 4));
                    var t = Txt(asz.ToString(Inv), _text); dc.DrawText(t, new Point(Sum(3) + 6, y + (RowH - t.Height) / 2));
                }
            }
            // wolumen po agresorze (bez księgi)
            else
            {
                if (vol.Bid > 0) { var t = Txt(vol.Bid.ToString(Inv), _soft); dc.DrawText(t, new Point(Sum(2) - 6 - t.Width, y + (RowH - t.Height) / 2)); }
                if (vol.Ask > 0) { var t = Txt(vol.Ask.ToString(Inv), _soft); dc.DrawText(t, new Point(Sum(3) + 6, y + (RowH - t.Height) / 2)); }
            }
            if (bidSz is null && isLast && _pv.Last is { } lt)
            {
                // ostatni handel: rozmiar przy stronie agresora
                var t = Txt(lt.Volume.ToString(Inv), _text, 11.5, true);
                var lx = lt.Aggressor == Core.Data.TickDay.AggrSell ? Sum(1) + 4 : Sum(4) - 4 - t.Width;
                dc.DrawText(t, new Point(lx, y + (RowH - t.Height) / 2));
            }
            // pasek wolumenu (sprzedaż po bid | kupno po ask)
            var vx = Sum(5) + 4; var vw = Math.Max(0, w - vx - 6);
            var tot = vol.Bid + vol.Ask;
            if (tot > 0 && vw > 0)
            {
                var len = vw * tot / maxV;
                var bl = len * vol.Bid / tot;
                dc.DrawRectangle(_downDim, null, new Rect(vx, y + 3, bl, RowH - 6));
                dc.DrawRectangle(_upDim, null, new Rect(vx + bl, y + 3, len - bl, RowH - 6));
            }
            // nasze zlecenia
            foreach (var col in new[] { 0, 4 })
            {
                var k2 = key;
                if (_drag is { } d && d.Col == col && d.Key == key) continue;
                if (_drag is { } d2 && d2.Col == col && _dragKey == key && cells.TryGetValue((col, d2.Key), out var dc2)) DrawCell(dc, col, y, dc2.Text, dc2.Ink, true);
                else if (cells.TryGetValue((col, k2), out var cell)) DrawCell(dc, col, y, cell.Text, cell.Ink, false);
            }
            dc.DrawLine(_gridPen, new Point(0, y + RowH - 0.5), new Point(Sum(5), y + RowH - 0.5));
        }
        for (var c = 1; c <= 5; c++) dc.DrawLine(_gridPen, new Point(Sum(c) - 0.5, 0), new Point(Sum(c) - 0.5, HeadH + rows * RowH));
        _cells = cells;
        _top = top;
    }

    private Dictionary<(int, long), (string Text, List<string> Ids, Brush Ink)> _cells = [];
    private long _top;

    private void DrawCell(DrawingContext dc, int col, double y, string text, Brush ink, bool ghost)
    {
        var r = new Rect(Sum(col) + 2, y + 1, Widths[col] - 4, RowH - 2);
        dc.DrawRectangle(ghost ? null : Dim(ink, 0.22), new Pen(ink, 1), r);
        var t = Txt(text, ink, 11, true);
        dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, y + (RowH - t.Height) / 2));
    }

    private static double Sum(int cols) { var s = 0.0; for (var i = 0; i < cols && i < Widths.Length; i++) s += Widths[i]; return s; }

    private (int Col, long Key)? Hit(Point p)
    {
        if (p.Y < HeadH || p.Y >= HeadH + Rows * RowH) return null;
        var key = _top - (long)Math.Floor((p.Y - HeadH) / RowH);
        if (p.X < Widths[0]) return (0, key);
        if (p.X >= Sum(4) && p.X < Sum(5)) return (4, key);
        return (2, key);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_center is { } c) { _center = c + Math.Sign(e.Delta) * 3; if (AutoCenter) { AutoCenter = false; AutoCenterChanged?.Invoke(); } InvalidateVisual(); }
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Hit(e.GetPosition(this)) is not { } h || h.Col == 2) return;
        if (_cells.TryGetValue((h.Col, h.Key), out var cell))
        {
            _drag = (h.Col, h.Key, cell.Ids); _dragKey = h.Key;
            CaptureMouse();
        }
        else
        {
            var price = _pv.PriceOf(h.Key);
            var side = h.Col == 0 ? 1 : -1;
            _hub.Order(TradingHub.Describe(side, _hub.Settings.QuickQuantity, _hub.ActiveContract, "@ " + Sizing.FormatPrice(Contracts.Get(_hub.ActiveContract), price)),
                d => d.PlaceAt(_hub.ActiveContract, side, price, _hub.Settings.QuickQuantity));
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        if (_drag is not null && Hit(_mouse.Value) is { } h) _dragKey = h.Key;
        Cursor = _drag is not null ? Cursors.SizeNS : Hit(_mouse.Value) is { } hh && hh.Col != 2 ? (_cells.ContainsKey((hh.Col, hh.Key)) ? Cursors.SizeNS : Cursors.Hand) : Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _mouse = null; InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is not { } d) return;
        _drag = null;
        ReleaseMouseCapture();
        if (_dragKey != d.Key) _hub.MoveLevel(d.Ids, _pv.PriceOf(_dragKey));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Hit(e.GetPosition(this)) is { } h && _cells.TryGetValue((h.Col, h.Key), out var cell))
        {
            foreach (var id in cell.Ids) _hub.RemoveLevel(id);
            e.Handled = true;
        }
    }

    /// <summary>Zrzuty / kontrole: komórki naszych zleceń i poziomy wolumenu z ostatniego rysunku.</summary>
    internal int CellCount => _cells.Count;
    internal int VolumeLevels => _pv.ByTick.Count;

    /// <summary>Zrzuty: kursor nad komórką (podświetlenie).</summary>
    internal void SetMouse(Point? p) { _mouse = p; InvalidateVisual(); }
}
