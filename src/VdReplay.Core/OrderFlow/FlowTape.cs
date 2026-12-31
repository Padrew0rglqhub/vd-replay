using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>Zamknięte minuty (od rozgrzewki) z pochodnymi do sygnałów taśmy i miernika: delta, średnia |delty| z 30 minut (z tą włącznie), delta skumulowana, najwyższy/najniższy poziom i średni wolumen na poziom.</summary>
public sealed class FlowSeries
{
    public long[] Time = [];
    public double[] Open = [], High = [], Low = [], Close = [], Delta = [], AvgAbs = [], Cvd = [];
    /// <summary>Kupno po ask na najwyższym poziomie, sprzedaż po bid na najniższym, średni wolumen poziomu (0 = brak footprintu minuty).</summary>
    public double[] TopAsk = [], BotBid = [], AvgLv = [];
    public int Count => Time.Length;

    /// <summary>Seria z M1; <paramref name="fp"/> zwraca footprint minuty o danym czasie albo null.</summary>
    public static FlowSeries From(IReadOnlyList<M1Bar> bars, Func<long, FootprintBar?> fp)
    {
        var n = bars.Count;
        var q = new FlowSeries
        {
            Time = new long[n], Open = new double[n], High = new double[n], Low = new double[n], Close = new double[n], Delta = new double[n],
            AvgAbs = new double[n], Cvd = new double[n], TopAsk = new double[n], BotBid = new double[n], AvgLv = new double[n],
        };
        double sum = 0, cvd = 0; var win = new Queue<double>();
        for (var i = 0; i < n; i++)
        {
            var b = bars[i];
            q.Time[i] = b.Time; q.Open[i] = b.Open; q.High[i] = b.High; q.Low[i] = b.Low; q.Close[i] = b.Close;
            var d = (double)(b.Buy - b.Sell); q.Delta[i] = d;
            win.Enqueue(Math.Abs(d)); sum += Math.Abs(d); if (win.Count > 30) sum -= win.Dequeue();
            q.AvgAbs[i] = sum / win.Count; cvd += d; q.Cvd[i] = cvd;
            if (fp(b.Time) is { Levels.Length: > 0 } f)
            {
                double vs = 0; foreach (var l in f.Levels) vs += l.Volume;
                q.AvgLv[i] = vs / f.Levels.Length; q.TopAsk[i] = f.Levels[^1].Buy; q.BotBid[i] = f.Levels[0].Sell;
            }
        }
        return q;
    }
}

/// <summary>Znacznik sygnału taśmy na świecy (czas świecy w s UTC). Dir: -1 = test oporu (sygnał spadkowy), +1 = test wsparcia.</summary>
public sealed record FlowMark(long Time, int Dir, string Text, double Price, double ZoneLo, double ZoneHi, int Stars, bool EdgeOnly);

/// <summary>Miernik siły: ocena ostatnich N zamkniętych minut (wysiłek, rezultat, utrzymanie cofnięcia, CVD z ceną).</summary>
public sealed class FlowMeter
{
    public int Side, Score, N;
    public bool Effort, Result, Hold, Cvd, Absorbed;
    public double Net, BigRatio, Eff, Ratio;
    public long EndTime;
    public string Label => (Side > 0 ? "BUY " : "SELL ") + Score + "/4" + (Absorbed ? "  absorbed" : "");
}

/// <summary>Sygnały taśmy (EXH wyczerpanie, FLIP odwrócenie delty, DIV dywergencja z CVD, ABS absorpcja) na zamkniętej świecy przy strefie oraz miernik siły. Czysta logika.</summary>
public static class FlowTape
{
    /// <summary>
    /// Sygnał na zamkniętej świecy <paramref name="bi"/> (>= 21): dla pierwszej strefy, którą świeca dotknęła i z której WRÓCIŁA (zamknięcie poza pasmem odrzucenia), zbiera znaczniki;
    /// zwraca znacznik, gdy jest ich co najmniej SigMin. Strefy szersze niż WideZone i strefy tranzytowe (single prints / mały wolumen) liczą się tylko na dalszej krawędzi (EdgePts).
    /// </summary>
    public static FlowMark? Signal(FlowSeries q, int bi, int dayStart, IReadOnlyList<FlowZone> zones, FlowMapSettings s)
    {
        if (bi < 21 || bi >= q.Count) return null;
        var avg = q.AvgAbs[bi - 1];
        if (avg <= 0) return null;
        double c = q.Close[bi], hi = q.High[bi], lo = q.Low[bi], d = q.Delta[bi], pd = q.Delta[bi - 1];
        foreach (var z in zones)
        {
            if (!(lo <= z.Hi && hi >= z.Lo)) continue;
            var mid = (z.Lo + z.Hi) / 2;
            var dir = q.Close[bi - 1] < mid ? -1 : 1;   // -1: cena weszła od dołu (test oporu), +1: od góry (test wsparcia)
            var edgeOnly = z.Travel || z.Hi - z.Lo > s.WideZone;
            double bLo = z.Lo, bHi = z.Hi;
            if (edgeOnly)
            {
                if (dir == -1) bLo = Math.Max(z.Lo, z.Hi - s.EdgePts);
                else bHi = Math.Min(z.Hi, z.Lo + s.EdgePts);
            }
            // potwierdzenie: sięgnąć pasma i zamknąć się z powrotem poza nim, po stronie odrzucenia
            if (dir == -1) { if (hi < bLo || c >= bLo) continue; }
            else { if (lo > bHi || c <= bHi) continue; }

            double hi5 = double.MinValue, lo5 = double.MaxValue;
            for (var k = 1; k <= 5; k++) { hi5 = Math.Max(hi5, q.High[bi - k]); lo5 = Math.Min(lo5, q.Low[bi - k]); }
            var rng = hi - lo; var avgLv = q.AvgLv[bi];
            var tags = new List<string>();
            if (dir == -1)
            {
                if (hi >= hi5 && avgLv > 0 && q.TopAsk[bi] <= s.ExhRatio * avgLv) tags.Add("EXH");
                if (pd >= s.FlipMult * avg && d <= -s.FlipMult * avg && c < q.Open[bi]) tags.Add("FLIP");
                int j = -1; var hj = double.MinValue;
                for (var k = 3; k <= 20; k++) { var ix = bi - k; if (ix < dayStart) break; if (q.High[ix] > hj) { hj = q.High[ix]; j = ix; } }
                if (j >= 0 && hi >= hj && q.Cvd[bi] < q.Cvd[j]) tags.Add("DIV");
                if (d >= s.AbsMult * avg && rng > 0 && c - lo <= 0.4 * rng) tags.Add("ABS");
            }
            else
            {
                if (lo <= lo5 && avgLv > 0 && q.BotBid[bi] <= s.ExhRatio * avgLv) tags.Add("EXH");
                if (pd <= -s.FlipMult * avg && d >= s.FlipMult * avg && c > q.Open[bi]) tags.Add("FLIP");
                int j = -1; var lj = double.MaxValue;
                for (var k = 3; k <= 20; k++) { var ix = bi - k; if (ix < dayStart) break; if (q.Low[ix] < lj) { lj = q.Low[ix]; j = ix; } }
                if (j >= 0 && lo <= lj && q.Cvd[bi] > q.Cvd[j]) tags.Add("DIV");
                if (d <= -s.AbsMult * avg && rng > 0 && hi - c <= 0.4 * rng) tags.Add("ABS");
            }
            if (tags.Count >= Math.Max(1, s.SigMin))
                return new FlowMark(q.Time[bi], dir, string.Join("+", tags), dir == -1 ? hi : lo, z.Lo, z.Hi, z.Score, edgeOnly);
        }
        return null;
    }

    /// <summary>Strefy, przy których czyta się taśmę: co najmniej AlertStars gwiazdek albo ExtremeStars przy ekstremum sesji (ONH/ONL, PDH/PDL, PWH/PWL, IB).</summary>
    public static List<FlowZone> Qualifying(IEnumerable<FlowZone> zones, FlowMapSettings s)
        => zones.Where(z => z.Score >= s.AlertStars || (z.Score >= s.ExtremeStars && FlowLogic.IsExtreme(z))).ToList();

    /// <summary>
    /// Miernik: ostatnie <see cref="FlowMapSettings.MeterBars"/> zamkniętych minut kończących się na <paramref name="i1"/>. Null, gdy za mało historii (potrzeba 70 minut przed oknem) albo zerowa średnia.
    /// </summary>
    public static FlowMeter? Meter(FlowSeries q, int i1, FlowMapSettings s)
    {
        var n = Math.Clamp(s.MeterBars, 3, 15);
        var i0 = i1 - n + 1;
        if (i0 < 70 || i1 >= q.Count || i1 - 15 < 0) return null;
        var avg = q.AvgAbs[i0 - 1];
        if (avg <= 0) return null;
        double net = 0, maxBuy = 0, maxSell = 0, hi = double.MinValue, lo = double.MaxValue;
        for (var i = i0; i <= i1; i++)
        {
            net += q.Delta[i]; maxBuy = Math.Max(maxBuy, q.Delta[i]); maxSell = Math.Max(maxSell, -q.Delta[i]);
            hi = Math.Max(hi, q.High[i]); lo = Math.Min(lo, q.Low[i]);
        }
        var side = net >= 0 ? 1 : -1;
        double c0 = q.Close[i0 - 1], c1 = q.Close[i1], move = (c1 - c0) * side;

        var bigBar = side == 1 ? maxBuy : maxSell;
        var effort = bigBar >= s.MeterMult * avg;

        var norm = new List<double>();
        for (var e = i0 - 1; e >= i0 - 60 && e - n >= 0; e--)
        {
            var d = q.Cvd[e] - q.Cvd[e - n];
            var mv = q.Close[e] - q.Close[e - n];
            if (Math.Abs(d) >= 1) norm.Add(Math.Abs(mv) * 100 / Math.Abs(d));
        }
        norm.Sort();
        var normal = norm.Count > 0 ? norm[norm.Count / 2] : 0;
        var eff = Math.Abs(net) >= 1 ? move * 100 / Math.Abs(net) : 0;
        var ratio = normal > 0 ? eff / normal : 0;
        var rng = hi - lo;
        var nearExt = rng > 0 && (side == 1 ? (c1 - lo) / rng >= 0.7 : (hi - c1) / rng >= 0.7);
        var result = ratio >= 1 && nearExt;

        double push = 0, pull = 0; var held = true; var pulled = false;
        var start = side == 1 ? q.Low[i0] : q.High[i0];
        for (var i = i0; i <= i1; i++)
        {
            var against = (q.Close[i] - q.Close[i - 1]) * side < 0;
            if (against) { pulled = true; pull += Math.Max(0, -q.Delta[i] * side); if (side == 1 ? q.Low[i] < start : q.High[i] > start) held = false; }
            else push += Math.Max(0, q.Delta[i] * side);
        }
        var hold = held && (!pulled || pull <= 0.5 * push);

        var cvdOk = (q.Cvd[i1] - q.Cvd[i1 - 15]) * side > 0 && (c1 - q.Close[i1 - 15]) * side > 0;
        var score = (effort ? 1 : 0) + (result ? 1 : 0) + (hold ? 1 : 0) + (cvdOk ? 1 : 0);
        return new FlowMeter
        {
            Side = side, Score = score, N = n, Effort = effort, Result = result, Hold = hold, Cvd = cvdOk, Absorbed = effort && ratio < 0.5,
            Net = net, BigRatio = bigBar / avg, Eff = eff, Ratio = ratio, EndTime = q.Time[i1],
        };
    }
}
