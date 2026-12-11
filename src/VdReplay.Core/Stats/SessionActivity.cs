using System.Globalization;
using System.Text.Json.Serialization;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Stats;

/// <summary>
/// Śledzenie aktywności sesji (e7g), zapisywane w session.json (pole <c>Activity</c>; brak w starych plikach = null = brak historii):
/// czas w backteście per dzień kalendarzowy (lokalnie), zakresy rynku, przez które przeszedł kursor replaya (scalone — cofnięcie
/// i ponowne przejście nie liczy się drugi raz) i ticki przerobione per symbol (tylko w nowym, jeszcze niewidzianym zakresie).
/// </summary>
public sealed class SessionActivity
{
    public int Version { get; set; } = 1;
    /// <summary>Sekundy aktywnego backtestu per dzień kalendarzowy usera („yyyy-MM-dd”, czas lokalny komputera).</summary>
    public Dictionary<string, double> Days { get; set; } = [];
    /// <summary>Zakresy czasu rynku [od, do) w µs epoch UTC, posortowane i rozłączne.</summary>
    public List<long[]> Covered { get; set; } = [];
    /// <summary>Ticki przerobione per symbol (NQ, ES…).</summary>
    public Dictionary<string, long> Ticks { get; set; } = [];
    /// <summary>Sesja sprzed e7g: przy pierwszym otwarciu zakres [start, kursor] wpisany jako SZACUNEK (czas w backteście i ticki liczone dopiero od tej chwili).</summary>
    public bool Seeded { get; set; }

    /// <summary>Historia dla sesji sprzed e7g: dotychczasowy zakres [start, kursor] jako szacunek.</summary>
    public static SessionActivity SeedFrom(long startUs, long cursorUs)
    {
        var a = new SessionActivity { Seeded = true };
        a.AddCovered(startUs, Math.Max(startUs, cursorUs));
        return a;
    }

    [JsonIgnore] public double ActiveSec => Days.Values.Sum();
    [JsonIgnore] public long TotalTicks => Ticks.Values.Sum();

    /// <summary>Po wczytaniu: puste kolekcje zamiast null, zakresy poprawne i scalone.</summary>
    public SessionActivity Normalize()
    {
        Days ??= []; Ticks ??= [];
        var c = (Covered ?? []).Where(x => x is { Length: 2 } && x[1] > x[0]).Select(x => (x[0], x[1])).ToList();
        Covered = Merge(c).Select(x => new[] { x.Item1, x.Item2 }).ToList();
        return this;
    }

    /// <summary>Dolicza sekundy aktywności do dnia kalendarzowego <paramref name="localNow"/>.</summary>
    public void AddActive(DateTime localNow, double sec)
    {
        if (!(sec > 0) || !double.IsFinite(sec)) return;
        var k = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Days[k] = Days.GetValueOrDefault(k) + sec;
    }

    /// <summary>Kursor przeszedł do przodu z <paramref name="fromUs"/> do <paramref name="toUs"/>: dopisuje zakres i zwraca jego NOWE (jeszcze niewidziane) kawałki.</summary>
    public List<(long From, long To)> AddCovered(long fromUs, long toUs)
    {
        var fresh = new List<(long, long)>();
        if (toUs <= fromUs) return fresh;
        var cur = fromUs;
        foreach (var r in Covered)
        {
            if (r[1] <= cur) continue;
            if (r[0] >= toUs) break;
            if (r[0] > cur) fresh.Add((cur, r[0]));
            cur = Math.Max(cur, r[1]);
            if (cur >= toUs) break;
        }
        if (cur < toUs) fresh.Add((cur, toUs));
        if (fresh.Count == 0) return fresh;
        var all = Covered.Select(x => (x[0], x[1])).Append((fromUs, toUs)).ToList();
        Covered = Merge(all).Select(x => new[] { x.Item1, x.Item2 }).ToList();
        return fresh;
    }

    public void AddTicks(string symbol, long n) { if (n > 0) Ticks[symbol] = Ticks.GetValueOrDefault(symbol) + n; }

    /// <summary>Czas rynku przerobiony: część zakresów w godzinach otwarcia CME (<see cref="MarketHours"/>), w sekundach.</summary>
    [JsonIgnore] public double MarketSec => Covered.Sum(r => MarketHours.OpenSeconds(r[0], r[1]));

    /// <summary>Dni handlowe CME (indeks dnia, <see cref="MarketHours.TradingDay"/>), przez które przeszedł replay.</summary>
    public HashSet<long> MarketDays()
    {
        var s = new HashSet<long>();
        foreach (var r in Covered) MarketHours.AddOpenDays(r[0], r[1], s);
        return s;
    }

    private static List<(long, long)> Merge(List<(long A, long B)> l)
    {
        l.Sort((x, y) => x.A.CompareTo(y.A));
        var res = new List<(long, long)>();
        foreach (var (a, b) in l)
        {
            if (res.Count > 0 && a <= res[^1].Item2) res[^1] = (res[^1].Item1, Math.Max(res[^1].Item2, b));
            else res.Add((a, b));
        }
        return res;
    }
}

/// <summary>
/// Godziny otwarcia CME Globex w uproszczeniu (bez świąt): od niedzieli 18:00 do piątku 17:00 czasu Nowego Jorku,
/// z codzienną przerwą 17:00–18:00. Dzień handlowy kończy się o 17:00 NY (niedzielny wieczór należy do poniedziałku), jak w <c>SimStats.TradingDay</c>.
/// </summary>
public static class MarketHours
{
    public const long DayUs = 86_400_000_000L;

    /// <summary>Indeks dnia handlowego CME (dni od 1970-01-01; data dnia = data zamknięcia o 17:00 NY).</summary>
    public static long TradingDay(long us) => Trading.SimStats.TradingDay(us);

    /// <summary>Data dnia handlowego.</summary>
    public static DateOnly DateOf(long tradingDay) => DateOnly.FromDayNumber((int)tradingDay + 719162);

    /// <summary>Dzień handlowy daty (odwrotność <see cref="DateOf"/>).</summary>
    public static long DayOf(DateOnly d) => d.DayNumber - 719162;

    /// <summary>Pon–pt (dni handlowe CME; sobota i niedziela zamknięte).</summary>
    public static bool IsWeekday(long tradingDay) => DateOf(tradingDay).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>Otwarte okno dnia handlowego: [poprzedni dzień 18:00 NY, dzień 17:00 NY) w µs UTC.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, (long, long)> Windows = new();

    public static (long From, long To) OpenWindow(long tradingDay) => Windows.GetOrAdd(tradingDay, OpenWindowCore);

    private static (long From, long To) OpenWindowCore(long tradingDay)
    {
        var d = DateOf(tradingDay).ToDateTime(TimeOnly.MinValue);
        var from = MarketTime.FromZone(d.AddDays(-1).AddHours(18), MarketTime.NewYork) * 1_000_000L;
        var to = MarketTime.FromZone(d.AddHours(17), MarketTime.NewYork) * 1_000_000L;
        return (from, to);
    }

    /// <summary>Sekundy otwartego rynku w [<paramref name="fromUs"/>, <paramref name="toUs"/>).</summary>
    public static double OpenSeconds(long fromUs, long toUs)
    {
        if (toUs <= fromUs) return 0;
        double s = 0;
        for (var d = TradingDay(fromUs); d <= TradingDay(toUs) + 1; d++)
        {
            if (!IsWeekday(d)) continue;
            var (a, b) = OpenWindow(d);
            var lo = Math.Max(a, fromUs); var hi = Math.Min(b, toUs);
            if (hi > lo) s += (hi - lo) / 1e6;
        }
        return s;
    }

    /// <summary>Dopisuje dni handlowe, których otwarte okno nachodzi na zakres.</summary>
    public static void AddOpenDays(long fromUs, long toUs, ISet<long> days)
    {
        if (toUs <= fromUs) return;
        for (var d = TradingDay(fromUs); d <= TradingDay(toUs) + 1; d++)
        {
            if (!IsWeekday(d)) continue;
            var (a, b) = OpenWindow(d);
            if (Math.Min(b, toUs) > Math.Max(a, fromUs)) days.Add(d);
        }
    }
}

/// <summary>
/// Czas w backteście: zdarzenia aktywności (wejście od usera, klatki odtwarzania) — odstęp między kolejnymi zdarzeniami liczy się,
/// jeśli ≤ <see cref="MaxGapSec"/> (5 min); dłuższa przerwa nie liczy się wcale. <see cref="Break"/> (okno nieaktywne, koniec sesji) przerywa ciąg.
/// </summary>
public sealed class ActiveTimeCounter(double maxGapSec = 300)
{
    private double? _last;
    public double MaxGapSec { get; } = maxGapSec;

    /// <summary>Zdarzenie w chwili <paramref name="nowSec"/> (dowolny zegar monotoniczny); zwraca sekundy do doliczenia.</summary>
    public double Event(double nowSec)
    {
        var credit = _last is { } l && nowSec > l && nowSec - l <= MaxGapSec ? nowSec - l : 0;
        _last = nowSec;
        return credit;
    }

    public void Break() => _last = null;
}

/// <summary>Kolejne dni kalendarzowe z backtestem kończące się dziś (albo wczoraj, gdy dziś jeszcze nic): „streak”.</summary>
public static class Streak
{
    public static int Of(IEnumerable<DateOnly> days, DateOnly today)
    {
        var set = days.ToHashSet();
        var d = set.Contains(today) ? today : today.AddDays(-1);
        var n = 0;
        while (set.Contains(d)) { n++; d = d.AddDays(-1); }
        return n;
    }
}
