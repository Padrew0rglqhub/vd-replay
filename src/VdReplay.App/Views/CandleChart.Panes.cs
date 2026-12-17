using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>Podokna pod wykresem: Delta (świece delty z cieniami min/max) i Cumulative delta (świece CVD, zero, opcjonalna MA). Oś czasu i crosshair wspólne z wykresem.
/// Rysunki podokna (e5d, <see cref="VdReplay.Core.Drawing.DrawingObject.Pane"/>) rysują się zaraz po słupkach, w pasie podokna i w jego skali.</summary>
public sealed partial class CandleChart
{
    private enum PaneKind { Delta, Cvd, Custom }
    private readonly record struct PaneRef(PaneKind Kind, string Id);
    private const int MaxPanes = 8;

    private sealed class PaneData
    {
        public int From;
        public DeltaBar[] D = [];
        public CvdBar[] C = [];
        public double[] Ma = [];
    }

    private IndicatorSettings? _ind;
    private M1Bar[] _m1 = [];
    private long _firstTick;
    private Action? _paneResized;
    private int _resizing = -1;
    private double _resizeStartY, _resizeStartH;
    private PaneData? _pd;
    private string _pdKey = "";
    private readonly (double Lo, double Hi)[] _paneRange = new (double, double)[MaxPanes];
    private readonly (double Y0, double H)[] _paneGeo = new (double, double)[MaxPanes];
    /// <summary>Podokno ma skalę w ostatniej klatce (widoczne, z danymi) — można w nim rysować i trafiać rysunki.</summary>
    private readonly bool[] _paneOk = new bool[MaxPanes];
    /// <summary>Podokna narysowane w ostatniej klatce (Id wskaźnika w kolejności slotów <see cref="_paneGeo"/>) — rysunki i trafienia liczą z nich, nie z bieżących ustawień.</summary>
    private readonly string?[] _panesDrawn = new string?[MaxPanes];
    private int _panesDrawnN;
    private Brush? _maBrush;
    private Pen? _maPen, _zeroPen, _divPen;
    /// <summary>Ręczna skala podokna (Id wskaźnika → zakres wartości); brak wpisu = autoskala. Przeciąganie osi podokna / dwuklik = powrót do auto.</summary>
    private readonly Dictionary<string, (double Lo, double Hi)> _paneManual = new();
    private int _paneScaling = -1, _panPane = -1;
    private double _paneDragLo, _paneDragHi;
    /// <summary>Strefa chwytu rozdzielacza podokna (± px od linii).</summary>
    private const double DividerGrip = 6;
    private FpFrame? _paneFp;

    /// <summary>Podokna wskaźników (null/wyłączone = brak). Dane z M1 (zamknięte minuty) + w replayu minuta w budowie z ticków do T.</summary>
    public void SetPanes(IndicatorSettings? ind, M1Bar[] m1, long firstTickSec, ReplayEngine? engine, Instrument? inst, Action? resized)
    {
        _ind = ind; _m1 = m1; _firstTick = firstTickSec; _engine = engine; _inst = inst; _paneResized = resized;
        _pdKey = ""; _cGen++;
        InvalidateBase();
    }

    /// <summary>Podokna w kolejności: Delta, Cumulative delta, potem własne wskaźniki z SeparateWindow (najwyżej <see cref="MaxPanes"/>).</summary>
    private List<PaneRef> ActivePanes()
    {
        var l = new List<PaneRef>(2);
        if (_ind is null) return l;
        // interwał poza zakładką „Visibility” wskaźnika: podokno znika (ukrycie okiem zostawia puste podokno)
        if (_ind.Delta && !IndOffByInterval(IndicatorRegistry.Delta)) l.Add(new(PaneKind.Delta, IndicatorRegistry.Delta));
        if (_ind.Cvd && !IndOffByInterval(IndicatorRegistry.Cvd)) l.Add(new(PaneKind.Cvd, IndicatorRegistry.Cvd));
        foreach (var c in _ind.Custom)
            if (l.Count < MaxPanes && IndicatorRegistry.CustomDef(c.Name).Placement == IndicatorPlacement.Pane && !IndOffByInterval(VdReplay.Core.Custom.CustomCatalog.Id(c.Name))) l.Add(new(PaneKind.Custom, VdReplay.Core.Custom.CustomCatalog.Id(c.Name)));
        return l;
    }

    private double RawHeight(PaneRef p) => p.Kind switch { PaneKind.Delta => _ind!.DeltaHeight, PaneKind.Cvd => _ind!.CvdHeight, _ => _ind!.CustomState(p.Id)?.Height ?? 110 };

    /// <summary>Łączna wysokość podokien (z rozdzielaczami); obszar ceny zachowuje co najmniej 130 px.</summary>
    private double PanesTotal()
    {
        var a = ActivePanes();
        if (a.Count == 0) return 0;
        var sum = a.Sum(p => RawHeight(p) + 1);
        var max = Math.Max(0, ActualHeight - TimeAxisH - 130 - StatsH);
        return Math.Min(sum, max);
    }

    private double Scale() { var a = ActivePanes(); if (a.Count == 0) return 1; var sum = a.Sum(p => RawHeight(p) + 1); var tot = PanesTotal(); return sum <= 0 ? 1 : tot / sum; }

    private double PaneHeight(int idx)
    {
        var a = ActivePanes();
        return idx >= 0 && idx < a.Count ? Math.Max(20, Math.Round(RawHeight(a[idx]) * Scale())) : 0;
    }

    private void ResizePane(int idx, double newH)
    {
        var a = ActivePanes();
        if (idx < 0 || idx >= a.Count) return;
        var others = a.Where((_, i) => i != idx).Sum(p => RawHeight(p) + 1);
        var max = Math.Max(40, ActualHeight - TimeAxisH - 130 - StatsH - others - 1);
        var h = Math.Clamp(newH, 40, max);
        if (a[idx].Kind == PaneKind.Delta) _ind!.DeltaHeight = h; else if (a[idx].Kind == PaneKind.Cvd) _ind!.CvdHeight = h; else if (_ind!.CustomState(a[idx].Id) is { } cs) cs.Height = h;
    }

    /// <summary>Indeks podokna, którego rozdzielacz (linia nad nim) leży pod punktem; -1 = żaden.</summary>
    private int DividerAt(Point p)
    {
        var a = ActivePanes();
        if (a.Count == 0) return -1;
        var y = PriceH + StatsH;
        for (var i = 0; i < a.Count; i++)
        {
            if (Math.Abs(p.Y - (y + 0.5)) <= DividerGrip) return i;
            y += 1 + PaneHeight(i);
        }
        return -1;
    }

    /// <summary>Indeks podokna (z ostatniej klatki) pod współrzędną Y; -1 = żadne.</summary>
    private int PaneAt(double y)
    {
        for (var k = 0; k < _panesDrawnN; k++)
        {
            var (y0, h) = _paneGeo[k];
            if (y >= y0 && y <= y0 + h) return k;
        }
        return -1;
    }

    /// <summary>Zakres podokna k: ręczny, jeśli user go ustawił, inaczej auto (lo, hi). Zwraca też, czy ręczny.</summary>
    private bool PaneManual(int k, ref double lo, ref double hi)
    {
        if (_panesDrawn[k] is not { } id || !_paneManual.TryGetValue(id, out var r) || !(r.Hi > r.Lo)) return false;
        (lo, hi) = r;
        return true;
    }

    private void EnsurePaneTools()
    {
        if (_maPen is not null) return;
        _divPen = new Pen(Dim(_muted, 0.55), 2); _divPen.Freeze();
        _maBrush = Dim(Res("VaBrush"), 0.85);
        _maPen = new Pen(_maBrush, 1.2); _maPen.Freeze();
        _zeroPen = new Pen(Dim(_muted, 0.45), 1) { DashStyle = new DashStyle([2, 3], 0) }; _zeroPen.Freeze();
    }

    private PaneData? Data(int first, int last)
    {
        if (_ind is null || !_ind.Any || _inst is null || (_m1.Length == 0 && !Tk) || _n == 0) return null;
        var vt = Vt;
        if (Tk && vt is null) return null;
        // History: słupki tylko od granicy (CVD i tak liczy się od początku swojej sesji, więc wartości się zgadzają)
        var hIdx = HistIndex(_ind.History);
        if (last < hIdx) return null;
        var from = Math.Max(hIdx, _ind.CvdMa && _ind.Cvd ? Math.Max(0, first - _ind.CvdMaPeriod - 1) : first);
        var key = $"{from}|{last}|{_n}|{_c[from].Time}|{_engine?.CursorUs ?? 0}|{_ind.Reset}|{hIdx}|{_ind.CvdMa}|{_ind.CvdMaPeriod}|{_iv}|{_mode}|{_m1.Length}|{_firstTick}|{vt?.Count ?? 0}";
        if (key == _pdKey && _pd is not null) return _pd;
        var (d, c) = vt is not null ? DeltaSeries.ComputeTick(_c, from, last, vt, _inst, _ind.Reset, hIdx)
                                    : DeltaSeries.Compute(_c, from, last, _m1, _firstTick, _iv, _mode, _inst, _ind.Reset, _engine, _c[hIdx].Time);
        _pd = new PaneData { From = from, D = d, C = c, Ma = _ind.CvdMa && _ind.Cvd ? DeltaSeries.Sma(c, _ind.CvdMaPeriod) : [] };
        _pdKey = key;
        return _pd;
    }

    private static string Num(double v) => v.ToString("N0", Inv).Replace(',', ' ');

    /// <summary>Rysuje podokna; zwraca indeks podokna pod myszą (-1 = żadne).</summary>
    private int DrawPanes(DrawingContext dc, double pw, double ph, double th, int first, int last, Point? mouse)
    {
        var panes = ActivePanes();
        if (panes.Count == 0) return -1;
        EnsurePaneTools();
        var tPa = Now();
        var pd = panes.Any(p => p.Kind != PaneKind.Custom && !_ind!.IsHidden(p.Id)) ? Data(first, last) : null;   // wszystkie podokna ukryte okiem: nic do liczenia
        ToolTicks[TP.PaneData] += Now() - tPa;
        var tPb = Now();
        var under = -1;
        var y = ph + StatsH;
        _panesDrawnN = panes.Count;
        for (var k = 0; k < panes.Count; k++) { _panesDrawn[k] = panes[k].Id; _paneOk[k] = false; }
        for (var k = 0; k < panes.Count; k++)
        {
            var h = PaneHeight(k);
            dc.DrawLine(_divPen, new Point(0, y + 0.5), new Point(pw + AxisW, y + 0.5));   // wyraźny rozdzielacz (chwyt ±DividerGrip px)
            var y0 = y + 1;
            _paneGeo[k] = (y0, h);
            if (mouse is { } mo && mo.Y >= y0 && mo.Y <= y0 + h) under = k;
            if (panes[k].Kind == PaneKind.Custom) DrawCustomPane(dc, pw, y0, h, panes[k].Id, k, first, last);
            else DrawPane(dc, pw, y0, h, panes[k].Kind, k, pd, first, last);
            DrawPaneDrawings(dc, panes[k].Id, th);   // rysunki podokna nad słupkami, w jego pasie
            y = y0 + h;
        }
        ToolTicks[TP.PaneDraw] += Now() - tPb;
        return under;
    }

    private void DrawPane(DrawingContext dc, double pw, double y0, double h, PaneKind kind, int k, PaneData? pd, int first, int last)
    {
        PaneGrid(dc, pw, y0, h, first, last);
        if (_ind!.IsHidden(PaneId(kind))) { _paneRange[k] = (0, 0); return; }   // ukryty okiem: podokno zostaje puste, bez etykiet osi
        if (_inst is { HasTradeData: false } && h >= 12)
        {
            var t = Txt(QuotesNote, 11, _muted);
            dc.DrawText(t, new Point(8, y0 + Math.Max(2, (h - t.Height) / 2)));
            _paneRange[k] = (0, 0); return;
        }
        if (pd is null || h < 12) return;
        DrawPaneBody(dc, pw, y0, h, kind, k, pd, first, last);
    }

    /// <summary>Pionowe linie siatki podokna (te same co na wykresie).</summary>
    private void PaneGrid(DrawingContext dc, double pw, double y0, double h, int first, int last)
    {
        var step = ChartMath.TimeLabelStep(_barW, 92);
        for (var i = Math.Max(first / step * step, 0); i <= last; i += step)
        {
            if (i < first) continue;
            var gx = Math.Floor(XCenter(i)) + 0.5;
            if (gx < 30 || gx > pw - 30) continue;
            dc.DrawLine(_gridPen, new Point(gx, y0), new Point(gx, y0 + h));
        }
    }

    private void DrawPaneBody(DrawingContext dc, double pw, double y0, double h, PaneKind kind, int k, PaneData pd, int first, int last)
    {

        // zakres wartości widocznych świec
        double mn = double.MaxValue, mx = double.MinValue;
        for (var i = first; i <= last; i++)
        {
            var j = i - pd.From;
            if (j < 0 || j >= pd.D.Length) continue;
            if (kind == PaneKind.Delta) { if (!pd.D[j].Has) continue; mn = Math.Min(mn, Math.Min(0, pd.D[j].Low)); mx = Math.Max(mx, Math.Max(0, pd.D[j].High)); mn = Math.Min(mn, pd.D[j].Delta); mx = Math.Max(mx, pd.D[j].Delta); }
            else
            {
                if (!pd.C[j].Has) continue;
                mn = Math.Min(mn, pd.C[j].Low); mx = Math.Max(mx, pd.C[j].High);
                if (pd.Ma.Length > 0 && !double.IsNaN(pd.Ma[j])) { mn = Math.Min(mn, pd.Ma[j]); mx = Math.Max(mx, pd.Ma[j]); }
            }
        }
        if (mn > mx) { _paneRange[k] = (0, 1); return; }
        if (kind == PaneKind.Cvd && mn > 0 || kind == PaneKind.Cvd && mx < 0) { /* zero poza zakresem — linii zera nie rysujemy */ }
        var pad = Math.Max((mx - mn) * 0.08, 1);
        double lo = mn - pad, hi = mx + pad;
        if (PaneManual(k, ref lo, ref hi)) pad = (hi - lo) * 0.074;
        _paneRange[k] = (lo, hi); _paneOk[k] = true;
        double Yv(double v) => y0 + h - (v - lo) / (hi - lo) * h;

        dc.PushClip(new RectangleGeometry(new Rect(0, y0, pw, h)));
        if (0 >= lo && 0 <= hi) dc.DrawLine(_zeroPen, new Point(0, Math.Floor(Yv(0)) + 0.5), new Point(pw, Math.Floor(Yv(0)) + 0.5));

        var wickUp = new StreamGeometry(); var wickDn = new StreamGeometry(); var bodyUp = new StreamGeometry(); var bodyDn = new StreamGeometry();
        var line = new StreamGeometry();
        // oddalenie: słupki w pikselach (jedna bitmapa), MA zostaje linią
        var sl0 = kind == PaneKind.Delta ? "delta" : "cvd";
        var pxl = _barW < BitmapCandleBarW && !VectorCandlesOnly ? PanePixels(PaneId(kind)) : null;
        if (pxl is not null && !pxl.Begin(this, 0, y0, pw, h)) pxl = null;
        int pxUp = pxl is null ? 0 : PixelCanvas.Pbgra(IndBrush(sl0 + ".up", "AccentBrush")), pxDn = pxl is null ? 0 : PixelCanvas.Pbgra(IndBrush(sl0 + ".down", "DownBrush"));
        using (var wu = wickUp.Open()) using (var wd = wickDn.Open()) using (var bu = bodyUp.Open()) using (var bd = bodyDn.Open()) using (var ln = line.Open())
        {
            // szerokość i środek słupka = jak świeca nad nim (DrawCandles): 70 % slotu, przy komórkach footprintu węższa świeca obok komórek
            var bwPlain = Math.Max(1, Math.Round(_barW * 0.7)); if (bwPlain > 2 && bwPlain % 2 == 0) bwPlain -= 1;
            var fpf = _paneFp; var bwFp = fpf is null ? 0 : FpBarWidth(); var ttFp = fpf is null ? 0 : Math.Min(1, fpf.T * 1.6);
            var bw = bwPlain;
            var startedLine = false;
            var lastMaX = int.MinValue;
            int aggX = int.MinValue; double aggUt = double.MaxValue, aggUb = double.MinValue, aggDt = double.MaxValue, aggDb = double.MinValue;
            void FlushAgg()
            {
                if (aggX != int.MinValue)
                {
                    if (aggUb > aggUt) pxl!.Fill(aggX, aggUt, 1, aggUb - aggUt, pxUp);
                    if (aggDb > aggDt) pxl!.Fill(aggX, aggDt, 1, aggDb - aggDt, pxDn);
                }
                aggUt = aggDt = double.MaxValue; aggUb = aggDb = double.MinValue;
            }
            for (var i = first; i <= last; i++)
            {
                var j = i - pd.From;
                if (j < 0 || j >= pd.D.Length) continue;
                double o, hh, ll, cl; bool upC;
                if (kind == PaneKind.Delta) { if (!pd.D[j].Has) continue; o = 0; cl = pd.D[j].Delta; hh = pd.D[j].High; ll = pd.D[j].Low; upC = cl >= 0; }
                else { if (!pd.C[j].Has) continue; o = pd.C[j].Open; cl = pd.C[j].Close; hh = pd.C[j].High; ll = pd.C[j].Low; upC = cl >= o; }
                var cx = Math.Floor(XCenter(i)) + 0.5;
                bw = bwPlain;
                if (fpf is not null && fpf.Has(i))
                {
                    var cxFp = Math.Floor(FpCandleCenter(i, bwFp)) + 0.5;
                    bw = Math.Round(bwPlain + (bwFp - bwPlain) * ttFp); if (bw > 2 && bw % 2 == 0) bw -= 1; bw = Math.Max(1, bw);
                    cx = Math.Floor(cx + (cxFp - cx) * ttFp) + 0.5;
                }
                if (pxl is not null && bw <= 1)
                {
                    // same knoty: kilka świec w jednej kolumnie pikseli = jeden odcinek na kierunek (wzrostowe pod spadkowymi, jak w wersji wektorowej)
                    var cxi = (int)(cx - 0.5);
                    if (cxi != aggX) FlushAgg();
                    aggX = cxi;
                    var t = Math.Round(Yv(hh)); var b = Math.Max(t + 1, Math.Round(Yv(ll) + 1));
                    if (upC) { aggUt = Math.Min(aggUt, t); aggUb = Math.Max(aggUb, b); } else { aggDt = Math.Min(aggDt, t); aggDb = Math.Max(aggDb, b); }
                }
                else if (pxl is not null)
                {
                    var col = upC ? pxUp : pxDn;
                    var wt = Math.Round(Yv(hh)); pxl.Fill(cx - 0.5, wt, 1, Math.Max(1, Math.Round(Yv(ll) + 1) - wt), col);
                    if (bw > 1 && _barW >= 2)
                    {
                        var yo1 = Yv(o); var yc1 = Yv(cl);
                        var top1 = Math.Floor(Math.Min(yo1, yc1)); var bot1 = Math.Max(Math.Floor(Math.Max(yo1, yc1)), top1 + 1);
                        pxl.Fill(Math.Floor(cx - bw / 2 + 0.5), top1, bw, bot1 - top1, col);
                    }
                }
                else
                {
                var wctx = upC ? wu : wd;
                wctx.BeginFigure(new Point(cx, Yv(hh)), false, false);
                wctx.LineTo(new Point(cx, Yv(ll) + 1), true, false);
                }
                if (pxl is null && bw > 1 && _barW >= 2)
                {
                    var yo = Yv(o); var yc = Yv(cl);
                    var top = Math.Floor(Math.Min(yo, yc)); var bot = Math.Max(Math.Floor(Math.Max(yo, yc)), top + 1);
                    var left = Math.Floor(cx - bw / 2 + 0.5);
                    var bctx = upC ? bu : bd;
                    bctx.BeginFigure(new Point(left, top), true, true);
                    bctx.LineTo(new Point(left + bw, top), false, false);
                    bctx.LineTo(new Point(left + bw, bot), false, false);
                    bctx.LineTo(new Point(left, bot), false, false);
                }
                if (kind == PaneKind.Cvd && pd.Ma.Length > 0 && !double.IsNaN(pd.Ma[j]) && (int)cx != lastMaX)   // oddalenie: jeden punkt MA na kolumnę pikseli
                {
                    lastMaX = (int)cx;
                    var pt = new Point(cx, Yv(pd.Ma[j]));
                    if (!startedLine) { ln.BeginFigure(pt, false, false); startedLine = true; } else ln.LineTo(pt, true, false);
                }
            }
            if (pxl is not null) FlushAgg();
        }
        wickUp.Freeze(); wickDn.Freeze(); bodyUp.Freeze(); bodyDn.Freeze(); line.Freeze();
        var sl = sl0;
        pxl?.Draw(dc);
        dc.DrawGeometry(null, IndPen(sl + ".up", "AccentBrush"), wickUp); dc.DrawGeometry(null, IndPen(sl + ".down", "DownBrush"), wickDn);
        dc.DrawGeometry(IndBrush(sl + ".up", "AccentBrush"), null, bodyUp); dc.DrawGeometry(IndBrush(sl + ".down", "DownBrush"), null, bodyDn);
        if (kind == PaneKind.Cvd && _ind!.CvdMa) dc.DrawGeometry(null, IndPen("cvd.ma", "VaBrush", 1.2, 0.85), line);
        dc.Pop();

        // etykiety osi: góra, dół i zero
        void Label(double v, double yy)
        {
            if (yy < y0 + 6 || yy > y0 + h - 6) return;
            var t = Txt(Num(v), 10.5, _muted);
            dc.DrawText(t, new Point(pw + 8, yy - t.Height / 2));
        }
        Label(hi - pad, Yv(hi - pad)); Label(lo + pad, Yv(lo + pad));
        if (0 > lo + pad && 0 < hi - pad) Label(0, Yv(0));
    }

    private void DrawPaneCrosshair(DrawingContext dc, double pw, Point m, int k)
    {
        if (k < 0 || k >= ActivePanes().Count) return;
        var (y0, h) = _paneGeo[k]; var (lo, hi) = _paneRange[k];
        var y = Math.Floor(m.Y) + 0.5;
        dc.DrawLine(_crossPen, new Point(0, y), new Point(pw, y));
        if (hi <= lo) return;
        var v = lo + (y0 + h - m.Y) / h * (hi - lo);
        var t = Txt(ActivePanes()[k].Kind == PaneKind.Custom ? CustomNum(v, hi - lo) : Num(v), 11, _text);
        dc.DrawRectangle(_label, null, new Rect(pw + 1, y - 9, AxisW - 1, 18));
        dc.DrawText(t, new Point(pw + 8, y - t.Height / 2));
    }

    /// <summary>Wartości świecy <paramref name="idx"/> w nagłówkach podokien (pod kursorem albo ostatnia).</summary>
    private void DrawPaneLegends(DrawingContext dc, double pw, int idx)
    {
        var panes = ActivePanes();
        if (panes.Count == 0 || _ind!.LegendCollapsed) return;
        for (var k = 0; k < panes.Count; k++)
        {
            var (y0, h) = _paneGeo[k];
            if (h < 14) continue;
            var kind = panes[k].Kind;
            var def = IndicatorRegistry.Find(panes[k].Id)!;
            if (kind == PaneKind.Custom) { DrawIndicatorRow(dc, def, 4, y0 + 2, CustomLegendValues(panes[k].Id, idx, false), _bg); continue; }
            void Values(Action<string, string, Brush> part)
            {
                if (_pd is null) return;
                var j = idx - _pd.From;
                if (j >= 0 && j < _pd.D.Length) FillLegend(kind, j, part);
                else if (j < 0) part("", "outside History (" + _ind!.History.Label + ")", _muted);
            }
            // wiersz z tłem wykresu, żeby słupki pod nim go nie zasłaniały
            DrawIndicatorRow(dc, def, 4, y0 + 2, Values, _bg);
        }
    }

    private void FillLegend(PaneKind kind, int j, Action<string, string, Brush> Part)
    {
        {
            if (kind == PaneKind.Delta)
            {
                var d = _pd!.D[j];
                if (!d.Has) { Part("", "no tick data", _muted); return; }
                Part("\u0394", Num(d.Delta), d.Delta >= 0 ? _up : _soft); Part("H", Num(d.High), _soft); Part("L", Num(d.Low), _soft);
            }
            else
            {
                var c = _pd!.C[j];
                if (!c.Has) { Part("", "no tick data", _muted); return; }
                var vb = c.Close >= c.Open ? _up : _soft;
                Part("O", Num(c.Open), vb); Part("H", Num(c.High), vb); Part("L", Num(c.Low), vb); Part("C", Num(c.Close), vb);
                if (_ind!.CvdMa && _pd!.Ma.Length > j && !double.IsNaN(_pd!.Ma[j])) Part($"MA{_ind.CvdMaPeriod}", Num(_pd!.Ma[j]), IndBrush("cvd.ma", "VaBrush", 0.85));
            }
        }
    }
}
