using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.App.Views;

/// <summary>Order bubbles: zlecenia (serie transakcji jednej strony) o rozmiarze ≥ Min size jako bańki na cenie VWAP zlecenia; pochłonięte (absorbed) z krzyżykiem, poziomy największych baniek, białe obramowanie najnowszych.</summary>
public sealed partial class CandleChart
{
    private readonly Dictionary<(string Day, long Anchor), OrderBubbles.Scan> _obScans = [];
    private readonly Dictionary<(string, byte, byte, byte, int, double), Freezable> _obCache = [];
    private long _obScannedEvicted;
    /// <summary>Pomiary/testy: ile ticków przeskanowało wykrywanie baniek od początku (nie rośnie przy samym przewijaniu w obrębie godziny).</summary>
    internal long BubbleTicksScanned => _obScannedEvicted + _obScans.Values.Sum(x => (long)x.Scanned);
    /// <summary>Liczba baniek narysowanych w ostatniej klatce (testy, zrzuty).</summary>
    internal int BubblesDrawn { get; private set; }
    /// <summary>true = widoczny zakres jest za szeroki na bańki (zbliż wykres).</summary>
    internal bool BubblesTooWide { get; private set; }

    private static readonly Brush ObWhite = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush ObShadow = Frozen(new SolidColorBrush(Color.FromArgb(200, 10, 12, 16)));
    private static readonly Brush ObLabelBack = Frozen(new SolidColorBrush(Color.FromArgb(232, 16, 18, 24)));
    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    private readonly record struct BubbleCand(OrderBubble B, double Cx, double Cy);

    private OrderBubbles.Scan BubbleScanFor(string day, long anchor, OrderBubbleSettings s, double tick, TickDay td)
    {
        var key = (day, anchor);
        if (_obScans.TryGetValue(key, out var sc) && sc.Sig == OrderBubbles.SigOf(s, tick) && ReferenceEquals(sc.Td, td)) return sc;
        if (_obScans.Count > 64) { _obScannedEvicted += _obScans.Values.Sum(x => (long)x.Scanned); _obScans.Clear(); }
        else if (sc is not null) _obScannedEvicted += sc.Scanned;
        return _obScans[key] = new OrderBubbles.Scan(td, anchor * 1_000_000L);
    }

    private static (byte R, byte G, byte B) BubbleRgb(string? hex, string def)
    {
        if (ProfileColor.TryParse(hex, out var r, out var g, out var b)) return (r, g, b);
        ProfileColor.TryParse(def, out r, out g, out b);
        return (r, g, b);
    }

    private SolidColorBrush ObSolid((byte R, byte G, byte B) c, double alpha)
    {
        var a = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        var k = ("solid", c.R, c.G, c.B, a, 0.0);
        if (_obCache.TryGetValue(k, out var f)) return (SolidColorBrush)f;
        if (_obCache.Count > 600) _obCache.Clear();
        var br = new SolidColorBrush(Color.FromArgb((byte)a, c.R, c.G, c.B)); br.Freeze();
        return (SolidColorBrush)(_obCache[k] = br);
    }

    private Pen ObPen((byte R, byte G, byte B) c, double alpha, double thickness, bool dashed = false)
    {
        var a = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        var k = (dashed ? "dash" : "pen", c.R, c.G, c.B, a, thickness);
        if (_obCache.TryGetValue(k, out var f)) return (Pen)f;
        if (_obCache.Count > 600) _obCache.Clear();
        var p = new Pen(new SolidColorBrush(Color.FromArgb((byte)a, c.R, c.G, c.B)), thickness);
        if (dashed) p.DashStyle = new DashStyle([4, 3], 0);
        p.Freeze();
        return (Pen)(_obCache[k] = p);
    }

    /// <summary>Gradient radialny: jasny w lewym górnym rogu (kind "gloss") albo poświata blednąca do przezroczystości (kind "glow").</summary>
    private RadialGradientBrush ObRadial(string kind, (byte R, byte G, byte B) c, double alpha)
    {
        var a = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        var k = (kind, c.R, c.G, c.B, a, 0.0);
        if (_obCache.TryGetValue(k, out var f)) return (RadialGradientBrush)f;
        if (_obCache.Count > 600) _obCache.Clear();
        RadialGradientBrush br;
        if (kind == "glow")
        {
            br = new RadialGradientBrush();
            br.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.55), c.R, c.G, c.B), 0.55));
            br.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        }
        else
        {
            byte Mix(byte v, double t) => (byte)Math.Round(v + (255 - v) * t);
            byte Dark(byte v, double t) => (byte)Math.Round(v * (1 - t));
            br = new RadialGradientBrush { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.5, 0.5), RadiusX = 0.62, RadiusY = 0.62 };
            br.GradientStops.Add(new GradientStop(Color.FromArgb((byte)a, Mix(c.R, 0.6), Mix(c.G, 0.6), Mix(c.B, 0.6)), 0));
            br.GradientStops.Add(new GradientStop(Color.FromArgb((byte)a, c.R, c.G, c.B), 0.55));
            br.GradientStops.Add(new GradientStop(Color.FromArgb((byte)a, Dark(c.R, 0.28), Dark(c.G, 0.28), Dark(c.B, 0.28)), 1));
        }
        br.Freeze();
        return (RadialGradientBrush)(_obCache[k] = br);
    }

    private static int BubblePriceDecimals(double tick)
    {
        var d = 0;
        while (d < 6 && Math.Abs(tick * Math.Pow(10, d) - Math.Round(tick * Math.Pow(10, d))) > 1e-9) d++;
        return d;
    }

    private void DrawOrderBubbles(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        BubblesDrawn = 0; BubblesTooWide = false;
        var s = _va?.Bubbles;
        if (s is null || !s.Enabled || _feed is null || _inst is null || !_inst.HasTradeData || _n == 0) return;
        var vt = Vt;
        if (Tk && vt is null) return;
        long visFrom = _c[first].Time, visTo = _c[last].Time + SpanSec;
        if (vt is not null)
        {
            visFrom = FloorSec(vt.OpenUs[first]);
            visTo = last + 1 < vt.Count ? CeilSec(vt.OpenUs[last + 1]) : CeilSec(vt.CloseUs[last] + 1);
        }
        var from = Math.Max(visFrom, HistBoundary(s.History));
        if (from >= visTo) return;
        if (visTo - from > PowerMaxSpanSec)
        {
            BubblesTooWide = true;
            dc.DrawText(Txt("Order bubbles: zoom in (the range is over 12 hours)", 11, _muted), new Point(10, 110));
            return;
        }
        // ticki tylko do T (replay) — nic z przyszłości; poza replayem do końca widoku plus okno absorpcji, żeby bańki przy prawej krawędzi były rozstrzygnięte
        long nowUs = long.MaxValue;
        var toUs = visTo * 1_000_000L + (s.DetectAbsorption ? (s.AbsorbSeconds + 1) * 1_000_000L : 0);
        if (_engine is not null) { nowUs = _engine.CursorUs; toUs = Math.Min(toUs, nowUs + 1); }
        var store = _feed.Store;
        var tick = _inst.TickSize;
        var fromUs = from * 1_000_000L; var visToUs = visTo * 1_000_000L;
        var all = new List<BubbleCand>();
        var maxR = s.MaxRadius + 6;
        for (var dayStart = M1BuilderFloor(from); dayStart < visTo; dayStart += 86400)
        {
            var day = ReplayEngine.UtcDay(dayStart * 1_000_000L);
            if (!store.HasDay(day)) continue;
            if (!store.TryGetTicks(day, out var td)) { store.PrefetchTicks(day); _vaPending = true; continue; }
            var anchor = Math.Max(dayStart, from / 3600 * 3600);
            var sc = BubbleScanFor(day, anchor, s, tick, td);
            OrderBubbles.Advance(sc, toUs, s, tick);
            foreach (var b in sc.Snapshot(toUs, nowUs, s))
            {
                if (b.StartUs < fromUs || b.StartUs >= visToUs || !BubbleMarker.Visible(s.ShowMode, b.State)) continue;
                var i = PowerCandleAt(vt, b.StartUs);
                if (i < 0 || i >= _n) continue;
                var cx = XCenter(i);
                if (!s.CenterOnBar)
                {
                    double frac;
                    if (vt is not null)
                    {
                        var o = vt.OpenUs[i]; var e = i + 1 < vt.Count ? vt.OpenUs[i + 1] : vt.CloseUs[i] + 1;
                        frac = e > o ? (b.StartUs - o) / (double)(e - o) : 0.5;
                    }
                    else frac = (b.StartUs / 1_000_000.0 - _c[i].Time) / Math.Max(1, SpanSec);
                    cx = XCenter(i) - _barW / 2 + Math.Clamp(frac, 0, 1) * _barW;
                }
                var cy = Y(b.AvgPrice, lo, hi, ph);
                if (cx < -maxR || cx > pw + maxR || cy < -maxR || cy > ph + maxR) continue;
                all.Add(new BubbleCand(b, cx, cy));
            }
        }
        if (all.Count == 0) return;
        BubblesDrawn = all.Count;
        long maxSize = 0;
        foreach (var c in all) if (c.B.Size > maxSize) maxSize = c.B.Size;
        all.Sort((a, b) => a.B.Size.CompareTo(b.B.Size));      // małe pierwsze, duże na wierzchu
        var glow = all.Count <= 1500;
        var buyC = BubbleRgb(s.BuyColor, OrderBubbleSettings.DefaultBuy); var sellC = BubbleRgb(s.SellColor, OrderBubbleSettings.DefaultSell);
        var op = s.Opacity / 255.0;
        var newestUs = s.NewestSeconds * 1_000_000L;

        // poziomy N największych: linia przerywana od krawędzi bańki do prawej krawędzi pola ceny (pod bańkami)
        var top = s.LineCount > 0 ? all.Skip(Math.Max(0, all.Count - s.LineCount)).ToList() : [];
        foreach (var c in top)
        {
            var r = BubbleMarker.Radius(c.B.Size, maxSize, s);
            if (c.Cx + r >= pw) continue;
            dc.DrawLine(ObPen(c.B.Buy ? buyC : sellC, 120 / 255.0, 1, dashed: true), new Point(c.Cx + r, c.Cy), new Point(pw, c.Cy));
        }

        foreach (var c in all)
        {
            var b = c.B; var col = b.Buy ? buyC : sellC;
            var r = BubbleMarker.Radius(b.Size, maxSize, s);
            var ctr = new Point(c.Cx, c.Cy);
            var absorbed = b.State == BubbleState.Absorbed;
            if (absorbed)
            {
                dc.DrawEllipse(ObSolid(col, 0.16), ObPen(col, Math.Max(op, 0.7), 2.5), ctr, r, r);
                var q = r * 0.42; var xp = ObPen((235, 235, 240), 0.88, 1.6);
                dc.DrawLine(xp, new Point(c.Cx - q, c.Cy - q), new Point(c.Cx + q, c.Cy + q));
                dc.DrawLine(xp, new Point(c.Cx - q, c.Cy + q), new Point(c.Cx + q, c.Cy - q));
            }
            else
            {
                switch (s.Style)
                {
                    case BubbleStyle.Glossy:
                        if (glow) dc.DrawEllipse(ObRadial("glow", col, op), null, ctr, r * 1.55, r * 1.55);
                        dc.DrawEllipse(ObRadial("gloss", col, op), ObPen(col, Math.Min(1, op + 0.2), 1), ctr, r, r);
                        break;
                    case BubbleStyle.Flat:
                        dc.DrawEllipse(ObSolid(col, op), ObPen((255, 255, 255), 0.45, 1), ctr, r, r);
                        break;
                    default:
                        dc.DrawEllipse(ObSolid(col, 0.2 * op), ObPen(col, Math.Max(op, 0.7), Math.Max(2.5, r * 0.16)), ctr, r, r);
                        break;
                }
            }
            var fresh = s.NewestSeconds > 0 && (b.IsOpen || (_engine is not null && nowUs - b.LastUs <= newestUs));
            if (fresh) dc.DrawEllipse(null, ObPen((255, 255, 255), 0.9, 1.5), ctr, r + 4, r + 4);
            if (!s.ShowText) continue;
            var txt = BubbleMarker.SizeText(b.Size);
            if (absorbed)
            {
                var t = Txt(txt, 10, _text);
                dc.DrawText(t, new Point(c.Cx - t.Width / 2, c.Cy + r + 3));
            }
            else if (r >= 10)
            {
                var fs = Math.Clamp(r * 0.72, 8, 13);
                var sh = Txt(txt, fs, ObShadow, true); var t = Txt(txt, fs, ObWhite, true);
                var tp = new Point(c.Cx - t.Width / 2, c.Cy - t.Height / 2);
                dc.DrawText(sh, new Point(tp.X + 1, tp.Y + 1));
                dc.DrawText(t, tp);
            }
        }

        // etykiety poziomów przy prawej krawędzi: ciemne zaokrąglone tło, obwódka w kolorze strony; nachodzące przesuwane w dół
        if (top.Count > 0)
        {
            var dec = BubblePriceDecimals(tick);
            var labels = top.OrderBy(c => c.Cy).ToList();
            double prevBottom = double.MinValue;
            foreach (var c in labels)
            {
                var b = c.B; var col = b.Buy ? buyC : sellC;
                var text = (b.Buy ? "B " : "S ") + b.Size.ToString(CultureInfo.InvariantCulture) + " @ " + b.AvgPrice.ToString("F" + dec, CultureInfo.InvariantCulture)
                           + (b.State == BubbleState.Absorbed ? "  ABSORBED" : "");
                var t = Txt(text, 10.5, ObWhite);
                double w = t.Width + 12, h = t.Height + 4;
                var y = Math.Clamp(c.Cy - h / 2, 1, Math.Max(1, ph - h - 1));
                if (y < prevBottom + 2) y = Math.Min(prevBottom + 2, Math.Max(1, ph - h - 1));
                prevBottom = y + h;
                var x = Math.Max(2, pw - w - 4);
                dc.DrawRoundedRectangle(ObLabelBack, ObPen(col, 0.9, 1), new Rect(x, y, w, h), 4, 4);
                dc.DrawText(t, new Point(x + 6, y + 2));
            }
        }
    }
}
