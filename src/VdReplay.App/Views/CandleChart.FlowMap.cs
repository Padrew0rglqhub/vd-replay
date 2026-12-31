using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Flow map: pasek profilu delta/wolumen przy prawej krawędzi (stała szerokość, nie rusza się z przybliżeniem), poziomy z tagami, strefy z gwiazdkami. Liczenie w <see cref="FlowMapModel"/> (Core);
/// tu tylko rysunek — przewijanie i zmiany wyglądu niczego nie liczą od nowa. Tylko wykresy czasowe.
/// </summary>
public sealed partial class CandleChart
{
    private FlowMapModel? _flm;
    private FootprintFeed? _flmFeed;
    private FlowResult? _fmr;
    private double? _flowSel;
    private int _flowAuto = 20;
    private readonly List<(Rect R, Action Click)> _flowHits = [];
    private static readonly int[] FlowSteps = [1, 2, 4, 8, 10, 20, 40, 80, 100, 200, 400, 800];

    /// <summary>Liczba znaczników poziomów narysowanych w ostatniej klatce (testy, zrzuty).</summary>
    internal int FlowLevelsDrawn { get; private set; }
    internal int FlowGroupsDrawn { get; private set; }
    internal int FlowZonesDrawn { get; private set; }
    internal bool FlowPending { get; private set; }
    internal int FlowComputations => _flm?.Computations ?? 0;
    internal FlowResult? FlowResultNow => _fmr;

    private static readonly (byte R, byte G, byte B) FlowSup = (29, 158, 117), FlowRes = (226, 75, 74), FlowIn = (224, 178, 60);

    private static (byte R, byte G, byte B) C3(int r, int g, int b) => ((byte)r, (byte)g, (byte)b);

    private static (byte R, byte G, byte B) FlowRgb(FlowColor c) => c switch
    {
        FlowColor.Day => (180, 183, 191), FlowColor.Value => (180, 156, 240), FlowColor.Cw => (150, 135, 210), FlowColor.Overnight => (70, 205, 200),
        FlowColor.Asia => (180, 120, 255), FlowColor.London => (240, 80, 80), FlowColor.Ny => (240, 195, 60), _ => (224, 178, 60),
    };

    private void PrepareFlow()
    {
        _fmr = null; FlowPending = false;
        var s = FlowSet;
        if (s is null || !s.Enabled || _feed is null || _inst is null || !_inst.HasTradeData || _n == 0 || Tk) return;
        if (!ReferenceEquals(_flmFeed, _feed)) { _flm = new FlowMapModel(_inst, _feed); _flmFeed = _feed; }
        _fmr = _flm!.Compute(s, HistRef(), _engine, _m1);
        if (_fmr.Pending || _fmr.TicksPending) { FlowPending = _fmr.Pending; _vaPending = true; }
        FlowAlerts(s, _fmr);
    }

    /// <summary>Szerokość zarezerwowana przy prawej krawędzi na pasek Flow map (0, gdy wyłączony) — domyślny widok zostawia ją pustą, żeby pasek nie zasłaniał ostatnich świec.</summary>
    private double FlowMarginPx() => FlowSet is { Enabled: true, ShowStrip: true } s && !Tk ? Math.Min(s.StripWidth, PlotW * 0.6) + 8 : 0;

    /// <summary>Ustawienia wskaźnika Flow map, gdy jest dodany i nie jest ukryty ani wyłączony dla tego interwału (inaczej null).</summary>
    private FlowMapSettings? FlowSet => _ind is { FlowMap.Enabled: true } i && !IndOff(IndicatorRegistry.FlowMap) ? i.FlowMap : null;

    /// <summary>Szerokość paska Flow map przy prawej krawędzi (0, gdy go nie ma) — etykiety innych narzędzi nie wchodzą pod pasek.</summary>
    private double FlowStripW(double pw) => FlowSet is { Enabled: true, ShowStrip: true } s && !Tk ? Math.Min(s.StripWidth, pw * 0.6) : 0;

    private double FlowX0(FlowMapSettings s, double pw) => s.ShowStrip ? pw - Math.Min(s.StripWidth, pw * 0.6) : pw;

    /// <summary>Pod świecami: pasma stref.</summary>
    private void DrawFlowBack(DrawingContext dc, double pw, double ph, double lo, double hi)
    {
        FlowZonesDrawn = 0;
        PrepareFlow();
        var s = FlowSet;
        if (s is null || _fmr is not { } r || !s.ShowZones) return;
        var x0 = FlowX0(s, pw);
        foreach (var z in r.Zones)
        {
            double yT = Y(z.Hi, lo, hi, ph), yB = Y(z.Lo, lo, hi, ph);
            if (yB < 0 || yT > ph) continue;
            var rgb = z.Side > 0 ? FlowRes : z.Side < 0 ? FlowSup : FlowIn;
            var a = z.Score >= 4 ? 52 : z.Score == 3 ? 36 : 22;
            var yTc = Math.Max(yT, 0); var yBc = Math.Min(yB, ph);
            dc.DrawRectangle(PlBrush(rgb, a), null, new Rect(0, yTc, Math.Max(1, x0), Math.Max(2, yBc - yTc)));
            var pen = PlPen(rgb, 170, z.Score >= 4 ? 2 : 1, z.Flipped ? 1 : 0);
            if (yT >= 0) dc.DrawLine(pen, new Point(0, yT), new Point(x0, yT));
            if (yB <= ph) dc.DrawLine(pen, new Point(0, yB), new Point(x0, yB));
            FlowZonesDrawn++;
        }
    }

    private int FlowCandleAt(long sec)
    {
        var i = LowerIndex(sec + 1) - 1;
        return i < 0 ? -1 : Math.Min(i, _n - 1);
    }

    private static string FlowEt(long sec) => MarketTime.ToNewYork(sec).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Nad świecami: linie poziomów, VWAP-y, otwarcia, grupy odchyleń, pasek profilu, tagi i nagłówek.</summary>
    private void DrawFlowFront(DrawingContext dc, double pw, double ph, double lo, double hi, int first, int last)
    {
        FlowLevelsDrawn = 0; FlowGroupsDrawn = 0; _flowHits.Clear(); _flowPanel = Rect.Empty;
        var s = FlowSet;
        if (s is null || _fmr is not { } r || _inst is null || _n == 0 || double.IsNaN(r.Last)) return;
        var tick = _inst.TickSize; var px = r.Last;
        var x0 = FlowX0(s, pw);
        var dec = BubblePriceDecimals(tick);
        string P(double v) => v.ToString("F" + dec, CultureInfo.InvariantCulture);

        // ── linie poziomów (od początku do paska); poziomy użytkownika: pełna szerokość, złote ──
        if (s.ShowLevels)
            foreach (var l in r.Levels)
            {
                if (l.StartSec < 0 && !l.Plan) continue;
                if (Math.Abs(l.Price - px) > s.LabRange) continue;
                var y = Y(l.Price, lo, hi, ph);
                if (y < 0 || y > ph) continue;
                var rgb = FlowRgb(l.Color);
                if (l.Plan) { dc.DrawLine(PlPen(rgb, 230, 2), new Point(0, y), new Point(x0 - 4, y)); FlowLevelsDrawn++; continue; }
                var xs = Math.Max(0, XOfTime(l.StartSec));
                if (xs >= x0) continue;
                dc.DrawLine(PlPen(rgb, 120, 1, 1), new Point(xs, y), new Point(x0 - 4, y));
                FlowLevelsDrawn++;
            }

        // ── kropki VWAP na świecach ──
        if (s.ShowVwaps && r.Vwaps.Time.Length > 0)
        {
            (byte, byte, byte)[] vc = [FlowRgb(FlowColor.Asia), FlowRgb(FlowColor.London), FlowRgb(FlowColor.Ny), (200, 203, 211)];
            int[] va = [230, 230, 240, 200];
            var span = SpanSec;
            for (var i = Math.Max(0, first); i <= Math.Min(last, _n - 1); i++)
            {
                var xm = XCenter(i);
                if (xm >= x0 || xm < 0) continue;
                for (var k = 0; k < 4; k++)
                {
                    var v = r.Vwaps.At(k, _c[i].Time, _c[i].Time + span);
                    if (double.IsNaN(v)) continue;
                    var y = Y(v, lo, hi, ph);
                    if (y < 0 || y > ph) continue;
                    dc.DrawRectangle(PlBrush(vc[k], va[k]), null, new Rect(xm - 1.5, y - 1.5, 3, 3));
                }
            }
        }

        // ── otwarcia sesji: ramka na świecy otwarcia + krótka nazwa ──
        if (s.ShowOpens && s.ShowLevels)
            foreach (var o in r.Opens)
            {
                var ci = FlowCandleAt(o.TimeSec);
                if (ci < 0) continue;
                var xm = XCenter(ci);
                if (xm < 0 || xm > x0 - 6) continue;
                var y = Y(o.Price, lo, hi, ph);
                if (y < 0 || y > ph) continue;
                var rgb = FlowRgb(o.Color);
                dc.DrawRectangle(PlBrush(rgb, 255), PlPen((20, 22, 28), 255, 1.5), new Rect(xm - 5, y - 5, 10, 10));
                var t = Txt(o.Name, 10, PlBrush(rgb, 255));
                dc.DrawRectangle(PlLabelBack, null, new Rect(xm - t.Width - 12, y - t.Height / 2, t.Width + 5, t.Height));
                dc.DrawText(t, new Point(xm - t.Width - 10, y - t.Height / 2));
            }

        // ── grupy odchyleń: linia dla uwięzionych + kropki na świecach ──
        (byte, byte, byte) buyC = (38, 166, 154), sellC = (236, 72, 84);
        var groupLook = new List<(FlowGroup G, bool Trapped, double Ym)>();
        foreach (var g in r.Groups)
        {
            var trapped = g.Trapped(px);
            var ym = Y((g.Lo + g.Hi) / 2, lo, hi, ph);
            groupLook.Add((g, trapped, ym));
            if (ym < 0 || ym > ph) continue;
            var c = g.Sign > 0 ? buyC : sellC;
            if (s.OutlierLines && trapped) dc.DrawLine(PlPen(c, 110, 1, 1), new Point(0, ym), new Point(x0 - 4, ym));
            if (!s.MarkCandles) continue;
            (byte, byte, byte) cMark = trapped ? (g.Sign > 0 ? C3(93, 202, 165) : C3(240, 149, 149)) : C3(150, 152, 160);
            var n = 0;
            foreach (var ct in g.Contrib)
            {
                n++;
                var selected = _flowSel == g.Lo;
                if (!selected && n > s.MaxContrib) continue;
                var ci = FlowCandleAt(ct.Time);
                if (ci < 0) continue;
                var xm = XCenter(ci);
                if (xm < 0 || xm > x0 - 6) continue;
                dc.DrawRectangle(PlBrush(cMark, 255), null, new Rect(xm - 3.5, ym - 3.5, 7, 7));
                if (selected) { var rw = Math.Max(16, _barW + 8); dc.DrawRectangle(null, PlPen(cMark, 255, 2), new Rect(xm - rw / 2, ym - 9, rw, 18)); }
            }
        }

        // ── znaczniki taśmy i romby flipów ──
        DrawFlowTape(dc, s, r, x0, ph, lo, hi, P);

        // ── pasek ──
        if (s.ShowStrip) DrawFlowStrip(dc, s, r, groupLook, x0, pw, ph, lo, hi, tick, px, P);

        // ── tagi poziomów w szynie na lewo od paska ──
        if (s.ShowLevels) DrawFlowTags(dc, s, r, x0, ph, lo, hi, px, P);

        // ── tagi stref przy lewej krawędzi ──
        if (s.ShowZones)
            foreach (var z in r.Zones)
            {
                double yT = Y(z.Hi, lo, hi, ph), yB = Y(z.Lo, lo, hi, ph);
                if (yB < 0 || yT > ph) continue;
                var rgb = z.Side > 0 ? FlowRes : z.Side < 0 ? FlowSup : FlowIn;
                var stars = new string('★', Math.Min(5, z.Score));
                var st = z.Holds > 0 ? $"  held x{z.Holds}" + (z.Abs > 0 ? " (abs)" : "") : "  fresh";
                var text = $"{z.Tag} {P(z.Lo)}–{P(z.Hi)}  {stars}{st}{(z.Flipped ? "  flipped" : "")}  ·  {string.Join(" · ", z.Why.Take(3))}";
                var t = Txt(text, 10, PlBrush(PlLight(rgb, 0.3), 235));
                var yTc = Math.Max(yT, 0); var yBc = Math.Min(yB, ph);
                var ty = yBc - yTc >= t.Height + 4 ? yTc + 2 : yTc - t.Height - 2;
                ty = Math.Max(34, Math.Min(ph - t.Height - 2, ty));
                var rc = new Rect(8, ty, t.Width + 10, t.Height + 1);
                dc.DrawRectangle(PlLabelBack, PlPen(rgb, 200, 1), rc);
                dc.DrawText(t, new Point(rc.X + 5, ty));
            }

        // ── miernik siły i trener planu: u góry, na lewo od paska ──
        DrawFlowPanels(dc, s, r, x0, ph, P);
    }

    private int FlowRowTicks(FlowMapSettings s, double tick, double px, double ph, double lo, double hi, double lineH)
    {
        var pxPerTick = Math.Abs(Y(px, lo, hi, ph) - Y(px + tick * 100, lo, hi, ph)) / 100;
        _flowAuto = 800;
        foreach (var st in FlowSteps) if (st * pxPerTick >= lineH + 3) { _flowAuto = st; break; }
        return s.RowTicks > 0 ? s.RowTicks : _flowAuto;
    }

    private void FlowStepRows(FlowMapSettings s, int dir)
    {
        var cur = s.RowTicks > 0 ? s.RowTicks : _flowAuto;
        var ix = Array.FindIndex(FlowSteps, v => v >= cur); if (ix < 0) ix = FlowSteps.Length - 1;
        s.RowTicks = FlowSteps[Math.Clamp(ix + dir, 0, FlowSteps.Length - 1)];
        _vaChanged?.Invoke(); InvalidateBase();
    }

    private void DrawFlowStrip(DrawingContext dc, FlowMapSettings s, FlowResult r, List<(FlowGroup G, bool Trapped, double Ym)> groups, double x0, double pw, double ph, double lo, double hi, double tick, double px, Func<double, string> P)
    {
        var W = pw - x0;
        var fs = s.FontSize;
        var lineH = Txt("0", fs, PlText).Height;
        var hdrH = lineH * 2 + 40;
        dc.DrawRectangle(FlowStripBack, null, new Rect(x0, 0, W, ph));
        dc.DrawLine(PlPen((255, 255, 255), 120, 2), new Point(x0, 0), new Point(x0, ph));
        var numTicks = FlowRowTicks(s, tick, px, ph, lo, hi, lineH);
        var shapeTicks = 800;
        var ppt = Math.Abs(Y(px, lo, hi, ph) - Y(px + tick * 100, lo, hi, ph)) / 100;
        foreach (var st in FlowSteps) if (st * ppt >= 2) { shapeTicks = st; break; }
        shapeTicks = Math.Min(shapeTicks, numTicks);

        var colD = s.ShowNumbers ? Txt("-8,888", fs, PlText).Width + 10 : 0;
        var colV = s.ShowNumbers ? Txt("88,888", fs, PlText).Width + 8 : 0;
        var barW = Math.Max(40, W - colD - colV - 12);
        double xb = x0 + 6, xD = x0 + 6 + barW + 6, xV = xD + colD;
        (byte, byte, byte) cAsk = (38, 166, 154), cBid = (236, 72, 84);

        if (r.Strip is { Levels.Length: > 0 } bar)
        {
            List<(int Key, double Vol, double Delta)> Rows(int step)
            {
                var d = new SortedDictionary<int, (double, double)>();
                foreach (var l in bar.Levels)
                {
                    var k = (int)Math.Floor((double)l.Idx / step);
                    d.TryGetValue(k, out var v); d[k] = (v.Item1 + l.Volume, v.Item2 + (l.Buy - l.Sell));
                }
                return d.Select(e => (e.Key, e.Value.Item1, e.Value.Item2)).ToList();
            }
            var shape = Rows(shapeTicks);
            var maxVol = shape.Max(x => x.Vol);
            var scale = Math.Max(20, s.BarScale) / 100.0;
            foreach (var (k, vol, dl) in shape)
            {
                double yT = Y(((k + 1) * shapeTicks - 0.5) * tick, lo, hi, ph), yB = Y((k * shapeTicks - 0.5) * tick, lo, hi, ph);
                if (yB < hdrH || yT > ph) continue;
                var h = Math.Max(1, yB - yT - (yB - yT >= 4 ? 1 : 0));
                var len = Math.Min(barW, vol / maxVol * barW * scale);
                var dlen = Math.Min(len, Math.Abs(dl) / maxVol * barW * scale);
                dc.DrawRectangle(PlBrush((140, 144, 155), 110), null, new Rect(xb, yT, Math.Max(1, len), h));
                if (dlen > 0) dc.DrawRectangle(PlBrush(dl >= 0 ? cAsk : cBid, 255), null, new Rect(xb, yT, dlen, h));
            }
            if (s.ShowNumbers)
            {
                var sep = PlPen((255, 255, 255), 45, 1);
                foreach (var (k, vol, dl) in Rows(numTicks))
                {
                    double yT = Y(((k + 1) * numTicks - 0.5) * tick, lo, hi, ph), yB = Y((k * numTicks - 0.5) * tick, lo, hi, ph);
                    if (yB < hdrH || yT > ph) continue;
                    var h = yB - yT;
                    if (h < lineH - 1) continue;
                    var ty = yT + (h - lineH) / 2;
                    dc.DrawLine(sep, new Point(xD - 4, yB), new Point(pw - 2, yB));
                    dc.DrawText(Txt(FlowLogic.Fmt(dl), fs, PlBrush(dl >= 0 ? C3(100, 220, 205) : C3(250, 125, 135), 255)), new Point(xD, ty));
                    dc.DrawText(Txt(vol.ToString("#,0", CultureInfo.InvariantCulture), fs, PlBrush((165, 168, 178), 255)), new Point(xV, ty));
                }
            }
            // VAH / POC / VAL
            if (r.PocIdx != int.MinValue)
            {
                var fsS = Math.Max(8, fs - 1);
                var cVa = PlBrush((185, 160, 245), 255); var vaPen = PlPen((180, 156, 240), 220, 1);
                double yVah = Y((r.VahIdx + 0.5) * tick, lo, hi, ph), yVal = Y((r.ValIdx - 0.5) * tick, lo, hi, ph), yPoc = Y(r.PocIdx * tick, lo, hi, ph);
                if (yVah > hdrH) { dc.DrawLine(vaPen, new Point(xb, yVah), new Point(xb + barW, yVah)); var t = Txt("VAH " + P(r.VahIdx * tick), fsS, cVa); dc.DrawText(t, new Point(xb + 2, yVah - t.Height - 1)); }
                if (yVal > hdrH) { dc.DrawLine(vaPen, new Point(xb, yVal), new Point(xb + barW, yVal)); dc.DrawText(Txt("VAL " + P(r.ValIdx * tick), fsS, cVa), new Point(xb + 2, yVal + 1)); }
                if (yPoc > hdrH) { dc.DrawLine(PlPen((230, 232, 238), 255, 1), new Point(xb, yPoc), new Point(xb + barW, yPoc)); var t = Txt("POC " + P(r.PocIdx * tick), fsS, PlText); dc.DrawText(t, new Point(xb + 2, yPoc - t.Height - 1)); }
            }
        }
        else dc.DrawText(Txt(FlowPending ? "Calculating…" : "No trades in this session yet", Math.Max(8, fs - 1), PlDim), new Point(x0 + 10, hdrH + 8));

        // ── chipy grup ──
        var chipX = x0 + 5; var prevBottom = double.MinValue;
        foreach (var (g, trapped, ym) in groups.OrderByDescending(q => q.G.Lo))
        {
            if (ym < hdrH || ym > ph) continue;
            FlowGroupsDrawn++;
            var buy = g.Sign > 0; var c = buy ? cAsk : cBid;
            (byte, byte, byte) cMark = trapped ? (buy ? C3(93, 202, 165) : C3(240, 149, 149)) : C3(150, 152, 160);
            double yT = Y(g.Hi, lo, hi, ph), yB = Y(g.Lo, lo, hi, ph);
            dc.DrawRectangle(null, PlPen(c, 150, 1), new Rect(x0 + 3, yT - 1, W - 6, Math.Max(3, yB - yT + 2)));
            var sel = _flowSel == g.Lo;
            var firstT = g.Contrib.Count > 0 ? FlowEt(g.Contrib[0].Time) : "";
            var chip = (buy ? "▲ " : "▼ ") + FlowLogic.Fmt(g.Delta) + (trapped ? "  T" : "") + (firstT.Length > 0 ? "  " + firstT : "");
            var ct = Txt(chip, Math.Max(8, fs - 1), trapped ? PlBrush((255, 255, 255), 255) : PlBrush((175, 178, 188), 255), true);
            double chH = ct.Height + 4, chW = ct.Width + 12;
            var cy = ym - chH / 2;
            if (prevBottom != double.MinValue && cy < prevBottom + 2) cy = prevBottom + 2;
            prevBottom = cy + chH;
            var rc = new Rect(chipX, cy, chW, chH);
            dc.DrawRectangle(trapped ? PlBrush(buy ? C3(12, 92, 72) : C3(140, 32, 40), 245) : PlBrush((22, 25, 32), 240), PlPen(sel ? C3(255, 255, 255) : trapped ? cMark : C3(150, 152, 160), sel ? 255 : trapped ? 255 : 130, sel ? 2 : 1), rc);
            dc.DrawText(ct, new Point(chipX + 6, cy + 2));
            var lo2 = g.Lo;
            _flowHits.Add((rc, () => { _flowSel = _flowSel == lo2 ? null : lo2; InvalidateBase(); }));
            if (sel)
            {
                var l1 = Txt($"{(buy ? "BUY" : "SELL")} {FlowLogic.Fmt(g.Delta)} @ {P(g.Lo)}-{P(g.Hi)}{(trapped ? "  TRAPPED" : "")}", 11, PlBrush(cMark, 255), true);
                var l2 = Txt(g.Contrib.Count > 0 ? string.Join(" · ", g.Contrib.Select(q => $"{FlowEt(q.Time)} ({q.Share * 100:0}%)")) : $"spread out: no candle holds {s.MinSharePct}%+", 10, PlText);
                var bw = Math.Max(l1.Width, l2.Width) + 14; var bh = l1.Height + l2.Height + 10;
                var bx = x0 - bw - 10; var by = Math.Min(ph - bh - 2, ym + 12);
                dc.DrawRectangle(PlBrush((20, 23, 30), 245), PlPen(cMark, 255, 1), new Rect(bx, by, bw, bh));
                dc.DrawText(l1, new Point(bx + 7, by + 4)); dc.DrawText(l2, new Point(bx + 7, by + 6 + l1.Height));
            }
        }
        if (r.Quiet) dc.DrawText(Txt("outliers from " + FlowEt(r.SessFrom + s.QuietMins * 60L), Math.Max(8, fs - 1), PlDim), new Point(x0 + 8, hdrH + 4));

        // ── nagłówek ──
        dc.DrawRectangle(PlBrush((18, 21, 27), 255), null, new Rect(x0 + 2, 0, W - 2, hdrH));
        dc.DrawLine(PlPen((255, 255, 255), 60, 1), new Point(x0 + 2, hdrH), new Point(pw, hdrH));
        var rthO = VaSessions.Hhmm((int)_inst!.RthOpen.TotalMinutes); var rthC = VaSessions.Hhmm((int)_inst.RthClose.TotalMinutes);
        var nm = r.Which == FlowSession.Globex ? $"Globex 18:00-{rthO}" : $"NY {rthO}-{rthC}";
        if (!r.Live) nm += " (last)";
        dc.DrawText(Txt($"{nm}   Δ {FlowLogic.Fmt(r.StripDelta)}", fs, PlBrush((205, 208, 216), 255), true), new Point(x0 + 8, 4));
        double bxn = x0 + 8; var by2 = lineH + 9;
        Rect Btn(string text, Action click)
        {
            var t = Txt(text, Math.Max(8, fs - 1), PlBrush((215, 218, 226), 255));
            var rc = new Rect(bxn, by2, t.Width + 12, t.Height + 6);
            dc.DrawRoundedRectangle(PlBrush((40, 44, 54), 255), PlPen((255, 255, 255), 70, 1), rc, 4, 4);
            dc.DrawText(t, new Point(rc.X + 6, rc.Y + 3));
            _flowHits.Add((rc, click)); bxn = rc.Right + 5;
            return rc;
        }
        Btn(r.Which == FlowSession.Globex ? "ON>NY" : "NY>ON", () => { s.Show = r.Which == FlowSession.Globex ? FlowSession.NewYork : FlowSession.Globex; _vaChanged?.Invoke(); InvalidateBase(); });
        Btn("rows -", () => FlowStepRows(s, -1)); Btn("+", () => FlowStepRows(s, 1));
        Btn("A-", () => { s.FontSize = Math.Max(8, s.FontSize - 1); _vaChanged?.Invoke(); InvalidateBase(); });
        Btn("A+", () => { s.FontSize = Math.Min(20, s.FontSize + 1); _vaChanged?.Invoke(); InvalidateBase(); });
        dc.DrawText(Txt($"{numTicks * tick:0.##} pt rows" + (s.BarScale != 100 ? $"  {s.BarScale}%" : ""), Math.Max(8, fs - 1), PlDim), new Point(x0 + 8, by2 + lineH + 12));
        if (s.ShowNumbers)
        {
            dc.DrawText(Txt("delta", Math.Max(8, fs - 1), PlDim), new Point(xD, by2 + lineH + 12));
            dc.DrawText(Txt("vol", Math.Max(8, fs - 1), PlDim), new Point(xV, by2 + lineH + 12));
        }
    }

    private static readonly Brush FlowStripBack = FrozenBrush(Color.FromArgb(242, 22, 25, 32));

    private void DrawFlowTags(DrawingContext dc, FlowMapSettings s, FlowResult r, double x0, double ph, double lo, double hi, double px, Func<double, string> P)
    {
        var fsT = Math.Max(8, s.FontSize - 2);
        var prevB = double.MinValue;
        foreach (var tag in FlowLogic.Cluster(r.Levels, px, s))
        {
            var y = Y(tag.Best.Price, lo, hi, ph);
            if (y < 0 || y > ph) continue;
            var segs = new List<FormattedText> { Txt(tag.Best.Name + " " + P(tag.Best.Price), fsT, PlBrush(FlowRgb(tag.Best.Color), 255), tag.Best.Plan) };
            foreach (var e in tag.Extras) segs.Add(Txt(" · " + e.Name + " " + P(e.Price), fsT, PlBrush(FlowRgb(e.Color), 255)));
            if (tag.Rest > 0) segs.Add(Txt(" +" + tag.Rest, fsT, PlBrush(FlowRgb(tag.Best.Color), 255)));
            var tw = segs.Sum(q => q.WidthIncludingTrailingWhitespace); var th = segs.Max(q => q.Height);
            var ty = y - th / 2;
            if (prevB != double.MinValue && ty < prevB + 1) ty = prevB + 1;
            prevB = ty + th;
            var tx = x0 - tw - 8;
            dc.DrawRectangle(tag.Best.Plan ? PlBrush((60, 48, 16), 235) : PlBrush((22, 25, 32), 200), tag.Best.Plan ? PlPen(FlowRgb(tag.Best.Color), 255, 1) : null, new Rect(tx - 3, ty, tw + 6, th));
            var cx = tx;
            foreach (var t in segs) { dc.DrawText(t, new Point(cx, ty)); cx += t.WidthIncludingTrailingWhitespace; }
        }
    }

    /// <summary>Klik w przycisk nagłówka paska albo w chip grupy (szczegóły); true = obsłużone.</summary>
    private bool FlowMouseDown(Point p)
    {
        if (_fmr is null || FlowSet is null) return false;
        foreach (var (rc, click) in _flowHits)
            if (rc.Contains(p)) { click(); return true; }
        return false;
    }
}
