using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Custom;

/// <summary>
/// Wolumen kupna i sprzedaży agresora per świeca (dla Delta/BuyVolume/SellVolume we wskaźnikach użytkownika) z minut M1.
/// Świece bez minut z tickami = NaN. W replayu tylko minuty zamknięte przed kursorem + minuta w budowie (jak <see cref="OrderFlow.DeltaSeries"/>).
/// </summary>
public static class CandleFlow
{
    public static (double[] Buy, double[] Sell)? Compute(Candle[] c, int count, M1Bar[] m1, long firstTickSec, ChartInterval iv, SessionMode mode, Instrument inst, ReplayEngine? engine)
    {
        count = Math.Min(count, c.Length);
        if (count <= 0 || m1.Length == 0 || iv.IsTickBased) return null;
        var buy = new double[count]; var sell = new double[count];
        Array.Fill(buy, double.NaN); Array.Fill(sell, double.NaN);
        var loc = new CandleLocator(iv, mode, inst);
        var limit = engine is null ? long.MaxValue : engine.OpenMinuteSec;
        int lo = 0, hi = m1.Length;
        var t0 = Math.Max(c[0].Time, firstTickSec);
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (m1[mid].Time < t0) lo = mid + 1; else hi = mid; }
        var j = 0; var any = false;
        bool Step(in M1Bar m)
        {
            if (m.Time < firstTickSec || !loc.TryStart(m.Time, out var st)) return true;
            while (j < count && c[j].Time < st) j++;
            if (j >= count) return false;
            if (c[j].Time != st) return true;
            if (double.IsNaN(buy[j])) { buy[j] = 0; sell[j] = 0; }
            buy[j] += m.Buy; sell[j] += m.Sell; any = true;
            return true;
        }
        for (var i = lo; i < m1.Length; i++)
        {
            ref readonly var m = ref m1[i];
            if (m.Time >= limit || !Step(in m)) break;
        }
        if (engine?.Partial is { } p && p.Time >= limit) Step(in p);
        return any ? (buy, sell) : null;
    }
}
