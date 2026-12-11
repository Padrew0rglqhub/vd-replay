using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Trading;

/// <summary>Źródło cen underlyingu: ticki (pliki dni) i M1 (fallback tam, gdzie ticków brak lub nie ma ich w pamięci).</summary>
public sealed record SimSource(ITickDayProvider? Ticks, M1Bar[] M1, long TickStartUs);

/// <summary>
/// Karmi <see cref="SimBroker"/> cenami w miarę ruchu kursora replaya. Do przodu: każdy tick z (poprzedni T, nowy T] po kolei (wiele
/// underlyingów — scalone po czasie, żeby dziennik brokera był monotoniczny); bez ticków — całe świece M1 zamknięte w tym przedziale
/// (konserwatywnie). Gdy żaden underlying nie ma zleceń ani pozycji, ustawia tylko ostatnią cenę (tanio, bez iteracji po tickach).
/// Do tyłu: cofa konto do T i ustawia ceny z chwili T.
/// </summary>
public sealed class SimFeed(SimBroker broker, Func<string, SimSource?> source)
{
    private readonly record struct Ev(long Us, double Price, int Bar);

    public SimBroker Broker { get; } = broker;
    /// <summary>Do tej chwili (µs, włącznie) ceny zostały podane brokerowi.</summary>
    public long FedUs { get; private set; } = long.MinValue;
    /// <summary>Liczba ticków/świec podanych w ostatnim <see cref="SyncTo"/> (diagnostyka, testy).</summary>
    public int LastFedEvents { get; private set; }

    /// <summary>Start (otwarcie sesji): ceny z chwili <paramref name="us"/>, bez dopasowania zleceń; konto przycięte do T.</summary>
    public void Reset(long us, IEnumerable<string> underlyings)
    {
        Broker.Rewind(us);
        FedUs = us;
        SetMarks(us, underlyings);
        Broker.SetClock(us);
    }

    /// <summary>Doprowadza brokera do kursora <paramref name="us"/>. <paramref name="underlyings"/> = symbole wykresów (ceny dla panelu).</summary>
    public void SyncTo(long us, IEnumerable<string> underlyings)
    {
        LastFedEvents = 0;
        var all = underlyings.Concat(Broker.Trades.Select(t => Broker.Spec(t.Symbol).Underlying))
                             .Concat(Broker.Orders.Select(o => Broker.Spec(o.Symbol).Underlying))
                             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (FedUs == long.MinValue || us < FedUs)
        {
            Reset(us, all);
            return;
        }
        if (us == FedUs) return;
        var active = Active();
        if (active.Count > 0) Feed(FedUs, us, active);
        FedUs = us;
        SetMarks(us, all);
        Broker.SetClock(us);
    }

    private List<string> Active() =>
        Broker.Trades.Select(t => Broker.Spec(t.Symbol).Underlying).Concat(Broker.Orders.Select(o => Broker.Spec(o.Symbol).Underlying))
              .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void Feed(long from, long to, List<string> active)
    {
        var srcs = active.Select(u => (U: u, S: source(u))).Where(x => x.S is not null).ToList();
        if (srcs.Count == 1)
        {
            var (u, s) = srcs[0];
            foreach (var e in Events(s!, from, to))
            {
                Apply(u, s!, e);
                if (!HasWork(u)) break;
            }
            return;
        }
        var q = new PriorityQueue<(string U, SimSource S, IEnumerator<Ev> E), long>();
        foreach (var (u, s) in srcs) { var en = Events(s!, from, to).GetEnumerator(); if (en.MoveNext()) q.Enqueue((u, s!, en), Key(en.Current)); }
        while (q.TryDequeue(out var it, out _))
        {
            Apply(it.U, it.S, it.E.Current);
            if (Active().Count == 0) break;
            if (it.E.MoveNext()) q.Enqueue(it, Key(it.E.Current));
        }
    }

    private static long Key(Ev e) => e.Us;

    private bool HasWork(string u)
    {
        foreach (var t in Broker.Trades) if (string.Equals(Broker.Spec(t.Symbol).Underlying, u, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var o in Broker.Orders) if (string.Equals(Broker.Spec(o.Symbol).Underlying, u, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void Apply(string u, SimSource s, Ev e)
    {
        LastFedEvents++;
        if (e.Bar >= 0) Broker.OnBar(u, in s.M1[e.Bar]);
        else Broker.OnTick(u, e.Us, e.Price);
    }

    /// <summary>Zdarzenia z (from, to]: ticki albo świece M1 (czas zdarzenia świecy = jej koniec).</summary>
    private static IEnumerable<Ev> Events(SimSource s, long from, long to)
    {
        var ts = s.TickStartUs;
        if (from < ts || s.Ticks is null)
        {
            var lim = s.Ticks is null ? to : Math.Min(to, ts);
            foreach (var e in Bars(s.M1, from, lim)) yield return e;
            if (s.Ticks is null || to <= ts) yield break;
            from = ts - 1;
        }
        var days = s.Ticks.Days;
        var first = LowerBound(days, ReplayEngine.UtcDay(from + 1));
        for (var i = first; i < days.Count; i++)
        {
            var d = days[i];
            var dayStart = DayStartUs(d);
            if (dayStart > to) break;
            var dayEnd = dayStart + 86_400_000_000L;
            if (s.Ticks.TryGet(d, out var td))
            {
                var tt = td.TimeUs; var n = td.Count;
                for (var k = UpperBound(tt, n, from); k < n && tt[k] <= to; k++) yield return new Ev(tt[k], td.Price[k], -1);
            }
            else
            {
                foreach (var e in Bars(s.M1, Math.Max(from, dayStart - 1), Math.Min(to, dayEnd))) yield return e;
            }
        }
    }

    /// <summary>Świece, których koniec leży w (from, to].</summary>
    private static IEnumerable<Ev> Bars(M1Bar[] m1, long from, long to)
    {
        // koniec świecy = (Time + 60) s; szukamy pierwszej z końcem > from
        var lo = 0; var hi = m1.Length;
        while (lo < hi) { var mid = (lo + hi) >> 1; if ((m1[mid].Time + 60) * 1_000_000L <= from) lo = mid + 1; else hi = mid; }
        for (var i = lo; i < m1.Length; i++)
        {
            var end = (m1[i].Time + 60) * 1_000_000L;
            if (end > to) yield break;
            yield return new Ev(end, m1[i].Close, i);
        }
    }

    private void SetMarks(long us, IEnumerable<string> underlyings)
    {
        foreach (var u in underlyings)
        {
            var s = source(u);
            if (s is not null && LastPrice(s, us) is { } p) Broker.SetMark(u, p.Price, p.Us);
        }
    }

    /// <summary>Ostatnia cena znana w chwili <paramref name="us"/>: ostatni tick &lt;= T (dzień w pamięci) albo zamknięcie ostatniej pełnej świecy M1.</summary>
    public static (double Price, long Us)? LastPrice(SimSource s, long us)
    {
        if (s.Ticks is not null && us >= s.TickStartUs)
        {
            var days = s.Ticks.Days;
            var i = LowerBound(days, ReplayEngine.UtcDay(us));
            if (i == days.Count || string.CompareOrdinal(days[i], ReplayEngine.UtcDay(us)) > 0) i--;
            for (var k = 0; k < 2 && i >= 0; k++, i--)
            {
                if (!s.Ticks.TryGet(days[i], out var td)) break;
                var j = UpperBound(td.TimeUs, td.Count, us) - 1;
                if (j >= 0) return (td.Price[j], td.TimeUs[j]);
            }
        }
        var m1 = s.M1;
        var lo = 0; var hi = m1.Length;
        while (lo < hi) { var mid = (lo + hi) >> 1; if ((m1[mid].Time + 60) * 1_000_000L <= us) lo = mid + 1; else hi = mid; }
        return lo > 0 ? (m1[lo - 1].Close, (m1[lo - 1].Time + 60) * 1_000_000L) : null;
    }

    private static long DayStartUs(string day) =>
        (DateTime.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal)
         - Charting.MarketTime.Epoch).Ticks / 10;

    private static int LowerBound(IReadOnlyList<string> days, string day)
    {
        int lo = 0, hi = days.Count;
        while (lo < hi) { var mid = (lo + hi) >> 1; if (string.CompareOrdinal(days[mid], day) < 0) lo = mid + 1; else hi = mid; }
        return lo;
    }

    /// <summary>Pierwszy indeks z czasem &gt; us.</summary>
    private static int UpperBound(long[] tt, int n, long us)
    {
        int lo = 0, hi = n;
        while (lo < hi) { var mid = (lo + hi) >> 1; if (tt[mid] <= us) lo = mid + 1; else hi = mid; }
        return lo;
    }
}
