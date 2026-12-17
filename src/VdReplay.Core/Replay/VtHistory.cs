using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Replay;

/// <summary>Buduje (albo bierze z pamięci podręcznej) świece V/T jednego dnia handlowego z ticków — bez żadnego stanu replaya, można z wątku roboczego.</summary>
public static class VtHistory
{
    /// <summary>Czy w archiwum jest choć jeden plik ticków pokrywający okno dnia.</summary>
    public static bool HasData(ITickDayProvider p, long dayKey, bool rth, Instrument inst)
    {
        var (a, b) = VtDay.Window(dayKey, rth, inst);
        foreach (var d in VtDay.UtcDays(a, b)) if (Has(p.Days, d)) return true;
        return false;
    }

    /// <summary>
    /// Świece dnia <paramref name="dayKey"/>: z cache albo zbudowane z ticków (i zapamiętane). Dzień jest zapamiętywany tylko wtedy, gdy jego pliki są kompletne
    /// (w archiwum istnieje późniejszy dzień) — bieżący, rosnący dzień archiwum zawsze liczy się od nowa. <paramref name="load"/> = wczytanie dnia ticków (UTC).
    /// </summary>
    public static TickCandleDay GetDay(ITickDayProvider p, Instrument inst, SessionMode mode, ChartInterval iv, long dayKey, TickCandleDayCache? cache, Func<string, TickDay> load)
    {
        var rth = mode == SessionMode.Rth;
        var (a, b) = VtDay.Window(dayKey, rth, inst);
        var days = VtDay.UtcDays(a, b).Where(d => Has(p.Days, d)).ToList();
        if (days.Count == 0) return new TickCandleDay(dayKey, [], [], []);

        long stamp = 0;   // 0 = bez cache na dysku (źródło nie daje odcisku)
        var cacheable = cache is not null && string.CompareOrdinal(p.Days[^1], days[^1]) > 0;
        if (cacheable)
        {
            stamp = 17;
            foreach (var d in days) { var s = p.Stamp(d); if (s == 0) { stamp = 0; break; } stamp = stamp * 1_000_003 + s; }
            if (cache!.TryGet(inst.UiName, mode, iv, dayKey, stamp) is { } hit) return hit;
        }

        var bld = new TickCandleBuilder(iv, mode, inst, 1024);
        foreach (var d in days)
        {
            var td = load(d);
            bld.AddRange(td, LowerBound(td, a), LowerBound(td, b));
        }
        var res = bld.ToDay(dayKey);
        if (cacheable) cache!.Store(inst.UiName, mode, iv, dayKey, stamp, res);
        return res;
    }

    private static int LowerBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }

    private static bool Has(IReadOnlyList<string> days, string day)
    {
        int lo = 0, hi = days.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (string.CompareOrdinal(days[m], day) < 0) lo = m + 1; else hi = m; }
        return lo < days.Count && days[lo] == day;
    }
}
