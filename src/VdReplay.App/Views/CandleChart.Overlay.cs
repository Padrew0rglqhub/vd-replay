using System.Windows;
using System.Windows.Media;

namespace VdReplay.App.Views;

/// <summary>
/// Warstwa kursora nad wykresem: krzyż, etykiety ceny i czasu, legenda O/H/L/C/V, legendy podokien, dymek Big trades i podgląd rysowanego profilu.
/// Każdy element to osobny lekki <see cref="DrawingVisual"/> (małe obszary do odświeżenia), przerysowywany tylko gdy zmieni się jego własny stan.
/// Ruch myszy bez przeciągania przerysowuje wyłącznie te elementy — rysunek wykresu (świece, narzędzia VA) zostaje w pamięci.
/// </summary>
public sealed partial class CandleChart
{
    /// <summary>Geometria ostatnio narysowanego wykresu — warstwa kursora liczy z niej pozycje.</summary>
    private readonly record struct Frame(double Pw, double Ph, double Th, double Lo, double Hi, int First, int Last);
    private Frame _fr;
    private bool _frOk;

    /// <summary>Etykiety osi z ostatniego rysunku (środek w osi, prostokąt tekstu): kursor zasłania te, które leżą pod jego etykietą.</summary>
    private readonly List<(double Y, Rect R)> _gridPrice = [];
    private readonly List<(double X, Rect R)> _gridTime = [];

    private DrawingVisual _ovRemote = null!, _ovTip = null!, _ovV = null!, _ovH = null!, _ovPrice = null!, _ovTime = null!, _ovLegend = null!;
    private DrawingVisual[] _ov = [];
    private object? _kRemote, _kPub, _kTip, _kV, _kH, _kPrice, _kTime, _kLegend;

    /// <summary>Pomiar/testy: ile razy przerysowano poszczególne elementy nakładki.</summary>
    internal static int OverlayRedraws;

    private void InitOverlay()
    {
        _ovRemote = new DrawingVisual(); _ovTip = new DrawingVisual(); _ovV = new DrawingVisual(); _ovH = new DrawingVisual();
        _ovPrice = new DrawingVisual(); _ovTime = new DrawingVisual(); _ovLegend = new DrawingVisual(); _ovDraw = new DrawingVisual(); _ovTrade = new DrawingVisual();
        _ov = [_ovTrade, _ovDraw, _ovRemote, _ovTip, _ovV, _ovH, _ovPrice, _ovTime, _ovLegend];
        foreach (var v in _ov) AddVisualChild(v);
        Loaded += (_, _) => CrosshairHub.Register(this);
        Unloaded += (_, _) => CrosshairHub.Unregister(this);
    }

    protected override int VisualChildrenCount => _ov.Length;
    protected override Visual GetVisualChild(int index) => _ov[index];

    private Point? CurMouse(double pw, double ph) => _fixedFraction is { } f ? new Point(f.X * pw, f.Y * ph) : _mouse;

    /// <summary>Po ruchu kursora: jeśli zmienił się najechany znacznik Big trades, trzeba odświeżyć rysunek (podświetlenie); poza tym tylko nakładka.</summary>
    private void AfterMouseMoved()
    {
        var t = Now();
        if (PowerHoverCandidate() != _ptHovDrawn) { InvalidateVisual(); return; }
        UpdateOverlay(false);
        var d = Now() - t;
        ToolTicks[TP.Overlay] += d; ToolTicks[TP.Total] += d; ToolFrames++;
    }

    private static void Clear(DrawingVisual v) { using var dc = v.RenderOpen(); }

    private void ClearOverlay()
    {
        foreach (var v in _ov) Clear(v);
        _kRemote = _kTip = _kV = _kH = _kPrice = _kTime = _kLegend = _kDraw = null;
        _lgRows.Clear(); _lgToggle = Rect.Empty;
    }

    private void UpdateOverlay(bool full)
    {
        if (!_frOk || _n == 0) { ClearOverlay(); return; }
        var f = _fr; double pw = f.Pw, ph = f.Ph, th = f.Th, lo = f.Lo, hi = f.Hi;
        var m = CurMouse(pw, ph);
        var inPlot = m is { } q && q.X >= 0 && q.X <= pw && q.Y >= 0 && q.Y <= th;
        var mp = inPlot ? m!.Value : default;
        var inPrice = inPlot && mp.Y <= ph;
        var idxCur = inPlot ? Math.Clamp(IndexAtX(mp.X), 0, _n - 1) : -1;
        var paneIdx = -1;
        if (inPlot && !inPrice && HasPanes)
        {
            var panes = ActivePanes().Count;
            for (var k = 0; k < panes; k++) { var (y0, h) = _paneGeo[k]; if (mp.Y >= y0 && mp.Y <= y0 + h) paneIdx = k; }
        }
        var cx = inPlot ? Math.Floor(XCenter(idxCur)) + 0.5 : 0;
        var cy = inPlot ? Math.Floor(mp.Y) + 0.5 : 0;
        var hasPaneLine = inPlot && !inPrice && paneIdx >= 0;

        // rysunki: gumowa nitka tworzonego obiektu, przeciągany obiekt, tymczasowy Ruler, uchwyty pod kursorem (CandleChart.Drawings.cs)
        object k6 = _drOvVer;
        if (full || !Equals(k6, _kDraw))
        {
            _kDraw = k6; OverlayRedraws++;
            using var dc = _ovDraw.RenderOpen();
            DrawDrawingOverlay(dc, pw, ph, th, lo, hi);
        }

        // pionowa linia krzyża
        object? k0 = inPlot ? (object)(cx, th) : null;
        if (full || !Equals(k0, _kV))
        {
            _kV = k0; OverlayRedraws++;
            using var dc = _ovV.RenderOpen();
            if (inPlot) dc.DrawLine(_crossPen, new Point(cx, 0), new Point(cx, th));
        }

        // pozioma linia krzyża (cena albo wskazane podokno)
        object? k1 = inPrice || hasPaneLine ? (object)(cy, pw) : null;
        if (full || !Equals(k1, _kH))
        {
            _kH = k1; OverlayRedraws++;
            using var dc = _ovH.RenderOpen();
            if (inPrice || hasPaneLine) dc.DrawLine(_crossPen, new Point(0, cy), new Point(pw, cy));
        }

        // oś ceny: zasłonięcie etykiet pod kursorem + etykieta ceny kursora
        object? k2 = inPrice ? (object)(mp.Y, lo, hi, ph) : hasPaneLine ? (cy, paneIdx, _paneRange[paneIdx]) : null;
        if (full || !Equals(k2, _kPrice))
        {
            _kPrice = k2; OverlayRedraws++;
            using var dc = _ovPrice.RenderOpen();
            if (inPrice)
            {
                var patched = false;
                foreach (var (gy, r) in _gridPrice)
                    if (Math.Abs(gy - mp.Y) < 12) { dc.DrawRectangle(_bg, null, Inflate(r)); patched = true; }
                if (patched) DrawLastPriceTag(dc, pw, ph, lo, hi);   // zasłonięcie mogło dotknąć znacznika ostatniej ceny
                var price = lo + (ph - mp.Y) / ph * (hi - lo);
                var pt = Txt(price.ToString("N" + Decimals(hi - lo), Inv).Replace(',', ' '), 11, _text);
                dc.DrawRectangle(_label, null, new Rect(pw + 1, cy - 9, AxisW - 1, 18));
                dc.DrawText(pt, new Point(pw + 8, cy - pt.Height / 2));
            }
            else if (hasPaneLine)
            {
                var (py0, ph0) = _paneGeo[paneIdx]; var (plo, phi) = _paneRange[paneIdx];
                if (phi > plo)
                {
                    var v = plo + (py0 + ph0 - mp.Y) / ph0 * (phi - plo);
                    var t = Txt(paneIdx < ActivePanes().Count && ActivePanes()[paneIdx].Kind == PaneKind.Custom ? CustomNum(v, phi - plo) : Num(v), 11, _text);
                    dc.DrawRectangle(_label, null, new Rect(pw + 1, cy - 9, AxisW - 1, 18));
                    dc.DrawText(t, new Point(pw + 8, cy - t.Height / 2));
                }
            }
        }

        // oś czasu: zasłonięcie etykiet pod etykietą kursora + etykieta czasu świecy
        object? k3 = inPlot ? idxCur : null;
        if (full || !Equals(k3, _kTime))
        {
            _kTime = k3; OverlayRedraws++;
            using var dc = _ovTime.RenderOpen();
            if (inPlot)
            {
                var x = cx;
                foreach (var (gx, r) in _gridTime)
                    if (Math.Abs(gx - XCenter(idxCur)) < 80) dc.DrawRectangle(_bg, null, Inflate(r));
                var st = Stamp(idxCur);
                var s = VdReplay.Core.Replay.BlindDates.Format(st, _iv.IsDays ? "dd.MM.yyyy" : Tk ? "dd.MM.yyyy HH:mm:ss" : "dd.MM.yyyy HH:mm");
                var tt = Txt(s, 11, _text);
                var tw = tt.Width + 14;
                var tx = Math.Clamp(x - tw / 2, 0, pw - tw + AxisW - 1);
                dc.DrawRectangle(_label, null, new Rect(tx, th + 1, tw, TimeAxisH - 2));
                dc.DrawText(tt, new Point(tx + 7, th + 5));
            }
        }

        // wspólny celownik: ten wykres ogłasza czas świecy i cenę pod kursorem, a sam rysuje linie z innego wykresu (gdy nie ma tu myszy)
        var rawIdx = inPlot ? IndexAtX(mp.X) : -1;
        long? pubSec = inPlot && rawIdx >= 0 && rawIdx < _n ? _c[rawIdx].Time : null;
        double? pubPrice = pubSec is not null && inPrice ? lo + (ph - mp.Y) / ph * (hi - lo) : null;
        object? kp = pubSec is null ? null : (object)(pubSec, pubPrice);
        if (!Equals(kp, _kPub)) { _kPub = kp; CrossPublished = pubSec; CrosshairHub.Publish(this, _symbol, pubSec, pubPrice); }
        DrawRemote(full, inPlot);

        // legenda główna i legendy podokien: świeca pod kursorem albo ostatnia
        var idxUnder = inPlot ? idxCur : f.Last;
        object k4 = (idxUnder, _lgHover);
        if (full || !Equals(k4, _kLegend))
        {
            _kLegend = k4; OverlayRedraws++;
            var tLg = System.Diagnostics.Stopwatch.GetTimestamp();
            using var dc = _ovLegend.RenderOpen();
            _lgRows.Clear(); _lgToggle = Rect.Empty;
            if (HasPanes) DrawPaneLegends(dc, pw, idxUnder);
            DrawLegend(dc, idxUnder);
            DrawLegendTip(dc);
            ProfTicks[5] += System.Diagnostics.Stopwatch.GetTimestamp() - tLg;
        }

        // dymek najechanego znacznika Big trades i podgląd zakresu rysowanego profilu
        var hov = _ptHovDrawn;
        var preview = _drawAnchor >= 0 && _mouse is { } && _drawMode == "profile";
        object? k5 = hov >= 0 || preview ? (object)(hov, preview ? _drawAnchor : -1, preview ? Math.Clamp(IndexAtX(_mouse!.Value.X), 0, _n - 1) : -1) : null;
        if (full || !Equals(k5, _kTip))
        {
            _kTip = k5; OverlayRedraws++;
            using var dc = _ovTip.RenderOpen();
            if (k5 is not null)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw, ph)));
                if (preview)
                {
                    var i2 = Math.Clamp(IndexAtX(_mouse!.Value.X), 0, _n - 1);
                    var xa = XCenter(Math.Min(_drawAnchor, i2)) - _barW / 2; var xb = XCenter(Math.Max(_drawAnchor, i2)) + _barW / 2;
                    dc.DrawRectangle(VaBrush("VaBrush", 0.1), PreviewPen(), new Rect(xa, 0, xb - xa, ph));
                }
                if (hov >= 0 && hov < _ptHits.Count) DrawPowerTip(dc, _ptHits[hov], pw, ph);
                dc.Pop();
            }
        }
    }

    // ───────────────────────── wspólny celownik (CrosshairHub) ─────────────────────────
    private long? _rSec;
    private double? _rPrice;

    internal string Symbol => _symbol;

    /// <summary>Nowy tryb celownika: linie z innych wykresów znikają, a ten wykres ogłosi swój kursor przy następnym ruchu.</summary>
    internal void ResetCrosshair() { _kPub = null; RemoteCrosshair(null, null); }

    // zrzuty i pomiar: stan wspólnego celownika
    internal long? CrossPublished { get; private set; }
    internal double? RemoteX { get; private set; }
    internal double? RemoteY { get; private set; }
    internal long CandleTime(int i) => _c[i].Time;
    /// <summary>Mysz opuszcza wykres (jak OnMouseLeave).</summary>
    internal void SimLeave() { _mouse = null; _fixedFraction = null; UpdateOverlay(false); }

    /// <summary>Celownik z innego wykresu (null = brak): przerysowuje tylko warstwę <see cref="_ovRemote"/>.</summary>
    internal void RemoteCrosshair(long? sec, double? price)
    {
        if (sec == _rSec && price == _rPrice) return;
        _rSec = sec; _rPrice = sec is null ? null : price;
        if (!_frOk || _n == 0) return;
        var f = _fr; var m = CurMouse(f.Pw, f.Ph);
        DrawRemote(false, m is { } q && q.X >= 0 && q.X <= f.Pw && q.Y >= 0 && q.Y <= f.Th);
    }

    /// <summary>Indeks świecy zawierającej czas <paramref name="sec"/> albo -1 (przed pierwszą, po końcu ostatniej, w luce między świecami).</summary>
    internal int CandleContaining(long sec)
    {
        if (_n == 0 || sec < _c[0].Time) return -1;
        var i = LowerIndex(sec + 1) - 1;   // ostatnia świeca o czasie ≤ sec
        if (i < 0) return -1;
        if (Tk) return i;   // V/T: świeca i obejmuje czas do otwarcia następnej (za ostatnią — jej własny czas)
        return _iv.IsDays || sec < _c[i].Time + _iv.Minutes * 60L ? i : -1;
    }

    private void DrawRemote(bool full, bool mouseHere)
    {
        var f = _fr;
        var idx = !mouseHere && _rSec is { } s ? CandleContaining(s) : -1;
        var x = idx >= 0 ? Math.Floor(XCenter(idx)) + 0.5 : double.NaN;
        var showX = idx >= 0 && x >= 0 && x <= f.Pw;
        var showY = !mouseHere && _rPrice is { } p && p >= f.Lo && p <= f.Hi;
        var y = showY ? Math.Floor(Y(_rPrice!.Value, f.Lo, f.Hi, f.Ph)) + 0.5 : double.NaN;
        object? k = showX || showY ? (object)(showX ? x : -1, showY ? y : -1, f.Th, f.Pw) : null;
        if (!full && Equals(k, _kRemote)) return;
        _kRemote = k; OverlayRedraws++; CrosshairHub.RemoteRedraws++;
        RemoteX = showX ? x : null; RemoteY = showY ? y : null;
        using var dc = _ovRemote.RenderOpen();
        if (showX) dc.DrawLine(_crossPen, new Point(x, 0), new Point(x, f.Th));
        if (showY) dc.DrawLine(_crossPen, new Point(0, y), new Point(f.Pw, y));
    }

    private static Rect Inflate(Rect r) => new(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2);

    private Pen? _previewPen;
    private Pen PreviewPen()
    {
        if (_previewPen is null) { _previewPen = new Pen(VaBrush("VaBrush", 0.9), 1) { DashStyle = new DashStyle([4, 3], 0) }; _previewPen.Freeze(); }
        return _previewPen;
    }
}
