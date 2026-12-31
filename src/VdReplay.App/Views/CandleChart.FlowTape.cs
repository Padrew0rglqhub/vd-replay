using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.App.Views;

/// <summary>
/// Flow map, część 2: znaczniki sygnałów taśmy na świecach, romby silnych flipów, miernik siły i trener planu. Liczenie w <see cref="FlowMapModel"/> (tylko zamknięte minuty i ticki ≤ kursor);
/// tu wyłącznie rysunek. Trener NIE składa, nie zmienia ani nie anuluje zleceń — czyta tylko pozycję i wykonania symulatora replaya.
/// </summary>
public sealed partial class CandleChart
{
    private long _flowSelMark, _flowSelFlip;
    /// <summary>Prostokąt panelu trenera / miernika w ostatniej klatce (puste = brak): etykiety poziomów innych narzędzi omijają go.</summary>
    private Rect _flowPanel = Rect.Empty;
    private long _flowMarkSeen = -1;

    /// <summary>Liczba znaczników taśmy, rombów flipów i paneli narysowanych w ostatniej klatce (testy, zrzuty).</summary>
    internal int FlowMarksDrawn { get; private set; }
    internal int FlowFlipsDrawn { get; private set; }
    internal string FlowCoachTag { get; private set; } = "";

    /// <summary>Zrzuty: zaznacza pierwszy flip (pokazuje jego szczegóły i wynik papierowy).</summary>
    internal void FlowSelectFirstFlip() { if (_fmr?.Flips is { Count: > 0 } f) _flowSelFlip = f[0].TimeUs; InvalidateBase(); }

    /// <summary>Dźwięk (jak przy strefach Power) przy świeżym znaczniku w trakcie odtwarzania; wyłącznie nowy znacznik z ostatnich dwóch minut, nie z nadrobionej historii.</summary>
    private void FlowAlerts(FlowMapSettings s, FlowResult r)
    {
        var newest = r.Marks.Count == 0 ? 0 : r.Marks.Max(m => m.Time);
        if (_flowMarkSeen < 0 || newest < _flowMarkSeen) { _flowMarkSeen = newest; return; }
        if (newest == _flowMarkSeen) return;
        _flowMarkSeen = newest;
        if (s.TapeSound && s.TapeAlerts && _engine is { Playing: true } e && newest >= e.OpenMinuteSec - 120) PlayPower("");
    }

    private void DrawFlowTape(DrawingContext dc, FlowMapSettings s, FlowResult r, double x0, double ph, double lo, double hi, Func<double, string> P)
    {
        FlowMarksDrawn = 0; FlowFlipsDrawn = 0;
        (byte, byte, byte) sell = (255, 110, 120), buy = (80, 220, 170);
        if (s.TapeAlerts && s.ShowMarks)
            foreach (var mk in r.Marks)
            {
                var ci = FlowCandleAt(mk.Time);
                if (ci < 0) continue;
                var xm = XCenter(ci);
                if (xm < 0 || xm > x0 - 6) continue;
                double yH = Y(_c[ci].High, lo, hi, ph), yL = Y(_c[ci].Low, lo, hi, ph);
                if (yL < 0 || yH > ph) continue;
                var col = mk.Dir < 0 ? sell : buy;
                var w = Math.Max(9, _barW);
                var box = new Rect(xm - w / 2, yH - 3, w, Math.Max(6, yL - yH + 6));
                dc.DrawRectangle(PlBrush(col, 45), PlPen(col, 255, 2), box);
                var sel = _flowSelMark == mk.Time;
                var txt = (mk.Dir < 0 ? "▼ " : "▲ ") + mk.Text + "  " + FlowEt(mk.Time);
                var t = Txt(txt, Math.Max(8, s.FontSize - 2), PlBrush(col, 255), true);
                var stem = 22.0;
                var yTip = mk.Dir < 0 ? box.Top : box.Bottom; var yEnd = mk.Dir < 0 ? yTip - stem : yTip + stem;
                dc.DrawLine(PlPen(col, 255, 2), new Point(xm, yTip), new Point(xm, yEnd));
                var tx = Math.Max(2, Math.Min(xm - 4, x0 - 8 - t.Width - 8));
                var ty = mk.Dir < 0 ? yEnd - t.Height : yEnd;
                var rc = new Rect(tx, ty, t.Width + 8, t.Height);
                dc.DrawRectangle(PlBrush((18, 21, 27), 232), PlPen(col, 255, 1), rc);
                dc.DrawText(t, new Point(tx + 4, ty));
                var time = mk.Time;
                _flowHits.Add((rc, () => { _flowSelMark = _flowSelMark == time ? 0 : time; InvalidateBase(); }));
                if (sel)
                {
                    var d = Txt($"zone {P(mk.ZoneLo)}-{P(mk.ZoneHi)}  {new string('★', Math.Min(5, mk.Stars))}{(mk.EdgeOnly ? "  far edge only" : "")}  ·  tested at {P(mk.Price)}", 10, PlText);
                    var dy = mk.Dir < 0 ? ty - d.Height - 5 : ty + t.Height + 2;
                    var dx = Math.Max(2, Math.Min(tx, x0 - 8 - d.Width - 10));
                    dc.DrawRectangle(PlBrush((18, 21, 27), 240), PlPen(col, 200, 1), new Rect(dx, dy, d.Width + 10, d.Height + 3));
                    dc.DrawText(d, new Point(dx + 5, dy + 1));
                }
                FlowMarksDrawn++;
            }

        if (s.ShowFlips)
            foreach (var f in r.Flips)
            {
                var ci = FlowCandleAt(f.TimeUs / 1_000_000L);
                if (ci < 0) continue;
                var xm = XCenter(ci);
                if (xm < 0 || xm > x0 - 6) continue;
                var cnd = _c[ci];
                var y = Y(f.Dir == 1 ? cnd.Low : cnd.High, lo, hi, ph) + (f.Dir == 1 ? 6 : -18);
                if (y < 36 || y > ph - 14) continue;
                (byte, byte, byte) col = f.Dir == 1 ? C3(90, 160, 240) : C3(225, 90, 90);
                var g = Txt("◆", Math.Max(8, s.FontSize - 2), PlBrush(col, 255));
                dc.DrawText(g, new Point(xm - g.Width / 2, y));
                FlowFlipsDrawn++;
                var key = f.TimeUs;
                var hit = new Rect(xm - 8, y - 2, 16, g.Height + 4);
                _flowHits.Add((hit, () => { _flowSelFlip = _flowSelFlip == key ? 0 : key; InvalidateBase(); }));
                if (_flowSelFlip == key)
                {
                    var et = MarketTime.ToNewYork(f.TimeUs / 1_000_000L).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    var l1 = Txt($"{(f.Dir == 1 ? "BUYERS" : "SELLERS")} {f.Pct}% on {f.Cts} contracts in 10 s  ·  {et} ET", 11, PlBrush(col, 255), true);
                    string res;
                    if (!f.In) res = "paper: waiting for the next trade to enter";
                    else if (f.Done) res = $"paper (stop 15, then trail 20, 1 pt cost): entry {P(f.Entry)}, exit {P(f.Exit)} = {f.Pts:+0.0;-0.0;0.0} pts";
                    else res = $"paper (stop 15, then trail 20, 1 pt cost): entry {P(f.Entry)}, open {f.Result:+0.0;-0.0;0.0} pts";
                    var l2 = Txt(res, 10, PlText);
                    var bw = Math.Max(l1.Width, l2.Width) + 14; var bh = l1.Height + l2.Height + 10;
                    var bx = Math.Max(4, Math.Min(xm - bw / 2, x0 - bw - 8)); var by = f.Dir == 1 ? y - bh - 4 : y + g.Height + 4;
                    by = Math.Max(40, Math.Min(ph - bh - 2, by));
                    dc.DrawRectangle(PlBrush((20, 23, 30), 245), PlPen(col, 255, 1), new Rect(bx, by, bw, bh));
                    dc.DrawText(l1, new Point(bx + 7, by + 4)); dc.DrawText(l2, new Point(bx + 7, by + 6 + l1.Height));
                }
            }
    }

    private static (byte, byte, byte) CoachRgb(string c) => c switch
    {
        "blue" => (80, 160, 255), "green" => (70, 205, 125), "amber" => (240, 185, 60), "red" => (240, 90, 90), _ => (175, 178, 188),
    };

    /// <summary>Pozycja i liczba wejść od startu planu z symulatora replaya (tylko odczyt); bez symulatora trener działa wyłącznie na cenie.</summary>
    private (int Qty, double Avg, int Trades, bool Has) FlowPosition(FlowResult r, FlowMapSettings s)
    {
        if (_hub?.Broker is not { } b) return (0, 0, 0, false);
        var p = b.Position(_symbol);
        var startUs = (r.PlanStartSec) * 1_000_000L; var nowUs = _engine?.CursorUs ?? long.MaxValue;
        var n = 0;
        foreach (var f in b.Fills.ToArray())
            if (f.IsEntry && f.TimeUs >= startUs && f.TimeUs <= nowUs && string.Equals(f.Symbol, _symbol, StringComparison.OrdinalIgnoreCase)) n++;
        return (p.Qty, p.AvgPrice, n, true);
    }

    /// <summary>Panel trenera (u góry, na lewo od paska) z wierszem miernika; bez trenera sam miernik w małym pudełku.</summary>
    private void DrawFlowPanels(DrawingContext dc, FlowMapSettings s, FlowResult r, double x0, double ph, Func<double, string> P)
    {
        FlowCoachTag = "";
        var fs = s.FontSize;
        var fS = Math.Max(8, fs - 1);
        var meter = s.ShowMeter ? r.Meter : null;
        (byte, byte, byte) grey = (175, 178, 188), dim = (120, 123, 134);
        if (s.ShowCoach && r.Plan is { } plan)
        {
            var (qty, avg, trades, has) = FlowPosition(r, s);
            var v = FlowPlan.Describe(plan, FlowPlanCfg.From(s), r.PlanOk, r.EtMinute, r.Last, qty, avg, trades, P);
            FlowCoachTag = v.Tag;
            var col = CoachRgb(v.Color);
            var w = Math.Min(360, Math.Max(250, x0 / 2)); var pad = 10.0; var iw = w - 2 * pad;
            var bx = x0 - w - 8; var y = 6.0;
            if (bx < 4) return;
            var tTag = Txt(v.Tag, fs + 5, PlBrush(col, 255), true);
            var clock = Txt(MarketTime.ToNewYork((_engine?.OpenMinuteSec ?? r.RefSec)).ToString("HH:mm", CultureInfo.InvariantCulture) + " ET", fS, PlBrush(grey, 255));
            var tBig = Txt(v.Big, fs, PlBrush((230, 232, 238), 255), true); tBig.MaxTextWidth = iw;
            var tWhy = Txt(v.Why, fS, PlBrush(grey, 255)); tWhy.MaxTextWidth = iw;
            var rowH = Txt("Hg", fS, PlText).Height + 3;
            var rows = 2 + (r.Tape10 is not null ? 1 : 0) + 1;
            var h = 8 + tTag.Height + 6 + tBig.Height + 1 + tWhy.Height + 1 + (v.ShowPx ? rowH + Txt("0", fs, PlText).Height + 8 : 0) + 8 + rows * rowH + 6;
            _flowPanel = new Rect(bx, y, w, h);
            dc.DrawRectangle(PlBrush((18, 21, 27), 240), PlPen(col, 210, 2), _flowPanel);
            var x = bx + pad; y += 6;
            dc.DrawText(tTag, new Point(x, y)); dc.DrawText(clock, new Point(bx + w - pad - clock.Width, y + 3));
            y += tTag.Height + 6;
            dc.DrawText(tBig, new Point(x, y)); y += tBig.Height + 1;
            dc.DrawText(tWhy, new Point(x, y)); y += tWhy.Height + 1;
            if (v.ShowPx)
            {
                y += 5; string[] nm = ["entry", "stop", "next"]; double[] pv = [v.Entry, v.Stop, v.Next];
                for (var k = 0; k < 3; k++)
                {
                    var cx = x + k * iw / 3;
                    dc.DrawText(Txt(nm[k], fS, PlBrush(grey, 255)), new Point(cx, y));
                    dc.DrawText(Txt(pv[k].ToString("0", CultureInfo.InvariantCulture), fs, k == 1 ? PlBrush((240, 185, 60), 255) : PlBrush((230, 232, 238), 255), true), new Point(cx, y + rowH - 3));
                }
                y += rowH + Txt("0", fs, PlText).Height + 3;
            }
            y += 4; dc.DrawLine(PlPen((255, 255, 255), 60, 1), new Point(x, y), new Point(x + iw, y)); y += 4;
            void Row(string a, string b2, (byte, byte, byte) cc)
            {
                dc.DrawText(Txt(a, fS, PlBrush(grey, 255)), new Point(x, y));
                var tb = Txt(b2, fS, PlBrush(cc, 255)); dc.DrawText(tb, new Point(bx + w - pad - tb.Width, y)); y += rowH;
            }
            Row("Plan-window trades", s.PMaxTrades > 0 ? $"{trades} of {s.PMaxTrades}" : trades.ToString(CultureInfo.InvariantCulture), trades >= s.PMaxTrades ? CoachRgb("red") : C3(230, 232, 238));
            Row("Strength", meter is null ? "-" : meter.Label, meter is null ? dim : meter.Side > 0 ? CoachRgb("green") : CoachRgb("red"));
            if (r.Tape10 is { } tp)
            {
                var tot = tp.Buy + tp.Sell; var pct = tot > 0 ? (int)Math.Round(100 * tp.Buy / tot) : 50;
                var side = tot <= 0 ? "-" : pct >= 70 ? $"buyers {pct}%" : pct <= 30 ? $"sellers {100 - pct}%" : "mixed";
                Row("Tape, last 10 s", side, side == "mixed" || side == "-" ? grey : C3(230, 232, 238));
                var bw = iw * pct / 100;
                dc.DrawRectangle(PlBrush((60, 130, 220), 220), null, new Rect(x, y - 1, bw, 4)); dc.DrawRectangle(PlBrush((200, 60, 60), 220), null, new Rect(x + bw, y - 1, iw - bw, 4));
                y += 5;
            }
            dc.DrawText(Txt(has ? "your replay trades: " + _symbol : "price only (no replay trades)", fS, PlBrush(dim, 255)), new Point(x, y));
            return;
        }
        if (meter is null) return;
        {
            var cSide = meter.Side > 0 ? C3(70, 205, 125) : C3(240, 90, 90);
            var a = Txt(meter.Side > 0 ? $"BUY {meter.Score}/4" : $"SELL {meter.Score}/4", fs, PlBrush(cSide, meter.Score <= 1 ? 150 : 255), true);
            var ab = Txt(meter.Absorbed ? "  · absorbed" : "", fs, PlBrush((240, 185, 60), 255), true);
            var l2 = Txt($"Δ {FlowLogic.Fmt(meter.Net)} ({meter.BigRatio:0.0}x bar) · {meter.Eff:0.0} pts/100Δ ({meter.Ratio:0.0}x)", fS, PlText);
            string[] nm = ["effort", "result", "hold", "cvd"]; bool[] ok = [meter.Effort, meter.Result, meter.Hold, meter.Cvd];
            var parts = Enumerable.Range(0, 4).Select(k => Txt((k > 0 ? "  " : "") + (ok[k] ? "● " : "○ ") + nm[k], fS, PlBrush(ok[k] ? cSide : dim, 255))).ToList();
            var l4 = Txt($"last {meter.N} closed 1-min bars to {MarketTime.ToNewYork(meter.EndTime).ToString("HH:mm", CultureInfo.InvariantCulture)}", fS, PlBrush(dim, 255));
            var w = Math.Max(a.Width + ab.Width, Math.Max(l2.Width, Math.Max(parts.Sum(p => p.WidthIncludingTrailingWhitespace), l4.Width))) + 16;
            var h = a.Height + l2.Height + parts.Max(p => p.Height) + l4.Height + 16;
            var bx = x0 - w - 8; if (bx < 4) return;
            _flowPanel = new Rect(bx, 6, w, h);
            dc.DrawRectangle(PlBrush((18, 21, 27), 235), PlPen(cSide, 200, 2), _flowPanel);
            var y = 11.0;
            dc.DrawText(a, new Point(bx + 8, y)); dc.DrawText(ab, new Point(bx + 8 + a.Width, y)); y += a.Height + 2;
            dc.DrawText(l2, new Point(bx + 8, y)); y += l2.Height + 2;
            var cx = bx + 8.0;
            foreach (var p in parts) { dc.DrawText(p, new Point(cx, y)); cx += p.WidthIncludingTrailingWhitespace; }
            y += parts.Max(p => p.Height) + 2;
            dc.DrawText(l4, new Point(bx + 8, y));
        }
    }
}
