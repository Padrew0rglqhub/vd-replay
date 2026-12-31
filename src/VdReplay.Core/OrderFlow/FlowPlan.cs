namespace VdReplay.Core.OrderFlow;

/// <summary>Stan planu po zamkniętych minutach: LS/SS = automat strony long/short (0 czeka, 1 uzbrojony, 2 wycofanie trwa, 3+ zużyta), Dir = pozycja planu (+1/-1/0).</summary>
public sealed class FlowPlanOut
{
    public int LS, SS, Dir, GoMin = -1, CoolUntil = -1, Done;
    public double Entry, Stop, Stop0, T1, T2, LastPts;
    public bool Half;
    public string How = "";
}

/// <summary>Ustawienia planu (cena 0 = strona wyłączona). Minuty = minuty od północy czasu NY.</summary>
public sealed record FlowPlanCfg(double LongLo, double LongHi, double LongT1, double LongT2, double ShortTrig, double ShortT1, double ShortT2,
    int Start, int End, double MaxRisk, double StopPad, int MaxTrades, double PointValue)
{
    public const double Buf = 2;
    public static FlowPlanCfg From(FlowMapSettings s) => new(s.PLongLo, s.PLongHi, s.PLongT1, s.PLongT2, s.PShortTrig, s.PShortT1, s.PShortT2, s.PStart, s.PEnd, s.PMaxRisk, s.PStopPad, s.PMaxTrades, s.PPointValue);
    public double LLo => LongHi > 0 ? LongLo : 99990;
    public double LHi => LongHi > 0 ? LongHi : 99999;
    public double STrig => ShortTrig > 0 ? ShortTrig : 1;
}

/// <summary>Wynik opisu trenera: tag (Wait/Go/Hold/Off plan/Done/No plan), nagłówek i wyjaśnienie oraz kolor (grey, blue, green, amber, red).</summary>
public sealed record FlowCoachView(string Tag, string Big, string Why, string Color, bool ShowPx, double Entry, double Stop, double Next);

/// <summary>
/// Trener planu: reguły planu na ZAMKNIĘTYCH minutach (decyzje na zamknięciu 5-minutówki, czyli minuty o numerze 4 mod 5): long uzbraja zamknięcie nad strefą, cofnięcie w strefę musi się utrzymać, Go na zamknięciu z powrotem
/// nad nią; short odwrotnie względem wyzwalacza. Stop = StopPad za dołkiem cofnięcia / szczytem powrotu. Nic nie składa, nie zmienia ani nie anuluje zleceń — to tylko opis.
/// </summary>
public static class FlowPlan
{
    public static FlowPlanOut Run(IReadOnlyList<int> m, IReadOnlyList<double> h, IReadOnlyList<double> l, IReadOnlyList<double> c, FlowPlanCfg p, int cool = 15)
    {
        const double buf = FlowPlanCfg.Buf;
        double longLo = p.LLo, longHi = p.LHi, shortTrig = p.STrig;
        var o = new FlowPlanOut(); double pb = 0, rH = 0, t1p = 0, hi5 = 0, lo5 = 0; bool hasRH = false, open5 = false; int k5 = -1, idx = -1; var sw = new List<double>();
        for (var i = 0; i < m.Count; i++)
        {
            int cM = m[i]; double cH = h[i], cL = l[i], cC = c[i];
            if (o.Dir != 0 && i > idx)
            {
                var hitS = o.Dir == 1 ? cL <= o.Stop : cH >= o.Stop;
                var hit1 = !o.Half && (o.Dir == 1 ? cH >= o.T1 : cL <= o.T1);
                var hit2 = o.Dir == 1 ? cH >= o.T2 : cL <= o.T2;
                var done = false; double px = 0;
                if (hitS) { px = o.Stop; done = true; o.How = o.Stop != o.Stop0 ? "TRAIL" : "STOPPED"; }
                else
                {
                    if (hit1) { o.Half = true; t1p = (o.T1 - o.Entry) * o.Dir; }
                    if (o.Half && hit2) { px = o.T2; done = true; o.How = "T2"; }
                    else if (cM + 1 >= p.End) { px = cC; done = true; o.How = "CLOSED"; }
                }
                if (done)
                {
                    var rest = (px - o.Entry) * o.Dir; o.LastPts = o.Half ? (t1p + rest) / 2 : rest; o.Done++;
                    if (o.How == "STOPPED") o.CoolUntil = cM + 1 + cool;
                    if (o.Dir == 1) o.LS = 9; else o.SS = 9;
                    o.Dir = 0;
                }
            }
            var key = cM - cM % 5;
            if (!open5 || key != k5) { open5 = true; k5 = key; hi5 = cH; lo5 = cL; } else { hi5 = Math.Max(hi5, cH); lo5 = Math.Min(lo5, cL); }
            if (cM % 5 != 4) continue;
            open5 = false; double fH = hi5, fL = lo5, fC = cC; var cooling = o.CoolUntil > cM;
            if (o.Dir != 0)
            {
                sw.Add(o.Dir == 1 ? fL : fH); if (sw.Count > 3) sw.RemoveAt(0);
                if (sw.Count == 3 && i > idx)
                {
                    var tr = o.Dir == 1 ? Math.Min(sw[0], Math.Min(sw[1], sw[2])) - buf : Math.Max(sw[0], Math.Max(sw[1], sw[2])) + buf;
                    if ((tr - o.Stop) * o.Dir > 0) o.Stop = tr;
                }
            }
            var go = 0; double gs = 0;
            if (o.LS == 0 && fC > longHi + buf) o.LS = 1;
            else if ((o.LS == 1 || o.LS == 2) && fC < longLo - buf) o.LS = 0;
            else if (o.LS == 1 && fL <= longHi + buf) { o.LS = 2; pb = fL; }
            else if (o.LS == 2)
            {
                pb = Math.Min(pb, fL);
                if (fC > longHi + buf && o.Dir == 0 && !cooling)
                {
                    var sp = Math.Min(pb, longLo) - p.StopPad;
                    if (fC - sp <= p.MaxRisk && p.LongT1 - fC >= 10) { go = 1; gs = sp; }
                }
            }
            if (go == 0)
            {
                if (o.SS == 0 && fC < shortTrig - buf) { o.SS = 1; hasRH = false; }
                else if ((o.SS == 1 || o.SS == 2) && fC > shortTrig + buf) o.SS = 0;
                else if ((o.SS == 1 || o.SS == 2) && (fH >= shortTrig - buf || o.SS == 2))
                {
                    if (fH >= shortTrig - buf) { rH = hasRH ? Math.Max(rH, fH) : fH; hasRH = true; }
                    o.SS = 2;
                    if (fC < shortTrig - buf && o.Dir == 0 && !cooling && hasRH)
                    {
                        var sp = rH + p.StopPad;
                        if (sp - fC <= p.MaxRisk && fC - p.ShortT1 >= 10) { go = -1; gs = sp; }
                    }
                }
            }
            if (go != 0)
            {
                o.Dir = go; o.Entry = fC; o.Stop = gs; o.Stop0 = gs; o.T1 = go == 1 ? p.LongT1 : p.ShortT1; o.T2 = go == 1 ? p.LongT2 : p.ShortT2;
                o.Half = false; t1p = 0; o.GoMin = cM + 1; idx = i; sw.Clear();
                if (go == 1) o.LS = 3; else o.SS = 3;
            }
        }
        return o;
    }

    private static string Hm(int min) => (min / 60).ToString("00") + ":" + (min % 60).ToString("00");

    /// <summary>
    /// Opis dla panelu. <paramref name="em"/> = minuta ET kursora, <paramref name="posQty"/> = pozycja netto (+long/-short, 0 = brak albo nieznana), <paramref name="trades"/> = ile wejść od startu planu.
    /// Bez konta/pozycji (null) trener działa tylko na cenie: zawsze jak przy pozycji 0.
    /// </summary>
    public static FlowCoachView Describe(FlowPlanOut s, FlowPlanCfg p, bool planOk, int em, double close, int posQty, double posAvg, int trades, Func<double, string> px)
    {
        const double buf = FlowPlanCfg.Buf;
        double lHi = p.LHi, sT = p.STrig;
        var pre = em < p.Start || em >= 1080; var post = em >= p.End && em < 1080;
        var side = s.Dir == 1 ? "long" : "short"; var mine = posQty > 0 ? "long" : "short";
        var showPx = s.Dir != 0;
        var range = p.LongHi > 0 && p.ShortTrig > 0 ? px(sT) + " and " + px(lHi) : "";
        string wait;
        if (s.CoolUntil > em) wait = "Cooling off for " + (s.CoolUntil - em) + " min after a stop.";
        else if (s.SS == 2) wait = "Short needs a 5-min close back below " + px(sT - buf) + ".";
        else if (s.LS == 2) wait = "Long needs a 5-min close back above " + px(lHi + buf) + ".";
        else if (s.SS == 1) wait = "Short needs a rally to " + px(sT) + " that fails.";
        else if (s.LS == 1) wait = "Long needs a pullback to " + px(lHi) + " that holds.";
        else if (s.LS >= 3 && s.SS >= 3) wait = "Both sides of the plan are used.";
        else if (range != "" && close >= sT && close <= lHi) wait = "Price is between " + range + ": no trade there.";
        else if (p.LongHi > 0 && s.LS < 3) wait = "Long needs a 5-min close above " + px(lHi + buf) + (p.ShortTrig > 0 && s.SS < 3 ? ", short one below " + px(sT - buf) + "." : ".");
        else if (p.ShortTrig > 0 && s.SS < 3) wait = "Short needs a 5-min close below " + px(sT - buf) + ".";
        else wait = "Nothing left to do on this plan.";

        string tag, big, why, col;
        if (posQty != 0)
        {
            if (s.Dir != 0 && Math.Sign(posQty) == s.Dir)
            {
                tag = "Hold"; col = "green"; big = "Plan " + side + (s.Half ? ", past the first target" : "");
                why = "Next target " + px(s.Half ? s.T2 : s.T1) + ". Nothing to do unless the stop is hit.";
            }
            else
            {
                tag = "Off plan"; col = "amber"; big = "You're " + mine + ", the plan isn't";
                why = !planOk ? "No plan is loaded for this day." : pre ? "The plan starts at " + Hm(p.Start) + "." : post ? "The plan window is over." : wait;
            }
        }
        else if (post) { tag = "Done"; col = "red"; big = "The plan window is over"; why = "Nothing more to do today."; showPx = false; }
        else if (!pre && trades >= p.MaxTrades) { tag = "Done"; col = "red"; big = "Finished for today"; why = "All " + p.MaxTrades + " trades are used."; showPx = false; }
        else if (!planOk) { tag = "No plan"; col = "grey"; big = "This day's plan isn't loaded"; why = "No plan, no trade."; }
        else if (pre) { tag = "Wait"; col = "grey"; big = "Plan is loaded"; why = "It starts at " + Hm(p.Start) + " ET."; }
        else if (s.Dir != 0 && em - s.GoMin < 5 && !s.Half)
        {
            var rk = Math.Abs(s.Entry - s.Stop);
            tag = "Go"; col = "blue"; big = "Plan " + side; why = "Stop is " + rk.ToString("0") + " pts away: $" + (rk * p.PointValue).ToString("0") + " per account on 1 lot.";
        }
        else if (s.Dir != 0) { tag = "Wait"; col = "grey"; big = "The plan " + side + " left without you"; why = "Don't chase it."; }
        else { tag = "Wait"; col = "grey"; big = "No plan trade yet"; why = wait; }
        var entry = posQty != 0 && tag == "Hold" && posAvg > 0 ? posAvg : s.Entry;
        return new FlowCoachView(tag, big, why, col, showPx, entry, s.Stop, s.Half ? s.T2 : s.T1);
    }
}
