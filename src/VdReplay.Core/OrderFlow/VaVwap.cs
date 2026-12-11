using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Wynik VWAP dla świec [From, From + Count): wartość, odchylenie, pasmo MPD i początek okresu każdej świecy (NaN = brak wartości, np. okno kroczące jeszcze niepełne).</summary>
public sealed class VwapResult
{
    public int From;
    public double[] Vwap = [], Dev = [], MpdHi = [], MpdLo = [];
    public long[] Segment = [];
    public int Count => Vwap.Length;
    public double At(int candle) => candle >= From && candle < From + Count ? Vwap[candle - From] : double.NaN;
    public double[] Bands(int candle, double mult)
    {
        var i = candle - From;
        return i < 0 || i >= Count || double.IsNaN(Vwap[i]) ? [double.NaN, double.NaN] : [Vwap[i] - mult * Dev[i], Vwap[i] + mult * Dev[i]];
    }
}

/// <summary>
/// VWAP ze świec bieżącego interwału (Data type = Current TF): cena wg Price type, rozmiar = wolumen świecy (0 → 1). Cumulative: sumy od początku okresu (granice z <see cref="VaPeriods"/>),
/// Rolling: ostatnie N świec. Odchylenie: „VWAP Variance” = sqrt(max(0, Σ(rozmiar·cena²)/Σrozmiar − VWAP²)) albo próbkowe odchylenie serii wartości VWAP w okresie.
/// MPD: VWAP ± mnożnik·(najwyższa − najniższa cena okresu)/2. Świeca w budowie (replay) ma wolumen do T, więc nic z przyszłości.
/// </summary>
public static class VaVwap
{
    public static double PriceOf(in Candle c, VaPrice p) => p switch
    {
        VaPrice.Open => c.Open, VaPrice.High => c.High, VaPrice.Low => c.Low, VaPrice.Close => c.Close,
        VaPrice.HL2 => (c.High + c.Low) / 2, VaPrice.OHLC4 => (c.Open + c.High + c.Low + c.Close) / 4, _ => (c.High + c.Low + c.Close) / 3,
    };

    /// <summary>Indeks świecy, od której trzeba liczyć, żeby mieć poprawne wartości od <paramref name="first"/> (początek okresu, dla Rolling: N−1 świec wcześniej) — przy <paramref name="extraPeriods"/> okresach więcej wstecz.</summary>
    public static int StartIndex(Candle[] c, int n, int first, VwapSettings s, int extraPeriods = 0)
    {
        if (s.Rolling) return Math.Max(0, first - s.RollingPeriod + 1);
        var st = VaPeriods.Start(c[first].Time, s.Unit, s.Value);
        for (var k = 0; k < extraPeriods; k++) st = VaPeriods.Start(st - 1, s.Unit, s.Value);
        int lo = 0, hi = n;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (c[m].Time < st) lo = m + 1; else hi = m; }
        return Math.Min(lo, first);
    }

    /// <param name="anchored">true = jedna suma od świecy <paramref name="from"/> do końca (Custom VWAP), bez granic okresów.</param>
    public static VwapResult Compute(Candle[] c, int from, int last, VwapSettings s, bool anchored = false)
    {
        var cnt = Math.Max(0, last - from + 1);
        var r = new VwapResult { From = from, Vwap = new double[cnt], Dev = new double[cnt], MpdHi = new double[cnt], MpdLo = new double[cnt], Segment = new long[cnt] };
        if (cnt == 0) return r;
        double sv = 0, spv = 0, sp2v = 0, hh = double.MinValue, ll = double.MaxValue, mean = 0, m2 = 0; var k = 0;
        long curStart = long.MinValue, curEnd = long.MinValue;
        if (anchored) { curStart = c[Math.Min(from, c.Length - 1)].Time; curEnd = long.MaxValue; }
        for (var i = from; i <= last; i++)
        {
            var j = i - from;
            ref readonly var cd = ref c[i];
            var p = PriceOf(cd, s.Price); var size = Math.Max(cd.Volume, 1);
            if (s.Rolling && !anchored)
            {
                r.Segment[j] = 0;
                if (i + 1 < s.RollingPeriod) { r.Vwap[j] = r.Dev[j] = r.MpdHi[j] = r.MpdLo[j] = double.NaN; continue; }
                double a = 0, b = 0, q = 0, mx = double.MinValue, mn = double.MaxValue;
                for (var t = i - s.RollingPeriod + 1; t <= i; t++)
                {
                    var pt = PriceOf(c[t], s.Price); var st = Math.Max(c[t].Volume, 1);
                    a += st; b += pt * st; q += pt * pt * st;
                    if (c[t].High > mx) mx = c[t].High; if (c[t].Low < mn) mn = c[t].Low;
                }
                var v = b / a;
                r.Vwap[j] = v; r.Dev[j] = Math.Sqrt(Math.Max(0, q / a - v * v));
                r.MpdHi[j] = v + s.MpdValue * (mx - mn) / 2; r.MpdLo[j] = v - s.MpdValue * (mx - mn) / 2;
                continue;
            }
            if (cd.Time >= curEnd)
            {
                curStart = VaPeriods.Start(cd.Time, s.Unit, s.Value); curEnd = VaPeriods.Next(curStart, s.Unit, s.Value);
                sv = spv = sp2v = 0; hh = double.MinValue; ll = double.MaxValue; mean = m2 = 0; k = 0;
            }
            sv += size; spv += p * size; sp2v += p * p * size;
            if (cd.High > hh) hh = cd.High; if (cd.Low < ll) ll = cd.Low;
            var vw = spv / sv;
            k++; var d0 = vw - mean; mean += d0 / k; m2 += d0 * (vw - mean);
            r.Segment[j] = curStart; r.Vwap[j] = vw;
            r.Dev[j] = s.StdType == VwapStdType.VwapVariance ? Math.Sqrt(Math.Max(0, sp2v / sv - vw * vw)) : (k < 2 ? 0 : Math.Sqrt(m2 / (k - 1)));
            r.MpdHi[j] = vw + s.MpdValue * (hh - ll) / 2; r.MpdLo[j] = vw - s.MpdValue * (hh - ll) / 2;
        }
        return r;
    }
}
