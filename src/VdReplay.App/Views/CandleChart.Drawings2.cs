using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;

namespace VdReplay.App.Views;

/// <summary>
/// Narzędzia rysowania fali 2 (część A): Trend (Cross line, Angled line, Price channel, Regression channel, Andrews' pitchfork, Line arrow, Elliott Wave Triangles),
/// Geometry (Triangle, Ellipse, Polygon, Arc), Other (Flag marker, Price marker, Fixed text, Note, Comment, Brush, Marker, Three drives, Triangle pattern).
/// Ten sam wzór co fala 1: rysowanie w pamięci rysunku wykresu, trafienia w pikselach ekranu (linie 5 px, uchwyty 9 px), kształty złożone (elipsa, łuk, wielokąt, pędzel)
/// sprawdzane geometrią WPF (obrys / wnętrze). Geometria czysta (równoległa, regresja, łuk przez 3 punkty, elipsa) leży w Core (<see cref="DrawingGeometry"/>).
/// </summary>
public sealed partial class CandleChart
{
    private readonly Dictionary<(Color, int, bool), Pen> _roundPen = [];
    private Pen? _hitPen;

    /// <summary>Pióro z zaokrąglonymi końcami i złączami (Brush, Marker, łamane wzorców).</summary>
    private Pen RoundPen(Brush b, int width, bool dash = false)
    {
        var c = (b as SolidColorBrush)?.Color ?? Colors.Gray;
        if (_roundPen.TryGetValue((c, width, dash), out var p)) return p;
        p = new Pen(b, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (dash) p.DashStyle = new DashStyle([4.0, 3.0], 0);
        p.Freeze();
        return _roundPen[(c, width, dash)] = p;
    }

    private static Px P(Point p) => new(p.X, p.Y);
    private static Point Q(Px p) => new(p.X, p.Y);

    private static StreamGeometry Poly(IReadOnlyList<Point> pts, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], closed, closed);
            for (var i = 1; i < pts.Count; i++) c.LineTo(pts[i], true, true);
        }
        g.Freeze();
        return g;
    }

    // ───────────────────────── kształty (rysowanie + trafienia z jednej geometrii) ─────────────────────────

    /// <summary>Geometria obrysu i wypełnienia (null = brak) kształtów złożonych; null = narzędzie rysowane odcinkami.</summary>
    private (Geometry Stroke, Geometry? Fill)? ShapeOf(DrawingObject d, IReadOnlyList<Point> pts)
    {
        switch (d.Tool)
        {
            case DrawingTools.Triangle or DrawingTools.Polygon:
            {
                var g = Poly(pts, pts.Count >= 3);
                return (g, pts.Count >= 3 ? g : null);
            }
            case DrawingTools.Ellipse when pts.Count >= 3:
            {
                var (c, rx, ry, ang) = DrawingGeometry.EllipseThrough(P(pts[0]), P(pts[1]), P(pts[2]));
                var g = new EllipseGeometry(Q(c), rx, ry) { Transform = new RotateTransform(ang, c.X, c.Y) };
                g.Freeze();
                return (g, g);
            }
            case DrawingTools.Arc when pts.Count >= 3:
            {
                if (DrawingGeometry.ArcThrough(P(pts[0]), P(pts[1]), P(pts[2])) is not { } a) return (Poly([pts[0], pts[1], pts[2]], false), null);   // współliniowe: łamana
                var end = new Point(a.Center.X + a.R * Math.Cos(a.Start + a.Sweep), a.Center.Y + a.R * Math.Sin(a.Start + a.Sweep));
                var seg = new ArcSegment(end, new Size(a.R, a.R), 0, Math.Abs(a.Sweep) > Math.PI, a.Sweep > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true);
                var open = new PathGeometry([new PathFigure(pts[0], [seg], false)]); open.Freeze();
                var closed = new PathGeometry([new PathFigure(pts[0], [seg], true) { IsFilled = true }]); closed.Freeze();   // wycinek między łukiem a cięciwą
                return (open, closed);
            }
            case DrawingTools.Brush or DrawingTools.Marker when pts.Count >= 2:
                return (Poly(pts, false), null);
            case DrawingTools.TrianglePattern when pts.Count >= 2:
                return (Poly(pts, false), pts.Count >= 4 ? Poly([pts[0], pts[2], pts[3], pts[1]], true) : null);   // wypełnienie między liniami A–C i B–D
        }
        return null;
    }

    /// <summary>Price channel: linia a–b, równoległa przez trzeci punkt i środkowa, przedłużone promieniami (lewy / prawy) do krawędzi pola.</summary>
    private static (Point A, Point B, Point C, Point D, Point M1, Point M2) ChannelOf(DrawingObject d, IReadOnlyList<Point> pts, double pw)
    {
        var a = P(pts[0]); var b = P(pts[1]);
        var (c, e) = DrawingGeometry.Parallel(a, b, P(pts[pts.Count >= 3 ? 2 : 1]));
        var s = d.Style;
        var (a1, b1) = DrawingGeometry.Extend(a, b, s.LeftRay, s.RightRay, 0, pw);
        var (c1, e1) = DrawingGeometry.Extend(c, e, s.LeftRay, s.RightRay, 0, pw);
        return (Q(a1), Q(b1), Q(c1), Q(e1), new Point((a1.X + c1.X) / 2, (a1.Y + c1.Y) / 2), new Point((b1.X + e1.X) / 2, (b1.Y + e1.Y) / 2));
    }

    /// <summary>Regression channel: świece obu końców (indeksy w danych wykresu), pierwsza świeca kanału i prosta regresji zamknięć od niej; null = brak danych.</summary>
    private (int[] Idx, int Lo, DrawingGeometry.Fit Fit)? RegFit(DrawingObject d)
    {
        if (_n == 0 || d.Points.Count < 2) return null;
        var ax = Axis;
        var i0 = Math.Clamp((int)Math.Floor(ax.Index(d.Points[0].T)), 0, _n - 1);
        var i1 = Math.Clamp((int)Math.Floor(ax.Index(d.Points[1].T)), 0, _n - 1);
        int lo = Math.Min(i0, i1), hi = Math.Max(i0, i1);
        var y = new double[hi - lo + 1];
        for (var i = lo; i <= hi; i++) y[i - lo] = _c[i].Close;
        return ([i0, i1], lo, DrawingGeometry.Regression(y));
    }

    /// <summary>Linie kanału regresji na ekranie: środek (lewy → prawy koniec, prawy promień wg stylu) i przesunięcia pasm w pikselach (górne ujemne).</summary>
    private (Point L, Point R, double Up, double Dn)? RegLines(DrawingObject d, IReadOnlyList<Point> pts, DrSpace sp)
    {
        if (RegFit(d) is not { } rf) return null;
        var (l, r) = pts[0].X <= pts[1].X ? (pts[0], pts[1]) : (pts[1], pts[0]);
        var (a, b) = DrawingGeometry.Extend(P(l), P(r), false, d.Style.RightRay, 0, sp.Pw);
        var mid = rf.Fit.At(0);
        var up = sp.Y(mid + d.Style.DevUp * rf.Fit.Sigma) - sp.Y(mid);
        var dn = sp.Y(mid - d.Style.DevDown * rf.Fit.Sigma) - sp.Y(mid);
        return (Q(a), Q(b), up, dn);
    }

    /// <summary>Andrews' pitchfork: mediana (z pierwszego punktu przez środek b–c), dwie równoległe przez b i c oraz odcinek b–c. Promień = do krawędzi pola.</summary>
    private static List<(Point, Point)> ForkOf(DrawingObject d, IReadOnlyList<Point> pts, double pw)
    {
        var a = P(pts[0]); var b = P(pts[1]); var c = P(pts[pts.Count >= 3 ? 2 : 1]);
        var (m, dir) = DrawingGeometry.PitchforkMedian(a, b, c);
        Px End(Px from) => d.Style.RightRay && DrawingGeometry.RayTo(from, dir, dir.X >= 0 ? pw : 0) is { } e ? e : from + dir;
        return [(Q(a), Q(d.Style.RightRay ? End(m) : m)), (Q(b), Q(End(b))), (Q(c), Q(End(c))), (Q(b), Q(c))];
    }

    // ───────────────────────── znaczniki ─────────────────────────

    private static Geometry FlagGeo(Point p, double s)
    {
        var top = p.Y - s * 1.6;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(p.X, top), true, true);
            c.LineTo(new Point(p.X + s * 0.95, top + s * 0.3), true, false);
            c.LineTo(new Point(p.X, top + s * 0.62), true, false);
        }
        g.Freeze();
        return g;
    }

    private Rect FlagRect(DrawingObject d, Point p) { var s = d.Style.Size; return new Rect(p.X - 3, p.Y - s * 1.6 - 1, s * 0.95 + 4, s * 1.6 + 4); }

    private Rect PriceMarkerRect(DrawingObject d, Point p, DrSpace sp, out FormattedText t)
    {
        t = Txt(DrVal(sp, d.Points[0].P), d.Style.FontSize, _onAccent, bold: true);
        return new Rect(p.X + 9, Math.Round(p.Y - t.Height / 2 - 3), t.Width + 12, t.Height + 6);
    }

    /// <summary>Note: pinezka nad punktem (główka koło, ostrze w punkcie).</summary>
    private static Geometry PinGeo(Point p, double s)
    {
        var r = s * 0.42; var cy = p.Y - s;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var ang = Math.Asin(Math.Clamp(r / (p.Y - cy), 0, 1));
            var lx = p.X - r * Math.Cos(ang); var ly = cy + r * Math.Sin(ang);
            c.BeginFigure(p, true, true);
            c.LineTo(new Point(lx, ly), true, false);
            c.ArcTo(new Point(p.X + (p.X - lx), ly), new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private Rect NoteRect(DrawingObject d, Point p)
    {
        var (w, h) = TextSize(d);
        return new Rect(p.X - w / 2, p.Y - d.Style.Size * 1.5 - h - 6, w, h);
    }

    private void DrawNoteText(DrawingContext dc, DrawingObject d, Point p)
    {
        var r = NoteRect(d, p);
        dc.DrawRoundedRectangle(_legendBack ??= Dim(_bg, 0.9), OptPen(LineBrush(d), LineKind.Solid, 1), r, 4, 4);
        DrawTextLines(dc, d, r, _text);
    }

    /// <summary>Podpis punktu wzorca (fale, A–D, napędy): nad szczytem, pod dołkiem (względem sąsiednich punktów).</summary>
    private void PointLabel(DrawingContext dc, string text, IReadOnlyList<Point> pts, int i, Brush b)
    {
        var p = pts[i];
        var nb = new List<double>(2);
        if (i > 0) nb.Add(pts[i - 1].Y);
        if (i + 1 < pts.Count) nb.Add(pts[i + 1].Y);
        var above = nb.Count == 0 || p.Y <= nb.Average();
        var t = Txt(text, 11, b, bold: true);
        var r = new Rect(p.X - t.Width / 2 - 4, above ? p.Y - t.Height - 9 : p.Y + 7, t.Width + 8, t.Height + 2);
        dc.DrawRoundedRectangle(_legendBack ??= Dim(_bg, 0.9), null, r, 3, 3);
        dc.DrawText(t, new Point(r.Left + 4, r.Top + 1));
    }

    // ───────────────────────── rysowanie ─────────────────────────

    private void DrawWave2(DrawingContext dc, DrawingObject d, List<Point> pts, DrSpace sp, Brush b, Pen pen, bool selected)
    {
        var s = d.Style; var pw = sp.Pw;
        switch (d.Tool)
        {
            case DrawingTools.CrossLine:
            {
                var x = Floor05(pts[0].X); var y = Floor05(pts[0].Y);
                dc.DrawLine(pen, new Point(0, y), new Point(pw, y));
                dc.DrawLine(pen, new Point(x, sp.Top), new Point(x, sp.Bottom));
                if (s.Text.Length > 0) { var t = Txt(s.Text, 11, b); dc.DrawText(t, new Point(x + 5, y - t.Height - 2)); }
                break;
            }
            case DrawingTools.AngledLine or DrawingTools.LineArrow when pts.Count >= 2:
            {
                var (a, c) = DrawingGeometry.Extend(P(pts[0]), P(pts[1]), false, d.Tool == DrawingTools.AngledLine && s.RightRay, 0, pw);
                dc.DrawLine(pen, Q(a), Q(c));
                if (d.Tool == DrawingTools.LineArrow) DrawArrowHead(dc, pts[0], pts[1], b, s.Width);
                else if (s.ShowLabel)
                {
                    // kąt na ekranie: pozioma kreska odniesienia i podpis w stopniach przy pierwszym punkcie
                    var ang = DrawingGeometry.AngleDeg(P(pts[0]), P(pts[1]));
                    var refLen = Math.Clamp((pts[1] - pts[0]).Length * 0.6, 24, 60) * (pts[1].X >= pts[0].X ? 1 : -1);
                    dc.DrawLine(OptPen(b, LineKind.Dot, 1), pts[0], new Point(pts[0].X + refLen, pts[0].Y));
                    var t = Txt($"{ang:0.0}°", 11, b, bold: true);
                    var tp = new Point(pts[0].X + (refLen > 0 ? 8 : -t.Width - 8), pts[0].Y + (ang >= 0 ? 4 : -t.Height - 4));
                    dc.DrawRoundedRectangle(_legendBack ??= Dim(_bg, 0.9), null, new Rect(tp.X - 4, tp.Y - 1, t.Width + 8, t.Height + 2), 3, 3);
                    dc.DrawText(t, tp);
                }
                if (s.Text.Length > 0) { var t = Txt(s.Text, 11, b); dc.DrawText(t, new Point((pts[0].X + pts[1].X) / 2 - t.Width / 2, (pts[0].Y + pts[1].Y) / 2 - t.Height - 4)); }
                break;
            }
            case DrawingTools.PriceChannel when pts.Count >= 2:
            {
                var ch = ChannelOf(d, pts, pw);
                if (s.Fill) dc.DrawGeometry(FillBrush(d), null, Poly([ch.A, ch.B, ch.D, ch.C], true));
                dc.DrawLine(pen, ch.A, ch.B);
                dc.DrawLine(pen, ch.C, ch.D);
                if (s.MiddleLine) dc.DrawLine(OptPen(b, LineKind.DashDot, 1), ch.M1, ch.M2);
                break;
            }
            case DrawingTools.Regression when pts.Count >= 2:
            {
                if (RegLines(d, pts, sp) is not { } rl) break;
                Point Sh(Point p, double dy) => new(p.X, p.Y + dy);
                if (s.Fill)
                {
                    dc.DrawGeometry(FillBrush(d), null, Poly([Sh(rl.L, rl.Up), Sh(rl.R, rl.Up), rl.R, rl.L], true));
                    dc.DrawGeometry(FillOf(Res("ImbSellBrush"), s.FillOpacity), null, Poly([rl.L, rl.R, Sh(rl.R, rl.Dn), Sh(rl.L, rl.Dn)], true));
                }
                dc.DrawLine(pen, rl.L, rl.R);
                var bp = OptPen(b, LineKind.Solid, 1);
                if (s.DevUp > 0) dc.DrawLine(bp, Sh(rl.L, rl.Up), Sh(rl.R, rl.Up));
                if (s.DevDown > 0) dc.DrawLine(OptPen(Res("ImbSellBrush"), LineKind.Solid, 1), Sh(rl.L, rl.Dn), Sh(rl.R, rl.Dn));
                break;
            }
            case DrawingTools.Pitchfork when pts.Count >= 2:
            {
                var f = ForkOf(d, pts, pw);
                dc.DrawLine(pen, f[0].Item1, f[0].Item2);
                dc.DrawLine(pen, f[1].Item1, f[1].Item2);
                dc.DrawLine(pen, f[2].Item1, f[2].Item2);
                dc.DrawLine(OptPen(b, LineKind.Dash, 1), f[3].Item1, f[3].Item2);
                break;
            }
            case DrawingTools.Elliott or DrawingTools.ThreeDrives when pts.Count >= 2:
            {
                dc.DrawGeometry(null, RoundPen(b, s.Width, s.Line != LineKind.Solid), Poly(pts, false));
                if (d.Tool == DrawingTools.ThreeDrives)
                    for (var i = 1; i + 2 < pts.Count && i <= 3; i += 2) dc.DrawLine(OptPen(b, LineKind.Dash, 1), pts[i], pts[i + 2]);   // szczyty napędów 1–2–3
                if (!s.ShowLabel) break;
                if (d.Tool == DrawingTools.Elliott) for (var i = 1; i < pts.Count; i++) PointLabel(dc, DrawingGeometry.WaveLabel(s.Labels, i - 1), pts, i, b);
                else for (var i = 1; i < pts.Count && i <= 5; i += 2) PointLabel(dc, "Drive " + (i + 1) / 2, pts, i, b);
                break;
            }
            case DrawingTools.TrianglePattern when pts.Count >= 2:
            {
                var sh = ShapeOf(d, pts)!.Value;
                if (s.Fill && sh.Fill is { } fg) dc.DrawGeometry(FillBrush(d), null, fg);
                if (pts.Count >= 3) dc.DrawLine(OptPen(b, LineKind.Dash, 1), pts[0], pts[2]);
                if (pts.Count >= 4) dc.DrawLine(OptPen(b, LineKind.Dash, 1), pts[1], pts[3]);
                dc.DrawGeometry(null, RoundPen(b, s.Width, s.Line != LineKind.Solid), sh.Stroke);
                if (s.ShowLabel) for (var i = 0; i < pts.Count; i++) PointLabel(dc, ((char)('A' + i)).ToString(), pts, i, b);
                break;
            }
            case DrawingTools.Triangle or DrawingTools.Polygon or DrawingTools.Ellipse or DrawingTools.Arc:
            {
                if (ShapeOf(d, pts) is not { } sh) break;
                if (s.Fill && sh.Fill is { } fg) dc.DrawGeometry(FillBrush(d), null, fg);
                dc.DrawGeometry(null, pen, sh.Stroke);
                break;
            }
            case DrawingTools.Brush or DrawingTools.Marker:
            {
                if (ShapeOf(d, pts) is not { } sh) break;
                var bb = d.Tool == DrawingTools.Marker ? FillOf(b, s.FillOpacity) : b;
                dc.DrawGeometry(null, RoundPen(bb, s.Width), sh.Stroke);
                if (selected) dc.DrawRectangle(null, OptPen(b, LineKind.Dash, 1), Inflated(sh.Stroke.Bounds, s.Width / 2.0 + 3));   // bez uchwytów: obrys zaznaczenia
                break;
            }
            case DrawingTools.Flag:
            {
                var p = pts[0];
                dc.DrawLine(OptPen(b, LineKind.Solid, 2), new Point(Floor05(p.X), p.Y), new Point(Floor05(p.X), p.Y - s.Size * 1.6));
                dc.DrawGeometry(b, null, FlagGeo(new Point(Floor05(p.X) + 0.5, p.Y), s.Size));
                dc.DrawEllipse(b, null, p, 2.5, 2.5);
                break;
            }
            case DrawingTools.PriceMarker:
            {
                var p = pts[0];
                var r = PriceMarkerRect(d, p, sp, out var t);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(p, true, true);
                    c.LineTo(new Point(r.Left, r.Top + 2), true, false); c.LineTo(new Point(r.Left, r.Bottom - 2), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(b, null, g);
                dc.DrawRoundedRectangle(b, null, r, 3, 3);
                dc.DrawText(t, new Point(r.Left + 6, r.Top + 3));
                dc.DrawEllipse(b, OptPen(_bg, LineKind.Solid, 1), p, 3, 3);
                break;
            }
            case DrawingTools.Note:
            {
                dc.DrawGeometry(b, null, PinGeo(pts[0], s.Size));
                dc.DrawEllipse(_bg, null, new Point(pts[0].X, pts[0].Y - s.Size), s.Size * 0.16, s.Size * 0.16);
                if (s.AlwaysShowText || selected) DrawNoteText(dc, d, pts[0]);
                break;
            }
            case DrawingTools.Comment when pts.Count >= 2:
            {
                var r = TextRect(d, pts[1]);
                dc.DrawLine(pen, pts[0], new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
                dc.DrawEllipse(b, null, pts[0], 3, 3);
                dc.DrawRoundedRectangle(s.TextBack ? _legendBack ??= Dim(_bg, 0.9) : null, pen, r, 4, 4);
                DrawTextLines(dc, d, r, _text);
                if (selected) dc.DrawRectangle(null, OptPen(b, LineKind.Dash, 1), Inflated(r, 3));   // ramka do przeciągnięcia (bez uchwytu na tekście)
                break;
            }
            default: DrawWave3(dc, d, pts, sp); break;   // fala 2B: Fibonacci, Gann, Patterns
        }
    }

    /// <summary>Line arrow: otwarty grot na końcu linii.</summary>
    private void DrawArrowHead(DrawingContext dc, Point from, Point to, Brush b, int width)
    {
        var v = to - from; var len = v.Length;
        if (len < 1) return;
        v /= len;
        var n = new Vector(-v.Y, v.X);
        var l = 12 + width * 1.5; var w = 4.5 + width;
        var pen = RoundPen(b, Math.Max(1, width));
        dc.DrawLine(pen, to, to - v * l + n * w);
        dc.DrawLine(pen, to, to - v * l - n * w);
    }

    // ───────────────────────── trafienia ─────────────────────────

    private bool Wave2Hit(DrawingObject d, List<Point> pts, Point p, DrSpace sp)
    {
        const double L = DrawingGeometry.HitLine;
        var q = P(p); var pw = sp.Pw;
        bool Seg(Point a, Point b) => DrawingGeometry.DistToSegment(q, P(a), P(b)) <= L;
        bool Chain(IReadOnlyList<Point> ps) { for (var i = 0; i + 1 < ps.Count; i++) if (Seg(ps[i], ps[i + 1])) return true; return false; }
        switch (d.Tool)
        {
            case DrawingTools.CrossLine: return Math.Abs(p.Y - pts[0].Y) <= L || Math.Abs(p.X - pts[0].X) <= L;
            case DrawingTools.AngledLine or DrawingTools.LineArrow:
            {
                var (a, b) = DrawingGeometry.Extend(P(pts[0]), P(pts[1]), false, d.Tool == DrawingTools.AngledLine && d.Style.RightRay, 0, pw);
                return Seg(Q(a), Q(b));
            }
            case DrawingTools.PriceChannel:
            {
                var ch = ChannelOf(d, pts, pw);
                if (Seg(ch.A, ch.B) || Seg(ch.C, ch.D) || (d.Style.MiddleLine && Seg(ch.M1, ch.M2))) return true;
                return d.Style.Fill && Poly([ch.A, ch.B, ch.D, ch.C], true).FillContains(p);
            }
            case DrawingTools.Regression:
            {
                if (RegLines(d, pts, sp) is not { } rl) return false;
                Point Sh(Point x, double dy) => new(x.X, x.Y + dy);
                if (Seg(rl.L, rl.R) || Seg(Sh(rl.L, rl.Up), Sh(rl.R, rl.Up)) || Seg(Sh(rl.L, rl.Dn), Sh(rl.R, rl.Dn))) return true;
                return d.Style.Fill && Poly([Sh(rl.L, rl.Up), Sh(rl.R, rl.Up), Sh(rl.R, rl.Dn), Sh(rl.L, rl.Dn)], true).FillContains(p);
            }
            case DrawingTools.Pitchfork: return ForkOf(d, pts, pw).Any(f => Seg(f.Item1, f.Item2));
            case DrawingTools.Elliott or DrawingTools.ThreeDrives: return Chain(pts);
            case DrawingTools.Triangle or DrawingTools.Polygon or DrawingTools.Ellipse or DrawingTools.Arc or DrawingTools.TrianglePattern or DrawingTools.Brush or DrawingTools.Marker:
            {
                if (ShapeOf(d, pts) is not { } sh) return false;
                var w = d.Tool is DrawingTools.Brush or DrawingTools.Marker ? d.Style.Width : 0;
                var hp = w > 2 * L ? new Pen(Brushes.Black, w) : _hitPen ??= HitPenOf();
                return sh.Stroke.StrokeContains(hp, p) || (d.Style.Fill && sh.Fill is { } f && f.FillContains(p));
            }
            case DrawingTools.Flag: return FlagRect(d, pts[0]).Contains(p);
            case DrawingTools.PriceMarker: { var r = PriceMarkerRect(d, pts[0], sp, out _); r.Union(pts[0]); return Inflated(r, 2).Contains(p); }
            case DrawingTools.Note:
                return Inflated(PinGeo(pts[0], d.Style.Size).Bounds, 3).Contains(p) || ((d.Style.AlwaysShowText || _sel.Contains(d.Id)) && NoteRect(d, pts[0]).Contains(p));
            case DrawingTools.Comment: return pts.Count >= 2 && (TextRect(d, pts[1]).Contains(p) || Seg(pts[0], pts[1]));
        }
        return Wave3Hit(d, pts, p, sp) ?? false;
    }

    private static Pen HitPenOf() { var p = new Pen(Brushes.Black, 2 * DrawingGeometry.HitLine); p.Freeze(); return p; }

    /// <summary>Obrys zaznaczonego obiektu fali 2 (pasek obiektu nad nim); null = suma punktów i uchwytów wystarcza.</summary>
    private Rect? Wave2Bounds(DrawingObject d, List<Point> pts, DrSpace sp)
    {
        switch (d.Tool)
        {
            case DrawingTools.Ellipse or DrawingTools.Arc or DrawingTools.Brush or DrawingTools.Marker when ShapeOf(d, pts) is { } sh:
                return Inflated(sh.Stroke.Bounds, d.Tool is DrawingTools.Brush or DrawingTools.Marker ? d.Style.Width / 2.0 : 0);
            case DrawingTools.Flag: return FlagRect(d, pts[0]);
            case DrawingTools.PriceMarker: { var r = PriceMarkerRect(d, pts[0], sp, out _); r.Union(pts[0]); return r; }
            case DrawingTools.Note: { var r = PinGeo(pts[0], d.Style.Size).Bounds; r.Union(NoteRect(d, pts[0])); return r; }
            case DrawingTools.Comment when pts.Count >= 2: { var r = TextRect(d, pts[1]); r.Union(pts[0]); return r; }
            case DrawingTools.Regression when RegLines(d, pts, sp) is { } rl:
            {
                var r = new Rect(rl.L, rl.R);
                r.Union(new Point(rl.L.X, rl.L.Y + rl.Up)); r.Union(new Point(rl.R.X, rl.R.Y + rl.Dn));
                r.Union(new Point(rl.R.X, rl.R.Y + rl.Up)); r.Union(new Point(rl.L.X, rl.L.Y + rl.Dn));
                return r;
            }
        }
        return Wave3Bounds(d, pts, sp);
    }
}
