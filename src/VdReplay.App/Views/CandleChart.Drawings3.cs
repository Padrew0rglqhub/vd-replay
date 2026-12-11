using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.Drawing;

namespace VdReplay.App.Views;

/// <summary>
/// Narzędzia rysowania fali 2 (część B): Fibonacci (price expansion / extension, arc, ellipse, spiral, fans, phi-channel, time expansion / extension, time zone),
/// Gann (line, fan, grid, box) i Patterns (Head&amp;Shoulders, ABC, Gartley). Każde narzędzie buduje jedną „figurę” (<see cref="Fig"/>: odcinki, krzywe, wypełnienia,
/// podpisy) w pikselach ekranu — z niej idzie rysowanie i trafienia (linie 5 px, wnętrze wypełnień), więc nie rozjeżdżają się. Rachunek poziomów leży w Core
/// (<see cref="DrawingGeometry"/>).
/// </summary>
public sealed partial class CandleChart
{
    /// <summary>Figura narzędzia fali 2B na ekranie: odcinki, krzywe (łuki, elipsy, spirala), wypełnienia i podpisy (podpis: punkt + wyrównanie: 0 = od punktu, 0,5 = środek, 1 = do punktu).</summary>
    private sealed class Fig
    {
        public readonly List<(Point A, Point B, Brush Br, LineKind K, int W)> Lines = [];
        public readonly List<(Geometry G, Brush Br, LineKind K, int W)> Curves = [];
        public readonly List<(Geometry G, Brush Br)> Fills = [];
        public readonly List<(string T, Point At, Brush Br, double Ax, double Ay)> Labels = [];
        /// <summary>Podpisy punktów wzorca (indeks punktu, tekst) — rysowane jak w Elliott / Three drives.</summary>
        public readonly List<(int I, string T)> PointLabels = [];
    }

    private const double RayLen = 6000;   // „promień” Gann: długi odcinek, przycina go pas okna

    private Brush LevelBrush(FibLevel l, Brush b) => l.Color is { } c ? OptBrush(c, "VaPick06Brush") : b;

    private static string Pct(double v) => v.ToString("0.###", Inv) + "%";

    private string? FibText(DrawingStyle s, double pct, double price, DrSpace sp) => s.LabelMode switch
    {
        FibLabelMode.Percent => Pct(pct),
        FibLabelMode.Price => DrVal(sp, price),
        FibLabelMode.PriceAndPercent => $"{Pct(pct)} ({DrVal(sp, price)})",
        _ => null,
    };

    private static bool IsWave3(string tool) => tool is DrawingTools.FibExpansion or DrawingTools.FibExtension or DrawingTools.FibArc or DrawingTools.FibEllipse
        or DrawingTools.FibSpiral or DrawingTools.FibFans or DrawingTools.FibPhi or DrawingTools.FibTimeExpansion or DrawingTools.FibTimeExtension or DrawingTools.FibTimeZone
        or DrawingTools.GannLine or DrawingTools.GannFan or DrawingTools.GannGrid or DrawingTools.GannBox
        or DrawingTools.HeadShoulders or DrawingTools.Abc or DrawingTools.Gartley or DrawingTools.MinotauroUp or DrawingTools.MinotauroDown;

    /// <summary>Figura narzędzia fali 2B (null = to nie narzędzie fali 2B albo za mało punktów).</summary>
    private Fig? FigOf(DrawingObject d, List<Point> pts, DrSpace sp)
    {
        if (!IsWave3(d.Tool) || pts.Count == 0) return null;
        var s = d.Style; var b = LineBrush(d); var pw = sp.Pw;
        var f = new Fig();
        var on = (s.Levels ?? []).Where(l => l.On).ToList();
        void Main(Point a, Point c) => f.Lines.Add((a, c, b, s.Line, s.Width));
        void Trend(params Point[] ps) { if (!s.ShowTrendLine) return; for (var i = 0; i + 1 < ps.Length; i++) f.Lines.Add((ps[i], ps[i + 1], b, LineKind.Dash, 1)); }
        void Chain() { for (var i = 0; i + 1 < pts.Count; i++) Main(pts[i], pts[i + 1]); }

        switch (d.Tool)
        {
            // ───── Fibonacci: poziomy cenowe (poziome linie) ─────
            case DrawingTools.FibExpansion or DrawingTools.FibExtension:
            {
                var ext = d.Tool == DrawingTools.FibExtension;
                if (pts.Count < (ext ? 3 : 2)) return null;
                // linie od ostatniego punktu w prawo na długość pierwszego ruchu (min. 40 px); promienie do krawędzi
                var from = pts[^1].X; var len = Math.Max(40, Math.Abs(pts[1].X - pts[0].X));
                var l = s.LeftRay ? 0 : from; var r = s.RightRay ? pw : from + len;
                var lv = on.Select(x => (L: x, P: ext ? DrawingGeometry.FibExtensionPrice(d.Points[0].P, d.Points[1].P, d.Points[2].P, x.Value, s.Reverse)
                    : DrawingGeometry.FibExpansionPrice(d.Points[0].P, d.Points[1].P, x.Value, s.Reverse))).OrderBy(x => x.P).ToList();
                if (s.FillLevels)
                    for (var i = 0; i + 1 < lv.Count; i++)
                    {
                        double y0 = sp.Y(lv[i].P), y1 = sp.Y(lv[i + 1].P);
                        f.Fills.Add((new RectangleGeometry(new Rect(l, Math.Min(y0, y1), Math.Max(0, r - l), Math.Abs(y1 - y0))), FillOf(LevelBrush(lv[i + 1].L, b), s.FillOpacity)));
                    }
                foreach (var (lev, price) in lv)
                {
                    var y = Floor05(sp.Y(price)); var lb = LevelBrush(lev, b);
                    f.Lines.Add((new Point(l, y), new Point(r, y), lb, s.Line, s.Width));
                    if (FibText(s, lev.Value, price, sp) is { } t) f.Labels.Add((t, new Point(Math.Max(4, l + 4), y - 1), lb, 0, 1));
                }
                Trend([.. pts]);
                break;
            }
            // ───── Minotauro Move Up / Down: retracement z punktów 1–2, pudełka extension w czasie między punktami 3 i 4 ─────
            case DrawingTools.MinotauroUp or DrawingTools.MinotauroDown when pts.Count >= 2:
            {
                var down = d.Tool == DrawingTools.MinotauroDown;
                double p0 = d.Points[0].P, p1 = d.Points[1].P;
                double x0 = Math.Min(pts[0].X, pts[1].X), x1 = Math.Max(pts[0].X, pts[1].X);
                var l = s.LeftRay ? 0 : x0; var r = s.RightRay ? pw : x1;
                var lineEnd = DrawingGeometry.MinotauroLineEnd(pts[0].X, pts[1].X, pw);
                var hasBox = pts.Count >= 4;
                double bx0 = hasBox ? Math.Min(pts[2].X, pts[3].X) : 0, bx1 = hasBox ? Math.Max(pts[2].X, pts[3].X) : 0;
                var y1 = Floor05(pts[1].Y);
                var lastLabelY = double.NaN;
                foreach (var lev in s.Levels ?? [])
                {
                    var price = DrawingGeometry.MinotauroPrice(p0, p1, lev.Value, down);
                    var y = Floor05(sp.Y(price));
                    var lb = LevelBrush(lev, b);
                    if (lev.On)   // wzorzec: widoczność poziomu = ShowBaseLevel; pudełko i linia extension rysują się niezależnie od niej
                    {
                        f.Lines.Add((new Point(l, y), new Point(r, y), lb, s.Line, s.Width));
                        if (FibText(s, lev.Value, price, sp) is { } t && !(Math.Abs(y - lastLabelY) < 12))   // poziomy bliżej niż wysokość tekstu: podpis tylko pierwszego
                        {
                            f.Labels.Add((t, new Point(Math.Max(4, l + 4), y - 1), lb, 0, 1));
                            lastLabelY = y;
                        }
                    }
                    if (lev.ExtLevel == 0 || !(lev.ExtBox || lev.ExtLine) || !hasBox) continue;
                    var ec = lev.ExtColor is { } c ? OptBrush(c, "MinotauroExtBrush") : Res("MinotauroExtBrush");
                    var eprice = DrawingGeometry.MinotauroPrice(p0, p1, lev.ExtLevel, down);
                    var ey = Floor05(sp.Y(eprice));
                    if (lev.ExtBox && bx1 - bx0 >= 1)
                    {
                        double top = Math.Min(y, ey), bot = Math.Max(y, ey);
                        if (s.Fill) f.Fills.Add((new RectangleGeometry(new Rect(bx0, top, bx1 - bx0, bot - top)), FillOf(s.FillColor is { } fc ? OptBrush(fc, "MinotauroExtBrush") : ec, s.FillOpacity)));
                        f.Lines.Add((new Point(bx0, top), new Point(bx1, top), ec, LineKind.Solid, 1));
                        f.Lines.Add((new Point(bx1, top), new Point(bx1, bot), ec, LineKind.Solid, 1));
                        f.Lines.Add((new Point(bx1, bot), new Point(bx0, bot), ec, LineKind.Solid, 1));
                        f.Lines.Add((new Point(bx0, bot), new Point(bx0, top), ec, LineKind.Solid, 1));
                        if (!string.IsNullOrEmpty(lev.ExtLabel)) f.Labels.Add((lev.ExtLabel, new Point(bx1, bot + 2), ec, 1, 0));
                    }
                    if (lev.ExtLine)
                    {
                        var from = Math.Min(x0, bx0);
                        if (lineEnd > from) f.Lines.Add((new Point(from, ey), new Point(lineEnd, ey), ec, LineKind.Solid, 1));
                        if (FibText(s, lev.ExtLevel, eprice, sp) is { } t) f.Labels.Add((t, new Point(from - 6, ey), ec, 1, 0.5));
                    }
                }
                if (hasBox && _sel.Contains(d.Id)) f.Lines.Add((new Point(pts[2].X, y1), new Point(pts[3].X, y1), b, LineKind.Dot, 1));   // zaznaczony: odcinek punktów 3–4
                Trend(pts[0], pts[1]);
                break;
            }
            // ───── Fibonacci arc: półokręgi o środku w P1, promień = poziom × długość P0–P1 (po stronie P0) ─────
            case DrawingTools.FibArc when pts.Count >= 2:
            {
                var c = pts[1]; var R = (pts[1] - pts[0]).Length;
                var up = pts[0].Y <= pts[1].Y;   // P0 nad P1 → łuki nad środkiem
                foreach (var lev in on)
                {
                    var r = R * lev.Value / 100; if (r < 1) continue;
                    var lb = LevelBrush(lev, b);
                    Geometry g;
                    if (s.FullArc) g = new EllipseGeometry(c, r, r);
                    else
                    {
                        var seg = new ArcSegment(new Point(c.X + r, c.Y), new Size(r, r), 0, false, up ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true);
                        g = new PathGeometry([new PathFigure(new Point(c.X - r, c.Y), [seg], false)]);
                    }
                    g.Freeze();
                    f.Curves.Add((g, lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None) f.Labels.Add((Pct(lev.Value), new Point(c.X, up ? c.Y - r - 2 : c.Y + r + 2), lb, 0.5, up ? 1 : 0));
                }
                Trend(pts[0], pts[1]);
                break;
            }
            // ───── Fibonacci ellipse: elipsy wpisane w prostokąt P0–P1, przeskalowane wokół środka ─────
            case DrawingTools.FibEllipse when pts.Count >= 2:
            {
                var c = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
                double hx = Math.Abs(pts[1].X - pts[0].X) / 2, hy = Math.Abs(pts[1].Y - pts[0].Y) / 2;
                foreach (var lev in on)
                {
                    double rx = Math.Max(1, hx * lev.Value / 100), ry = Math.Max(1, hy * lev.Value / 100);
                    var g = new EllipseGeometry(c, rx, ry); g.Freeze();
                    var lb = LevelBrush(lev, b);
                    f.Curves.Add((g, lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None) f.Labels.Add((Pct(lev.Value), new Point(c.X, c.Y - ry - 2), lb, 0.5, 1));
                }
                Trend(pts[0], pts[1]);
                break;
            }
            // ───── Fibonacci spiral: złota spirala, środek P0, przez P1 ─────
            case DrawingTools.FibSpiral when pts.Count >= 2:
            {
                var sp0 = DrawingGeometry.Spiral(P(pts[0]), P(pts[1]), s.Reverse, 2 * (pw + sp.Band.H));
                if (sp0.Count >= 2) f.Curves.Add((Poly([.. sp0.Select(Q)], false), b, s.Line, s.Width));
                Trend(pts[0], pts[1]);
                break;
            }
            // ───── Fibonacci fans: promienie z P0 przez poziomy zniesienia na pionie P1 ─────
            case DrawingTools.FibFans when pts.Count >= 2:
            {
                if (Math.Abs(pts[1].X - pts[0].X) < 1) break;
                foreach (var lev in on)
                {
                    var y = pts[1].Y + (pts[0].Y - pts[1].Y) * lev.Value / 100;
                    var (a, e) = DrawingGeometry.Extend(P(pts[0]), new Px(pts[1].X, y), false, true, 0, pw);
                    var lb = LevelBrush(lev, b);
                    f.Lines.Add((Q(a), Q(e), lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None) f.Labels.Add((Pct(lev.Value), new Point(pts[1].X + (pts[1].X >= pts[0].X ? 4 : -4), y - 1), lb, pts[1].X >= pts[0].X ? 0 : 1, 1));
                }
                if (s.ShowTrendLine) f.Lines.Add((pts[0], pts[1], b, LineKind.Dash, 1));
                f.Lines.Add((new Point(pts[1].X, pts[0].Y), pts[1], b, LineKind.Dot, 1));   // pion P1 (na nim leżą poziomy)
                break;
            }
            // ───── Fibonacci phi-channel: równoległe do P0–P1 co (szerokość z P2) × poziom ─────
            case DrawingTools.FibPhi when pts.Count >= 2:
            {
                var a = P(pts[0]); var c = P(pts[1]);
                var (pa, _) = DrawingGeometry.Parallel(a, c, P(pts[pts.Count >= 3 ? 2 : 1]));
                var off = pa - a;
                foreach (var lev in on)
                {
                    var o = new Px(off.X * lev.Value, off.Y * lev.Value);
                    var (l0, l1) = DrawingGeometry.Extend(a + o, c + o, s.LeftRay, s.RightRay, 0, pw);
                    var lb = LevelBrush(lev, b);
                    f.Lines.Add((Q(l0), Q(l1), lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None)
                    {
                        var left = l0.X <= l1.X ? l0 : l1;
                        f.Labels.Add((lev.Value.ToString("0.##", Inv), new Point(Math.Max(4, left.X + 4), left.Y - 1), lb, 0, 1));
                    }
                }
                break;
            }
            // ───── Fibonacci time expansion / extension / time zone: pionowe linie w czasie ─────
            case DrawingTools.FibTimeExpansion or DrawingTools.FibTimeExtension:
            {
                var ext = d.Tool == DrawingTools.FibTimeExtension;
                if (pts.Count < (ext ? 3 : 2)) return null;
                var from = ext ? pts[2].X : pts[1].X;
                foreach (var lev in on)
                {
                    var x = Floor05(DrawingGeometry.FibTime(pts[0].X, pts[1].X, from, lev.Value));
                    var lb = LevelBrush(lev, b);
                    f.Lines.Add((new Point(x, sp.Top), new Point(x, sp.Bottom), lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None) f.Labels.Add((Pct(lev.Value), new Point(x + 4, sp.Bottom - 4), lb, 0, 1));
                }
                Trend([.. pts]);
                break;
            }
            case DrawingTools.FibTimeZone:
            {
                var x0 = pts[0].X;
                var maxN = (int)Math.Clamp(Math.Ceiling((pw - x0) / Math.Max(0.5, _barW)), 0, 100_000);
                foreach (var n in DrawingGeometry.FibNumbers(maxN))
                {
                    var x = Floor05(x0 + n * _barW);
                    f.Lines.Add((new Point(x, sp.Top), new Point(x, sp.Bottom), b, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None) f.Labels.Add((n.ToString(Inv), new Point(x + 4, sp.Top + 4), b, 0, 0));
                }
                break;
            }
            // ───── Gann ─────
            case DrawingTools.GannLine:
            {
                var dir = new Px(1, s.Mirrored ? 1 : -1);   // 45° na ekranie (1×1): w górę, Mirrored — w dół
                var p0 = P(pts[0]);
                f.Lines.Add((pts[0], Q(new Px(p0.X + dir.X * RayLen, p0.Y + dir.Y * RayLen)), b, s.Line, s.Width));
                if (s.ShowLabel && DrawingGeometry.RayToBox(p0, dir, 0, pw, sp.Top, sp.Bottom) is { } e)
                    f.Labels.Add(("1×1", new Point(Math.Min(e.X, pw - 4) - 4, e.Y + (s.Mirrored ? -4 : 4)), b, 1, s.Mirrored ? 1 : 0));
                break;
            }
            case DrawingTools.GannFan when pts.Count >= 2:
            {
                var p0 = P(pts[0]); var p1 = P(pts[1]);
                if ((p1 - p0).Length < 1) break;
                var rays = new List<(FibLevel L, Px End, Px Dir)>();
                foreach (var lev in on)
                {
                    var dir = DrawingGeometry.GannDir(p0, p1, lev.Value, s.Mirrored);
                    var len = dir.Length; if (len < 1e-9) continue;
                    rays.Add((lev, new Px(p0.X + dir.X / len * RayLen, p0.Y + dir.Y / len * RayLen), dir));
                }
                // kolejność kątowa (do wypełnień między sąsiednimi liniami)
                rays.Sort((x, y) => Math.Atan2(x.Dir.Y, x.Dir.X).CompareTo(Math.Atan2(y.Dir.Y, y.Dir.X)));
                if (s.FillLevels)
                    for (var i = 0; i + 1 < rays.Count; i++)
                        f.Fills.Add((Poly([pts[0], Q(rays[i].End), Q(rays[i + 1].End)], true), FillOf(LevelBrush(rays[i + 1].L, b), s.FillOpacity)));
                foreach (var (lev, end, dir) in rays)
                {
                    var lb = LevelBrush(lev, b);
                    f.Lines.Add((pts[0], Q(end), lb, s.Line, s.Width));
                    if (s.LabelMode != FibLabelMode.None && DrawingGeometry.RayToBox(p0, dir, 0, pw, sp.Top, sp.Bottom) is { } e)
                    {
                        var right = dir.X >= 0;
                        f.Labels.Add((DrawingGeometry.GannLabel(lev.Value), new Point(e.X + (right ? -4 : 4), e.Y + (dir.Y < 0 ? 4 : -4)), lb, right ? 1 : 0, dir.Y < 0 ? 0 : 1));
                    }
                }
                break;
            }
            case DrawingTools.GannGrid when pts.Count >= 2:
                foreach (var (a, e) in DrawingGeometry.GannGrid(P(pts[0]), P(pts[1]), pw, sp.Top, sp.Bottom)) f.Lines.Add((Q(a), Q(e), b, s.Line, s.Width));
                break;
            case DrawingTools.GannBox when pts.Count >= 2:
            {
                var r = new Rect(pts[0], pts[1]);
                if (s.Fill) f.Fills.Add((new RectangleGeometry(r), FillBrush(d)));
                foreach (var lev in on)
                {
                    var y = Floor05(pts[0].Y + (pts[1].Y - pts[0].Y) * lev.Value); var lb = LevelBrush(lev, b);
                    f.Lines.Add((new Point(r.Left, y), new Point(r.Right, y), lb, s.Line, s.Width));
                    if (s.ShowLabel) f.Labels.Add((lev.Value.ToString("0.###", Inv), new Point(r.Left - 4, y), lb, 1, 0.5));
                }
                foreach (var lev in (s.Levels2 ?? []).Where(l => l.On))
                {
                    var x = Floor05(pts[0].X + (pts[1].X - pts[0].X) * lev.Value); var lb = LevelBrush(lev, b);
                    f.Lines.Add((new Point(x, r.Top), new Point(x, r.Bottom), lb, s.Line, s.Width));
                    if (s.ShowLabel) f.Labels.Add((lev.Value.ToString("0.###", Inv), new Point(x, r.Top - 2), lb, 0.5, 1));
                }
                f.Lines.Add((pts[0], pts[1], b, LineKind.Dash, 1));
                f.Lines.Add((new Point(pts[0].X, pts[1].Y), new Point(pts[1].X, pts[0].Y), b, LineKind.Dash, 1));
                break;
            }
            // ───── Patterns ─────
            case DrawingTools.HeadShoulders when pts.Count >= 2:
            {
                if (s.Fill)
                    for (var i = 0; i + 2 < pts.Count && i <= 4; i += 2) f.Fills.Add((Poly([pts[i], pts[i + 1], pts[i + 2]], true), FillBrush(d)));
                Chain();
                if (pts.Count >= 5)
                {
                    // linia szyi przez dołki P2 i P4, od początku do końca formacji
                    var (n0, n1) = (P(pts[2]), P(pts[4]));
                    if (Math.Abs(n1.X - n0.X) > 1e-6)
                    {
                        var k = (n1.Y - n0.Y) / (n1.X - n0.X);
                        double xa = pts[0].X, xb = pts[^1].X;
                        f.Lines.Add((new Point(xa, n0.Y + k * (xa - n0.X)), new Point(xb, n0.Y + k * (xb - n0.X)), b, LineKind.Dash, 1));
                    }
                }
                if (s.ShowLabel) { f.PointLabels.Add((1, "LS")); f.PointLabels.Add((3, "H")); f.PointLabels.Add((5, "RS")); }
                break;
            }
            case DrawingTools.Abc when pts.Count >= 2:
            {
                Chain();
                Ratio(f, d, pts, 0, 2, 0, 1, 2, b);   // B: |AB| / |0A|
                Ratio(f, d, pts, 1, 3, 1, 2, 3, b);   // C: |BC| / |AB|
                if (s.ShowLabel) { f.PointLabels.Add((1, "A")); f.PointLabels.Add((2, "B")); f.PointLabels.Add((3, "C")); }
                break;
            }
            case DrawingTools.Gartley when pts.Count >= 2:
            {
                if (s.Fill)
                {
                    if (pts.Count >= 3) f.Fills.Add((Poly([pts[0], pts[1], pts[2]], true), FillBrush(d)));
                    if (pts.Count >= 5) f.Fills.Add((Poly([pts[2], pts[3], pts[4]], true), FillBrush(d)));
                }
                Chain();
                Ratio(f, d, pts, 0, 2, 0, 1, 2, b);   // XB: AB / XA
                Ratio(f, d, pts, 1, 3, 1, 2, 3, b);   // AC: BC / AB
                Ratio(f, d, pts, 2, 4, 2, 3, 4, b);   // BD: CD / BC
                if (pts.Count >= 5 && d.Points.Count >= 5)
                {
                    f.Lines.Add((pts[0], pts[4], b, LineKind.Dash, 1));   // XD: AD / XA
                    var r = DrawingGeometry.Ratio(d.Points[0].P, d.Points[1].P, d.Points[4].P);
                    f.Labels.Add((r.ToString("0.000", Inv), new Point((pts[0].X + pts[4].X) / 2, (pts[0].Y + pts[4].Y) / 2 - 2), b, 0.5, 1));
                }
                if (s.ShowLabel) for (var i = 0; i < pts.Count && i < 5; i++) f.PointLabels.Add((i, "XABCD"[i].ToString()));
                break;
            }
            default: return null;
        }
        return f;
    }

    /// <summary>Przerywana linia między punktami <paramref name="i"/> i <paramref name="j"/> wzorca z podpisem stosunku ruchów |p[c] − p[b]| / |p[b] − p[a]| (ceny punktów).</summary>
    private static void Ratio(Fig f, DrawingObject d, List<Point> pts, int i, int j, int a, int bb, int c, Brush b)
    {
        if (j >= pts.Count || c >= d.Points.Count) return;
        f.Lines.Add((pts[i], pts[j], b, LineKind.Dash, 1));
        var r = DrawingGeometry.Ratio(d.Points[a].P, d.Points[bb].P, d.Points[c].P);
        f.Labels.Add((r.ToString("0.000", Inv), new Point((pts[i].X + pts[j].X) / 2, (pts[i].Y + pts[j].Y) / 2 - 2), b, 0.5, 1));
    }

    private bool DrawWave3(DrawingContext dc, DrawingObject d, List<Point> pts, DrSpace sp)
    {
        if (FigOf(d, pts, sp) is not { } f) return false;
        foreach (var (g, br) in f.Fills) dc.DrawGeometry(br, null, g);
        foreach (var (a, c, br, k, w) in f.Lines) dc.DrawLine(OptPen(br, k, w), a, c);
        foreach (var (g, br, k, w) in f.Curves) dc.DrawGeometry(null, OptPen(br, k, w), g);
        foreach (var (t, at, br, ax, ay) in f.Labels)
        {
            var ft = Txt(t, 10.5, br);
            dc.DrawText(ft, new Point(at.X - ft.Width * ax, at.Y - ft.Height * ay));
        }
        foreach (var (i, t) in f.PointLabels) if (i < pts.Count) PointLabel(dc, t, pts, i, LineBrush(d));
        return true;
    }

    /// <summary>Trafienie figury fali 2B: odcinek albo krzywa w promieniu 5 px, albo wnętrze wypełnienia; null = to nie narzędzie fali 2B.</summary>
    private bool? Wave3Hit(DrawingObject d, List<Point> pts, Point p, DrSpace sp)
    {
        if (FigOf(d, pts, sp) is not { } f) return null;
        var q = P(p);
        foreach (var (a, c, _, _, _) in f.Lines) if (DrawingGeometry.DistToSegment(q, P(a), P(c)) <= DrawingGeometry.HitLine) return true;
        var hp = _hitPen ??= HitPenOf();
        foreach (var (g, _, _, _) in f.Curves) if (g.StrokeContains(hp, p)) return true;
        foreach (var (g, _) in f.Fills) if (g.FillContains(p)) return true;
        return false;
    }

    /// <summary>Obrys zaznaczonego obiektu fali 2B (pasek obiektu): punkty + krzywe w polu okna (promienie i linie czasu pomijane — sięgają krawędzi).</summary>
    private Rect? Wave3Bounds(DrawingObject d, List<Point> pts, DrSpace sp)
    {
        if (FigOf(d, pts, sp) is not { } f) return null;
        var r = new Rect(pts[0], pts[0]);
        foreach (var x in pts) r.Union(x);
        foreach (var (g, _, _, _) in f.Curves) { var gb = g.Bounds; gb.Intersect(sp.Clip); if (!gb.IsEmpty) r.Union(gb); }
        return r;
    }
}
