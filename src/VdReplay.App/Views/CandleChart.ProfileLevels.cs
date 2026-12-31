using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Profile levels: profile dnia/tygodnia/sesji/kompozyt z POC, VAH/VAL, cieniowaniem Value Area, najsilniejszymi węzłami HVN/LVN, niezakrytymi POC,
/// histogramami (w sesji albo dokowany przy prawej krawędzi) i etykietami łączonymi dla bliskich poziomów. Liczenie w <see cref="ProfileLevelsModel"/> (Core);
/// tu tylko rysunek — przewijanie i zmiany wyglądu niczego nie liczą od nowa.
/// </summary>
public sealed partial class CandleChart
{
    private ProfileLevelsModel? _plm;
    private FootprintFeed? _plmFeed;
    private LevelResult? _plr;
    private double _plPx = double.NaN;
    private readonly Dictionary<(string, byte, byte, byte, int, int, double), Freezable> _plCache = [];

    /// <summary>Liczba widoków profili narysowanych w ostatniej klatce (testy, zrzuty).</summary>
    internal int LevelViewsDrawn { get; private set; }
    /// <summary>Liczba znaczników poziomów w ostatniej klatce.</summary>
    internal int LevelMarksDrawn { get; private set; }
    /// <summary>true = brakuje jeszcze dni z archiwum (liczą się w tle).</summary>
    internal bool LevelsPending { get; private set; }
    /// <summary>Ile razy model profili liczył od początku (testy: przewijanie i wygląd nie zwiększają).</summary>
    internal int LevelComputations => _plm?.Computations ?? 0;
    internal LevelResult? LevelsResult => _plr;

    private static readonly Brush PlLabelBack = FrozenBrush(Color.FromArgb(226, 16, 19, 26));
    private static readonly Brush PlLabelBackNear = FrozenBrush(Color.FromArgb(244, 26, 30, 40));
    private static readonly Brush PlText = FrozenBrush(Color.FromRgb(220, 224, 232));
    private static readonly Brush PlDim = FrozenBrush(Color.FromRgb(130, 140, 155));
    private static readonly Brush PlSep = FrozenBrush(Color.FromRgb(110, 120, 135));
    private static Brush FrozenBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private static (byte R, byte G, byte B) PlRgb(ProfileLevelsSettings s, LevelColor c)
    {
        if (ProfileColor.TryParse(s.ColorOf(c), out var r, out var g, out var b)) return (r, g, b);
        ProfileColor.TryParse(ProfileLevelsSettings.DefaultColor(c), out r, out g, out b);
        return (r, g, b);
    }

    private static (byte R, byte G, byte B) PlLight((byte R, byte G, byte B) c, double f) =>
        ((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));

    private SolidColorBrush PlBrush((byte R, byte G, byte B) c, int alpha)
    {
        alpha = Math.Clamp(alpha, 0, 255);
        var k = ("b", c.R, c.G, c.B, alpha, 0, 0.0);
        if (_plCache.TryGetValue(k, out var f)) return (SolidColorBrush)f;
        if (_plCache.Count > 800) _plCache.Clear();
        var br = new SolidColorBrush(Color.FromArgb((byte)alpha, c.R, c.G, c.B)); br.Freeze();
        return (SolidColorBrush)(_plCache[k] = br);
    }

    /// <summary>Pen: dash 0 = ciągła, 1 = kreski, 2 = kropki, 3 = kreska-kropka.</summary>
    private Pen PlPen((byte R, byte G, byte B) c, int alpha, double w, int dash = 0)
    {
        alpha = Math.Clamp(alpha, 0, 255);
        var k = ("p", c.R, c.G, c.B, alpha, dash, w);
        if (_plCache.TryGetValue(k, out var f)) return (Pen)f;
        if (_plCache.Count > 800) _plCache.Clear();
        var p = new Pen(PlBrush(c, alpha), w);
        if (dash == 1) p.DashStyle = new DashStyle([5, 3], 0);
        else if (dash == 2) p.DashStyle = new DashStyle([1, 3], 0);
        else if (dash == 3) p.DashStyle = new DashStyle([5, 2, 1, 2], 0);
        p.Freeze();
        return (Pen)(_plCache[k] = p);
    }

    /// <summary>Pasmo Value Area: poziomy gradient od a0 (lewa krawędź) do a1 (prawa).</summary>
    private LinearGradientBrush PlFade((byte R, byte G, byte B) c, int a0, int a1)
    {
        var k = ("f", c.R, c.G, c.B, a0, a1, 0.0);
        if (_plCache.TryGetValue(k, out var f)) return (LinearGradientBrush)f;
        if (_plCache.Count > 800) _plCache.Clear();
        var br = new LinearGradientBrush(Color.FromArgb((byte)a0, c.R, c.G, c.B), Color.FromArgb((byte)a1, c.R, c.G, c.B), 0);
        br.Freeze();
        return (LinearGradientBrush)(_plCache[k] = br);
    }

    /// <summary>Ustawienia wskaźnika Profile levels, gdy jest dodany i nie jest ukryty ani wyłączony dla tego interwału (inaczej null).</summary>
    private ProfileLevelsSettings? LevelsSet => _ind is { ProfileLevels.Enabled: true } i && !IndOff(IndicatorRegistry.ProfileLevels) ? i.ProfileLevels : null;

    /// <summary>Liczy (z pamięci, jeśli nic się nie zmieniło) profile na chwilę odniesienia i zapamiętuje wynik do rysowania.</summary>
    private void PrepareProfileLevels()
    {
        _plr = null; LevelsPending = false;
        var s = LevelsSet;
        if (s is null || !s.Enabled || _feed is null || _inst is null || !_inst.HasTradeData || _n == 0) return;
        if (!ReferenceEquals(_plmFeed, _feed)) { _plm = new ProfileLevelsModel(_inst, _feed); _plmFeed = _feed; }
        _plr = _plm!.Compute(s, HistRef(), _engine);
        _plPx = _c[_n - 1].Close;
        if (_plr.Pending) { LevelsPending = true; _vaPending = true; }
    }

    /// <summary>Pod świecami: pasma Value Area i histogramy.</summary>
    private void DrawLevelsBack(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        LevelViewsDrawn = 0;
        PrepareProfileLevels();
        var s = LevelsSet;
        if (s is null || _plr is null || _inst is null) return;
        var tick = _inst.TickSize;
        if (s.ShadeVa && s.ShowVa)
            foreach (var v in _plr.Views)
            {
                if (v.Docked) continue;
                var x0 = LevelStartX(s, v.FromSec, pw);
                double y1 = Y(v.Stats.Vah, lo, hi, ph), y2 = Y(v.Stats.Val, lo, hi, ph);
                if (Math.Max(y1, y2) < 0 || Math.Min(y1, y2) > ph) continue;
                var rgb = PlRgb(s, v.Color);
                dc.DrawRectangle(PlFade(rgb, v.Live ? 28 : 44, v.Live ? 4 : 6), null, new Rect(x0, Math.Min(y1, y2), Math.Max(1, pw - x0), Math.Max(1, Math.Abs(y2 - y1))));
            }
        foreach (var v in _plr.Views)
        {
            if (!HistOn(s, v)) continue;
            DrawLevelHistogram(dc, s, v, tick, pw, ph, lo, hi);
            LevelViewsDrawn++;
        }
    }

    private static bool HistOn(ProfileLevelsSettings s, LevelView v) => v.Kind switch
    {
        LevelKind.Composite => s.HistComposite,
        LevelKind.PrevDay => s.HistPrevDay,
        LevelKind.CurDay => s.HistCurDay,
        LevelKind.PrevWeek or LevelKind.CurWeek => false,
        _ => s.HistSessions,
    };

    private double LevelStartX(ProfileLevelsSettings s, long sec, double pw)
    {
        if (s.FullWidth) return 0;
        return Math.Clamp(XOfTime(sec), 0, Math.Max(0, pw - 40));
    }

    private void DrawLevelHistogram(DrawingContext dc, ProfileLevelsSettings s, LevelView v, double tick, double pw, double ph, double lo, double hi)
    {
        var st = v.Stats;
        var n = st.Rows.Length;
        if (n == 0) return;
        double yTop = Y(st.RowTop(n - 1, tick), lo, hi, ph), yBot = Y(st.RowBottom(0, tick), lo, hi, ph);
        if (yBot < 0 || yTop > ph) return;
        double x0, maxLen; var fromRight = v.Docked;
        if (fromRight) { maxLen = Math.Min(s.CompWidthPx, pw * 0.5); x0 = pw - 2; }
        else
        {
            double xs = XOfTime(v.FromSec), xe = XOfTime(v.ToSec);
            if (xe < 0 || xs > pw) return;
            x0 = xs; maxLen = Math.Max(40, (xe - xs) * s.HistWidthPct / 100.0);
        }
        var rowPx = Math.Abs(Y(st.RowBottom(0, tick), lo, hi, ph) - Y(st.RowTop(0, tick), lo, hi, ph));
        var group = rowPx >= 2.5 ? 1 : (int)Math.Ceiling(2.5 / Math.Max(rowPx, 0.01));
        double gmax = 0;
        for (var i = 0; i < n; i += group) { double sum = 0; for (var k = i; k < Math.Min(n, i + group); k++) sum += st.Rows[k]; gmax = Math.Max(gmax, sum); }
        if (gmax <= 0) return;

        var rgb = PlRgb(s, v.Color); var op = s.HistOpacity / 100.0;
        StreamGeometry gIn = new(), gOut = new(), gPoc = new();
        using (StreamGeometryContext cIn = gIn.Open(), cOut = gOut.Open(), cPoc = gPoc.Open())
        {
            for (var i = 0; i < n; i += group)
            {
                var j = Math.Min(n, i + group);
                double sum = 0; bool hasPoc = false, inside = true;
                for (var k = i; k < j; k++) { sum += st.Rows[k]; if (k == st.PocRow) hasPoc = true; if (k < st.VaDn || k > st.VaUp) inside = false; }
                if (sum <= 0) continue;
                double y1 = Y(st.RowTop(j - 1, tick), lo, hi, ph), y2 = Y(st.RowBottom(i, tick), lo, hi, ph);
                if (y2 < 0 || y1 > ph) continue;
                var h = Math.Max(1, (y2 - y1) - (y2 - y1 >= 4 ? 1 : 0));
                var len = sum / gmax * maxLen;
                var x = fromRight ? x0 - len : x0;
                var c = hasPoc ? cPoc : inside ? cIn : cOut;
                c.BeginFigure(new Point(x, y1), true, true);
                c.LineTo(new Point(x + len, y1), false, false); c.LineTo(new Point(x + len, y1 + h), false, false); c.LineTo(new Point(x, y1 + h), false, false);
            }
        }
        gIn.Freeze(); gOut.Freeze(); gPoc.Freeze();
        dc.DrawGeometry(PlBrush(rgb, (int)(55 * op)), null, gOut);
        dc.DrawGeometry(PlBrush(rgb, (int)(150 * op)), null, gIn);
        dc.DrawGeometry(PlBrush(PlLight(rgb, 0.35), (int)(245 * op)), null, gPoc);
        dc.DrawLine(PlPen(rgb, 110, 1), new Point(x0, Math.Max(0, yTop)), new Point(x0, Math.Min(ph, yBot)));

        if (s.ShowShape && !string.IsNullOrEmpty(st.Shape))
        {
            var t = Txt((v.Docked ? v.Name : v.Tag) + "  ·  " + st.Shape, 10, PlBrush(PlLight(rgb, 0.15), 255), true);
            var w = t.Width + 12; var bx = fromRight ? x0 - w - 6 : x0 + 2; var by = Math.Max(4, yTop - t.Height - 8);
            dc.DrawRoundedRectangle(PlLabelBack, PlPen(rgb, 150, 1), new Rect(bx, by, w, t.Height + 4), 7, 7);
            dc.DrawText(t, new Point(bx + 6, by + 2));
        }
    }

    /// <summary>Nad świecami: linie poziomów, etykiety i legenda.</summary>
    private void DrawLevelsFront(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        LevelMarksDrawn = 0;
        var s = LevelsSet;
        if (s is null || _plr is null || _inst is null || _n == 0) return;
        var tick = _inst.TickSize; var px = _plPx;
        var marks = LevelMarks.Build(_plr, s, px);
        var near = s.NearTicks * tick;
        foreach (var m in marks.OrderBy(q => q.Node ? 0 : 1).ThenBy(q => q.Poc ? 1 : 0))
        {
            var y = Y(m.Price, lo, hi, ph);
            if (y < -2 || y > ph + 2) continue;
            LevelMarksDrawn++;
            var rgb = PlRgb(s, m.Color);
            var x0 = m.StartSec == 0 ? 0 : LevelStartX(s, m.StartSec, pw);
            var isNear = s.NearTicks > 0 && !double.IsNaN(px) && Math.Abs(m.Price - px) <= near;
            var w = m.Poc ? s.PocWidth : m.Naked ? 1.5 : m.Node ? 1.0 : 1.25;
            var a = m.Node ? s.NodeAlpha : s.LineAlpha;
            var dash = m.Poc ? 0 : m.Naked ? 1 : m.Kind == "HVN" ? 2 : m.Kind == "LVN" ? 3 : 1;
            if (s.Glow && (m.Poc || isNear)) dc.DrawLine(PlPen(rgb, isNear ? 70 : 38, w + (isNear ? 6 : 4)), new Point(x0, y), new Point(pw, y));
            dc.DrawLine(PlPen(isNear ? PlLight(rgb, 0.25) : rgb, isNear ? 255 : a, isNear ? w + 0.75 : w, isNear && !m.Node ? 0 : dash), new Point(x0, y), new Point(pw, y));
            if (x0 > 2 && !m.Node)
            {
                var b = PlBrush(rgb, 255);
                if (m.Naked)
                {
                    var g = new StreamGeometry();
                    using (var c = g.Open()) { c.BeginFigure(new Point(x0, y - 4), true, true); c.LineTo(new Point(x0 + 4, y), false, false); c.LineTo(new Point(x0, y + 4), false, false); c.LineTo(new Point(x0 - 4, y), false, false); }
                    g.Freeze(); dc.DrawGeometry(b, null, g);
                }
                else dc.DrawEllipse(b, null, new Point(x0, y), 2.5, 2.5);
            }
        }
        var docked = s.HistComposite && _plr.Views.Any(v => v.Docked);
        if (s.ShowLabels) DrawLevelLabels(dc, s, marks, px, tick, pw, ph, lo, hi, pw - 8 - (docked ? Math.Min(s.CompWidthPx, pw * 0.5) + 10 : 0));
        if (s.ShowLegend) DrawLevelLegend(dc, s, ph);
    }

    private void DrawLevelLabels(DrawingContext dc, ProfileLevelsSettings s, List<LevelMark> marks, double px, double tick, double pw, double ph, double lo, double hi, double right)
    {
        var visible = marks.Where(m => (!m.Node || s.NodeLabels) && Y(m.Price, lo, hi, ph) is var y && y >= -2 && y <= ph + 2).ToList();
        var groups = LevelLabels.Group(visible, s.MergeTicks, tick);
        if (groups.Count == 0) return;
        const double fs = 10, fsDim = 9, pad = 7, accent = 3;
        var h = Txt("Ag", fs, PlText).Height + 4;
        var ys = groups.Select(g => Y(g.Price, lo, hi, ph)).ToList();
        var tops = LevelLabels.Place(ys, h, 2, ph - 2);
        var dec = BubblePriceDecimals(tick);
        var near = s.NearTicks * tick;
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi]; var top = tops[gi]; var lineY = ys[gi];
            var lead = g.Marks[0]; var rgb = PlRgb(s, lead.Color);
            var isNear = s.NearTicks > 0 && !double.IsNaN(px) && Math.Abs(g.Price - px) <= near;
            var segs = new List<FormattedText>();
            for (var i = 0; i < g.Marks.Count; i++)
            {
                var m = g.Marks[i];
                if (i > 0) segs.Add(Txt("  ·  ", fs, PlSep));
                segs.Add(Txt(LevelLabels.NameOf(m), fs, PlBrush(PlLight(PlRgb(s, m.Color), m.Node ? 0.1 : 0.05), 255), !m.Node));
            }
            if (s.ShowPrices) segs.Add(Txt("   " + (Math.Round(g.Price / tick) * tick).ToString("F" + dec, CultureInfo.InvariantCulture), fs, PlText));
            if (s.ShowDistance && !double.IsNaN(px))
            {
                var d = g.Price - px;
                var arrow = Math.Abs(d) < tick / 2 ? "◆" : d > 0 ? "▲" : "▼";
                segs.Add(Txt("  " + arrow + " " + Math.Abs(d).ToString(Math.Abs(d) >= 100 ? "0" : "0.##", CultureInfo.InvariantCulture), fsDim, isNear ? PlBrush(PlLight(rgb, 0.3), 255) : PlDim));
            }
            var wTxt = segs.Sum(q => q.WidthIncludingTrailingWhitespace);
            var r = new Rect(right - wTxt - 2 * pad - accent, top, wTxt + 2 * pad + accent, h);
            if (Math.Abs(top + h / 2 - lineY) > 2)
            {
                var lp = PlPen(rgb, 120, 1);
                dc.DrawLine(lp, new Point(r.Right, lineY), new Point(r.Right + 6, lineY));
                dc.DrawLine(lp, new Point(r.Right, top + h / 2), new Point(r.Right, lineY));
            }
            dc.DrawRoundedRectangle(isNear ? PlLabelBackNear : PlLabelBack, PlPen(rgb, isNear ? 230 : 70, isNear ? 1.5 : 1), r, 4, 4);
            dc.DrawRectangle(PlBrush(rgb, 255), null, new Rect(r.X + 1, r.Y + 3, accent, r.Height - 6));
            var x = r.X + accent + pad;
            foreach (var t in segs) { dc.DrawText(t, new Point(x, r.Y + (h - t.Height) / 2)); x += t.WidthIncludingTrailingWhitespace; }
        }
    }

    /// <summary>Legenda przy dolnej krawędzi (u góry jest legenda OHLC wykresu).</summary>
    private void DrawLevelLegend(DrawingContext dc, ProfileLevelsSettings s, double ph)
    {
        var items = _plr!.Views.Select(v => (v.Name, v.Color)).ToList();
        if (s.ShowNaked && _plr.Naked.Count > 0) items.Add(("Naked POCs", LevelColor.Naked));
        if (items.Count == 0) return;
        double x = 12; var y = ph - 26;
        foreach (var (name, col) in items)
        {
            var t = Txt(name, 9, PlText);
            var r = new Rect(x, y, t.Width + 24, t.Height + 4);
            dc.DrawRoundedRectangle(PlLabelBack, null, r, r.Height / 2, r.Height / 2);
            dc.DrawEllipse(PlBrush(PlRgb(s, col), 255), null, new Point(r.X + 10, r.Y + r.Height / 2), 3.5, 3.5);
            dc.DrawText(t, new Point(r.X + 19, r.Y + 2));
            x += r.Width + 6;
            if (x > 600) break;
        }
    }
}
