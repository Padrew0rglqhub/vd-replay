using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Replay;

/// <summary>
/// Dzień handlowy (dla wyboru startu sesji): zaczyna się o 18:00 America/New_York dnia poprzedniego (ETH), więc start dnia D
/// to 18:00 NY z D-1 (dla poniedziałku — niedziela 18:00 NY). Dostępne dni: pon–pt z plikiem ticków tej doby UTC (albo, przed erą ticków,
/// z co najmniej <see cref="MinLegacyBars"/> minutami M1 w oknie dnia) i ze startem w zakresie cache.
/// </summary>
public static class SessionDays
{
    /// <summary>Próg minut M1, by dzień sprzed ery ticków uznać za dzień z danymi (odsiewa kikuty świąt).</summary>
    public const int MinLegacyBars = 60;

    private static readonly TimeSpan SessionOpenNy = TimeSpan.FromHours(18);

    /// <summary>Dzień handlowy chwili (epoch s): od 18:00 NY należy już do następnej daty.</summary>
    public static DateOnly TradingDay(long epochSeconds) =>
        DateOnly.FromDateTime(MarketTime.ToNewYork(epochSeconds).AddHours(6));

    /// <summary>Start dnia handlowego, µs epoch UTC: 18:00 NY dnia poprzedniego (z uwzględnieniem DST w USA).</summary>
    public static long StartUs(DateOnly tradingDay)
    {
        var local = DateTime.SpecifyKind(tradingDay.AddDays(-1).ToDateTime(TimeOnly.MinValue) + SessionOpenNy, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.NewYork);
        return (utc - MarketTime.Epoch).Ticks / 10;
    }

    public static bool IsWeekday(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>Dni handlowe do wyboru. <paramref name="tickDays"/>: nazwy plików dni (yyyy-MM-dd, doba UTC); <paramref name="legacyDays"/>: dni z M1 sprzed ery ticków.</summary>
    public static SortedSet<DateOnly> Available(IEnumerable<string> tickDays, IEnumerable<DateOnly> legacyDays, long firstSec, long lastSec)
    {
        var res = new SortedSet<DateOnly>();
        long first = firstSec * 1_000_000L, last = lastSec * 1_000_000L;
        void Add(DateOnly d)
        {
            if (!IsWeekday(d)) return;
            var s = StartUs(d);
            if (s >= first && s <= last) res.Add(d);
        }
        foreach (var t in tickDays)
            if (DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) Add(d);
        foreach (var d in legacyDays) Add(d);
        return res;
    }

    /// <summary>Domyślny dzień: ostatni dzień z danymi minus <paramref name="daysBack"/> dni, przesunięty do najbliższego dostępnego (wstecz, a gdy brak — do pierwszego).</summary>
    public static DateOnly? DefaultDay(SortedSet<DateOnly> avail, int daysBack = 14)
    {
        if (avail.Count == 0) return null;
        var target = avail.Max.AddDays(-daysBack);
        DateOnly? best = null;
        foreach (var d in avail) { if (d <= target) best = d; else break; }
        return best ?? avail.Min;
    }

    /// <summary>Dni handlowe symbolu z dysku: pliki ticków + dni M1 sprzed ery ticków (z cache). Pusty zbiór = brak cache.</summary>
    public static SortedSet<DateOnly> Load(string archiveRoot, string cacheDir, Instrument inst)
    {
        var info = M1Cache.ReadInfo(M1Cache.BinPath(cacheDir, inst.DataName));
        var tickNames = CacheBuilder.ListDays(inst.TickDir(archiveRoot)).Select(d => d.Day).ToList();
        // brak cache M1 (świeżo pobrane / zaimportowane dane, wykres jeszcze nie otwierany): dni z nazw plików ticków — cache zbuduje się przy otwarciu sesji
        if (info is not { Count: > 0 } i) return Available(tickNames, [], long.MinValue / 2_000_000, long.MaxValue / 2_000_000);
        var state = M1Cache.ReadState(M1Cache.StatePath(cacheDir, inst.DataName));
        long firstTick = state is not null && state.FirstTickTime != long.MaxValue ? state.FirstTickTime : i.FirstTime;
        var legacy = new List<DateOnly>();
        if (firstTick > i.FirstTime)
        {
            var bars = M1Cache.ReadRange(M1Cache.BinPath(cacheDir, inst.DataName), i.FirstTime, firstTick);
            if (bars is not null) legacy = LegacyDays(bars.Select(b => b.Time));
        }
        var res = Available(tickNames, legacy, i.FirstTime, i.LastTime);
        // pliki dopisane po zbudowaniu cache (Update / import / pobieranie) — też dostępne; cache dobuduje się przy otwarciu
        var newer = tickNames.Where(t => DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && StartUs(d) > i.LastTime * 1_000_000L);
        res.UnionWith(Available(newer, [], long.MinValue / 2_000_000, long.MaxValue / 2_000_000));
        return res;
    }

    /// <summary>Dni handlowe, w których jest co najmniej <see cref="MinLegacyBars"/> minut M1.</summary>
    public static List<DateOnly> LegacyDays(IEnumerable<long> minuteTimes)
    {
        var counts = new Dictionary<DateOnly, int>();
        foreach (var t in minuteTimes) { var d = TradingDay(t); counts[d] = counts.GetValueOrDefault(d) + 1; }
        return counts.Where(kv => kv.Value >= MinLegacyBars).Select(kv => kv.Key).ToList();
    }
}
