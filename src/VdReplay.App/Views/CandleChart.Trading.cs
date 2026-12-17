using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Trading;

namespace VdReplay.App.Views;

/// <summary>
/// Symulator na wykresie jako pudełka w stylu Price targets: czerwona strefa entry↔SL,
/// zielona entry↔najdalszy TP, linia i plakietka (kwota, R) per cel, plakietka wejścia z P/L po prawej. Propozycja: od bieżącej świecy na 12 świec;
/// zlecenie oczekujące: przerywane i bledsze; pozycja: od świecy wejścia do bieżącej (rośnie z replayem); zamknięty trade sesji: od wejścia do
/// wyjścia, blady, z wynikiem. Poziomy przeciągane myszą (linia w pudełku albo plakietka), krzyżyk na plakietce usuwa poziom. Markery trójkąt w górętrójkąt w dół pusty trójkąt w górępusty trójkąt w dół na świecach.
/// Osobny <see cref="DrawingVisual"/> — odświeżany po każdej klatce replaya, akcji i w trakcie przeciągania, bez przerysowania świec.
/// </summary>
public sealed partial class CandleChart
{
    private const double TrGrab = 5;
    private const int TrProposalBars = 12;
    private TradingHub? _hub;
    private DrawingVisual _ovTrade = null!;
    private IReadOnlyList<TradeBox> _trBoxes = [];
    private readonly List<(Rect R, BoxLevel L)> _trHits = [];
    private readonly List<(Rect R, BoxLevel L)> _trClose = [];
    private BoxLevel? _trDrag;
    private double _trDragPrice;

    /// <summary>Podpina symulator (null = wykres bez handlu, np. TPO).</summary>
    internal void SetTrading(TradingHub? hub)
    {
        if (ReferenceEquals(_hub, hub)) return;
        if (_hub is not null) _hub.Updated -= OnTradingUpdated;
        _hub = hub;
        if (_hub is not null) _hub.Updated += OnTradingUpdated;
        DrawTrading();
    }

    private void OnTradingUpdated() => DrawTrading();

    /// <summary>Pokazuje trade (wejście–wyjście) na wykresie: prawa krawędź kilkanaście świec za wyjściem, cena dopasowana sama.</summary>
    internal void ShowTimeRange(long fromSec, long toSec)
    {
        if (_n == 0) return;
        var ie = Math.Clamp(LowerIndex(toSec + 1) - 1, 0, _n - 1);
        var ib = Math.Clamp(LowerIndex(fromSec + 1) - 1, 0, _n - 1);
        var end = _c[Math.Min(ie + 15, _n - 1)].Time;
        var visible = Math.Max(60, (ie - ib) * 3 + 30);
        SetView(end, visible);
    }

    private static bool SameLevel(BoxLevel a, BoxLevel b) => a.Kind == b.Kind && a.Ids.Count > 0 && a.Ids.SequenceEqual(b.Ids);
    private double PriceOf(BoxLevel l) => _trDrag is { } d && SameLevel(d, l) ? _trDragPrice : l.Price;
    private string TextOf(BoxLevel l) => _trDrag is { } d && SameLevel(d, l) ? DragText(l, _trDragPrice) : l.Text;
    private double XOfUs(long us) => XCenter(Math.Clamp(LowerIndex(us / 1_000_000 + 1) - 1, 0, _n - 1));

    private void DrawTrading()
    {
        using var dc = _ovTrade.RenderOpen();
        _trClose.Clear(); _trHits.Clear(); _trTags.Clear();
        if (_hub is null || !_frOk || _n == 0 || string.IsNullOrEmpty(_symbol)) { _trBoxes = []; return; }
        _trBoxes = _hub.Boxes(_symbol);
        var f = _fr;
        double pw = f.Pw, ph = f.Ph, lo = f.Lo, hi = f.Hi;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw + AxisW, ph)));
        DrawFillMarks(dc, pw, ph, lo, hi);
        var axis = new List<(double Price, double Y, Brush Ink)>();
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw, ph)));
        foreach (var b in _trBoxes) DrawTradeBox(dc, b, pw, lo, hi, ph, axis);
        PlaceTradeTags(dc);
        DrawPropFloor(dc, pw, lo, hi, ph);
        dc.Pop();
        // znaczniki cen na osi (żywe poziomy), bliskie rozsuwane w dół o min. 19 px
        axis.Sort((a, b) => a.Y.CompareTo(b.Y));
        var last = double.NegativeInfinity;
        foreach (var (price, y, ink) in axis)
        {
            var ly = Math.Max(y, last + 19); last = ly;
            var pt = Txt(price.ToString(price % 1 == 0 ? "0" : "0.00", CultureInfo.InvariantCulture), 11, _onAccent, bold: true);
            dc.DrawRectangle(ink, null, new Rect(pw + 1, ly - 9, AxisW - 1, 18));
            dc.DrawText(pt, new Point(pw + 8, ly - pt.Height / 2));
        }
        dc.Pop();
    }

    /// <summary>
    /// Tryb prop (opcja „Drawdown floor line”, domyślnie wył.): cena, przy której equity dotknie podłogi max loss — przy otwartej pozycji
    /// na tym rynku. Pozycje na kilku rynkach naraz albo pozycja netto 0 = brak linii (cena niejednoznaczna).
    /// </summary>
    private void DrawPropFloor(DrawingContext dc, double pw, double lo, double hi, double ph)
    {
        if (_hub is not { Settings.PropFloorLine: true, Broker: { } b } || b.PropFloorPrice(_symbol) is not { } p || p < lo || p > hi) return;
        var y = Floor05(Y(p, lo, hi, ph));
        var ink = Res("DangerBrush");
        dc.DrawLine(OptPen(ink, LineKind.Dash, 1), new Point(0, y), new Point(pw, y));
        // cena w podpisie, nie na osi — plakietka osi zasłaniałaby bieżącą cenę
        var t = Txt($"DD floor {Sizing.Money(b.PropFloor ?? 0)} @ {p.ToString("0.00", CultureInfo.InvariantCulture)}", 11, ink, bold: true);
        dc.DrawText(t, new Point(8, y - t.Height - 2));
    }

    /// <summary>Plakietka do ustawienia: Dir = kierunek odsuwania przy kolizji (-1 w górę, +1 w dół), Rank = pierwszeństwo miejsca (mniej = ważniejsza).</summary>
    private readonly record struct TrTag(BoxLevel L, FormattedText T, Rect R, int Dir, Brush Back, Pen? Border, double Opacity, int Rank);
    private readonly List<TrTag> _trTags = [];

    /// <summary>Plakietki wszystkich pudełek naraz: najpierw propozycja, potem pozycje, zlecenia i zamknięte; kolidująca odsuwa się w swoją stronę.</summary>
    private void PlaceTradeTags(DrawingContext dc)
    {
        var placed = new List<Rect>();
        foreach (var t in _trTags.OrderBy(x => x.Rank))
        {
            var r = t.R;
            for (var k = 0; k < 40; k++)
            {
                var i = placed.FindIndex(q => q.IntersectsWith(r));
                if (i < 0) break;
                r.Y = t.Dir < 0 ? placed[i].Top - r.Height - 2 : placed[i].Bottom + 2;
            }
            placed.Add(r);
            if (t.Opacity < 1) dc.PushOpacity(t.Opacity);
            dc.DrawRoundedRectangle(t.Back, t.Border, r, 3, 3);
            dc.DrawText(t.T, new Point(r.X + 5, r.Y + (r.Height - t.T.Height) / 2));
            if (t.Opacity < 1) dc.Pop();
            if (t.L.Removable) TrCloseMark(dc, t.L, r);
            if (t.L.Ids.Count > 0) _trHits.Add((r, t.L));
        }
    }

    /// <summary>Jedno pudełko: strefy i linie poziomów w jego szerokości; plakietki celów / stopów (jak Price targets) i wejścia z prawej idą do <see cref="PlaceTradeTags"/>.</summary>
    private void DrawTradeBox(DrawingContext dc, TradeBox b, double pw, double lo, double hi, double ph, List<(double, double, Brush)> axis)
    {
        var now = XCenter(_n - 1);
        var x0 = b.StartUs == 0 ? now : XOfUs(b.StartUs);
        var x1 = b.EndUs == 0 ? now : XOfUs(b.EndUs);
        x1 = Math.Max(x1, x0 + (b.Kind is BoxKind.Proposal or BoxKind.Order ? TrProposalBars * _barW : 8));
        var closed = b.Kind == BoxKind.Closed;
        if (closed && (x1 < 0 || x0 > pw)) return;
        var pending = b.Kind == BoxKind.Order;
        var lk = pending ? LineKind.Dash : LineKind.Solid;
        int fillOp = closed ? 7 : pending ? 9 : 18, edgeOp = closed ? 30 : 70, lineOp = closed ? 35 : pending ? 70 : 90;
        var rank = b.Kind switch { BoxKind.Proposal => 0, BoxKind.Position => 1000, BoxKind.Order => 2000, _ => 3000 } + _trTags.Count;
        Brush tpB = _up, slB = Res("ImbSellBrush");
        double YP(double p) => Y(p, lo, hi, ph);
        var pe = PriceOf(b.Entry); var ye = YP(pe);
        BoxLevel? Far(IReadOnlyList<BoxLevel> ls) => ls.Count == 0 ? null : ls.MaxBy(l => Math.Abs(PriceOf(l) - pe));
        if (Far(b.Targets) is { } ft)
            dc.DrawRectangle(FillOf(tpB, fillOp), OptPen(FillOf(tpB, edgeOp), lk, 1), new Rect(new Point(x0, ye), new Point(x1, YP(PriceOf(ft)))));
        if (Far(b.Stops) is { } fs)
            dc.DrawRectangle(FillOf(slB, fillOp), OptPen(FillOf(slB, edgeOp), lk, 1), new Rect(new Point(x0, ye), new Point(x1, YP(PriceOf(fs)))));
        foreach (var l in b.Targets) { var y = Floor05(YP(PriceOf(l))); dc.DrawLine(OptPen(FillOf(tpB, lineOp), lk, 1), new Point(x0, y), new Point(x1, y)); }
        foreach (var l in b.Stops) { var y = Floor05(YP(PriceOf(l))); dc.DrawLine(OptPen(FillOf(slB, lineOp), lk, 1), new Point(x0, y), new Point(x1, y)); }
        var eb = closed ? FillOf(_soft, 45) : _soft;
        dc.DrawLine(OptPen(eb, lk, b.Kind == BoxKind.Position ? 2 : 1), new Point(x0, Floor05(ye)), new Point(x1, Floor05(ye)));
        void Hit(BoxLevel l, double y) { if (l.Ids.Count > 0) _trHits.Add((new Rect(x0, y - TrGrab, x1 - x0, 2 * TrGrab), l)); }
        Hit(b.Entry, ye);
        // plakietka wejścia (P/L, wynik) z prawej strony pudełka, przy braku miejsca z lewej
        var ink = b.Kind is BoxKind.Position or BoxKind.Closed ? b.Pnl >= 0 ? _up : slB : _text;
        var mt = Txt(TextOf(b.Entry), closed ? 10.5 : 11, ink, bold: b.Kind == BoxKind.Position);
        var mw = mt.Width + 10 + (b.Entry.Removable ? 14 : 0); var mh = mt.Height + 4;
        var mx = x1 + 6;
        if (mx + mw > pw) mx = Math.Max(2, x0 - mw - 6);
        _trTags.Add(new(b.Entry, mt, new Rect(mx, ye - mh / 2, mw, mh), 1, _legendBack ??= Dim(_bg, 0.9),
            OptPen(closed ? FillOf(ink, 45) : pending ? FillOf(_soft, 70) : ink == _text ? _soft : ink, lk, 1), closed ? 0.75 : 1, rank));
        if (closed) return;
        // plakietki celów i stopów (jak Price targets): środek pudełka, po stronie z dala od wejścia, od wejścia na zewnątrz
        void Levels(IEnumerable<BoxLevel> ls, Brush col)
        {
            foreach (var l in ls.OrderBy(l => Math.Abs(PriceOf(l) - pe)))
            {
                var y = YP(PriceOf(l)); var up = y < ye;
                var t = Txt(TextOf(l), 10.5, _text);
                var w = t.Width + 10 + (l.Removable ? 14 : 0); var h = t.Height + 2;
                var x = Math.Clamp(x0 + (x1 - x0) / 2 - w / 2, 2, Math.Max(2, pw - w - 2));
                _trTags.Add(new(l, t, new Rect(x, up ? y - h - 3 : y + 3, w, h), up ? -1 : 1, FillOf(col, pending ? 55 : 80), null, 1, rank + _trTags.Count + 1));
                Hit(l, y);
                axis.Add((PriceOf(l), Floor05(y), col));
            }
        }
        Levels(b.Targets, tpB); Levels(b.Stops, slB);
        axis.Add((pe, Floor05(ye), _text));
    }

    /// <summary>Krzyżyk (ikona IconClose) w prawym końcu plakietki.</summary>
    private void TrCloseMark(DrawingContext dc, BoxLevel l, Rect r)
    {
        var xr = new Rect(r.Right - 15, r.Y, 15, r.Height);
        VdReplay.App.Theme.Icon.Draw(dc, "IconClose", new Rect(xr.X + 2.5, r.Y + (r.Height - 10) / 2, 10, 10), _muted, 2);
        _trClose.Add((xr, l));
    }

    private static string DragText(BoxLevel l, double price) =>
        (l.Kind switch { LevelKind.ProposalSl or LevelKind.OrderSl or LevelKind.PositionSl => "SL", LevelKind.ProposalTp or LevelKind.OrderTp or LevelKind.PositionTp => "TP", _ => "Entry" })
        + " → " + price.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Markery wykonań na świecach: wejście trójkąt w górę (kupno) / trójkąt w dół (sprzedaż) pełne, wyjście obrysem.</summary>
    private void DrawFillMarks(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        if (_hub is null || _hub.Workspace.HideTradeMarks) return;   // menu PPM: Hide marks on bars
        var t0 = _c[Math.Max(0, _fr.First)].Time;
        foreach (var fl in _hub.Fills(_symbol))
        {
            var sec = fl.TimeUs / 1_000_000;
            if (sec < t0 || fl.Price < lo || fl.Price > hi) continue;
            var i = LowerIndex(sec + 1) - 1;
            if (i < _fr.First || i > _fr.Last) continue;
            var x = XCenter(i); var y = Y(fl.Price, lo, hi, ph);
            var s = Math.Clamp(_barW * 0.45, 4, 7);
            var up = fl.Side == 1;
            var ink = up ? _up : _down;
            // kupno: grot pod ceną skierowany w górę; sprzedaż: nad ceną w dół
            var tip = new Point(x, up ? y + 2 : y - 2);
            var b1 = new Point(x - s, up ? y + 2 + s * 1.4 : y - 2 - s * 1.4);
            var b2 = new Point(x + s, b1.Y);
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(tip, true, true); c.LineTo(b1, true, false); c.LineTo(b2, true, false); }
            g.Freeze();
            dc.DrawGeometry(fl.IsEntry ? ink : _bg, fl.IsEntry ? null : new Pen(ink, 1.2), g);
        }
    }

    /// <summary>Poziom pod kursorem: linia w pudełku albo jego plakietka (ostatnio narysowane pudełko wygrywa).</summary>
    private BoxLevel? TradeLevelAt(Point p)
    {
        if (_hub is null || !_frOk || p.X > _fr.Pw || p.Y > _fr.Ph) return null;
        for (var i = _trHits.Count - 1; i >= 0; i--)
            if (_trHits[i].R.Contains(p)) return _trHits[i].L;
        return null;
    }

    private bool TradeMouseDown(Point p, MouseButtonEventArgs e)
    {
        if (_hub is null) return false;
        foreach (var (r, l) in _trClose)
            if (r.Contains(p)) { foreach (var id in l.Ids) _hub.RemoveLevel(id); return true; }
        if (TradeLevelAt(p) is not { } level) return false;
        _trDrag = level; _trDragPrice = level.Price;
        CaptureMouse();
        return true;
    }

    private bool TradeMouseMove(Point p)
    {
        if (_trDrag is null)
        {
            if (!_panning && !_scaling && Mouse.LeftButton == MouseButtonState.Released && TradeLevelAt(p) is not null) { Cursor = Cursors.SizeNS; return true; }
            return false;
        }
        _trDragPrice = _fr.Lo + (_fr.Ph - Math.Clamp(p.Y, 0, _fr.Ph)) / _fr.Ph * (_fr.Hi - _fr.Lo);
        Cursor = Cursors.SizeNS;
        // propozycja (Trade panel): przeliczaj na żywo, żeby R:R w panelu i na plakietce szło za myszą (zlecenia/ochrona dalej po puszczeniu)
        if (_hub is not null && _trDrag.Ids.Count > 0 && _trDrag.Ids[0].StartsWith("p:", StringComparison.Ordinal)) _hub.MoveLevel(_trDrag.Ids, _trDragPrice);
        DrawTrading();
        return true;
    }

    private bool TradeMouseUp()
    {
        if (_trDrag is not { } l || _hub is null) return false;
        _trDrag = null;
        _hub.MoveLevel(l.Ids, _trDragPrice);
        DrawTrading();
        return true;
    }
}
