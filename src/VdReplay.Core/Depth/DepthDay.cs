namespace VdReplay.Core.Depth;

/// <summary>Jeden poziom księgi: cena, łączny rozmiar (kontrakty) i liczba zleceń (0 = nieznana).</summary>
public readonly record struct DepthLevel(double Price, int Size, int Orders);

/// <summary>Stan księgi na czas t: migawka z chwili <see cref="SnapshotUs"/> (≤ t). Bidy malejąco po cenie, aski rosnąco.</summary>
public sealed record DepthBook(long TimeUs, long SnapshotUs, DepthLevel[] Bids, DepthLevel[] Asks)
{
    public double? BestBid => Bids.Length > 0 ? Bids[0].Price : null;
    public double? BestAsk => Asks.Length > 0 ? Asks[0].Price : null;
}

/// <summary>
/// Nagrana księga jednego symbolu w jednej dobie UTC: migawki (wszystkie wiersze z tym samym czasem), indeks czasowy i luki.
/// Pamięć: 11 B na wiersz (cena float, rozmiar int, zlecenia short, strona byte) + 12 B na migawkę — dzień RTH MNQ (3,7 mln wierszy) ≈ 42 MB.
/// Stan na czas t = ostatnia migawka ≤ t, o ile nie leży w luce i nie jest starsza niż <see cref="MaxHoldUs"/> (inaczej księga jest pusta — nie ciągniemy starego stanu).
/// </summary>
public sealed class DepthDay
{
    /// <summary>Najdłużej trzymany stan bez nowej migawki (nagrywarka daje co ~0,25 s, czasem z przerwami 1–3 s); dłużej = luka.</summary>
    public const long DefaultMaxHoldUs = 3_000_000;

    public string Symbol { get; }
    public DateOnly Day { get; }
    /// <summary>Czasy migawek (µs UTC), rosnąco.</summary>
    public long[] Times { get; }
    /// <summary>Wiersze migawki i: [Start[i], Start[i+1]); bidy w [Start[i], AskStart[i]), aski w [AskStart[i], Start[i+1]).</summary>
    public int[] Start { get; }
    public int[] AskStart { get; }
    public float[] Price { get; }
    public int[] Size { get; }
    public short[] Orders { get; }
    /// <summary>Luki z pliku (od, do) w µs UTC — w nich księga jest pusta.</summary>
    public (long From, long To)[] Gaps { get; }
    public long MaxHoldUs { get; init; } = DefaultMaxHoldUs;

    public DepthDay(string symbol, DateOnly day, long[] times, int[] start, int[] askStart, float[] price, int[] size, short[] orders, (long, long)[] gaps)
    {
        Symbol = symbol; Day = day; Times = times; Start = start; AskStart = askStart; Price = price; Size = size; Orders = orders;
        Gaps = [.. gaps.OrderBy(g => g.Item1)];
    }

    public int Count => Times.Length;
    public int Rows => Start.Length == 0 ? 0 : Start[^1];
    public long FirstUs => Times.Length > 0 ? Times[0] : 0;
    public long LastUs => Times.Length > 0 ? Times[^1] : 0;
    /// <summary>Przybliżone zużycie pamięci tablic (bajty).</summary>
    public long Bytes => (long)Rows * 11 + (long)Count * 16;

    /// <summary>Indeks ostatniej migawki o czasie ≤ t (wyszukiwanie binarne); -1 = przed pierwszą.</summary>
    public int IndexAt(long tUs)
    {
        int lo = 0, hi = Times.Length;
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (Times[mid] <= tUs) lo = mid + 1; else hi = mid; }
        return lo - 1;
    }

    /// <summary>Pierwsza migawka o czasie ≥ t.</summary>
    public int LowerBound(long tUs)
    {
        int lo = 0, hi = Times.Length;
        while (lo < hi) { var mid = (lo + hi) >>> 1; if (Times[mid] < tUs) lo = mid + 1; else hi = mid; }
        return lo;
    }

    public bool InGap(long tUs)
    {
        foreach (var (f, t) in Gaps) { if (tUs < f) return false; if (tUs <= t) return true; }
        return false;
    }

    /// <summary>Migawka ważna na czas t albo -1 (przed danymi, w luce, stan starszy niż <see cref="MaxHoldUs"/>).</summary>
    public int ValidAt(long tUs)
    {
        var i = IndexAt(tUs);
        if (i < 0 || tUs - Times[i] > MaxHoldUs || InGap(tUs)) return -1;
        return i;
    }

    /// <summary>Czy migawka i (czas jej trwania do następnej) jest ważna sama w sobie: nie w luce.</summary>
    public bool SnapshotValid(int i) => i >= 0 && i < Times.Length && !InGap(Times[i]);

    /// <summary>Stan księgi na czas t (top <paramref name="levels"/> poziomów na stronę); null = brak stanu (pusto).</summary>
    public DepthBook? At(long tUs, int levels = int.MaxValue)
    {
        var i = ValidAt(tUs);
        if (i < 0) return null;
        return Book(i, tUs, levels);
    }

    public DepthBook Book(int i, long tUs, int levels = int.MaxValue)
    {
        var nb = Math.Min(levels, AskStart[i] - Start[i]);
        var na = Math.Min(levels, Start[i + 1] - AskStart[i]);
        var b = new DepthLevel[Math.Max(0, nb)]; var a = new DepthLevel[Math.Max(0, na)];
        for (var k = 0; k < b.Length; k++) { var r = Start[i] + k; b[k] = new(Price[r], Size[r], Orders[r]); }
        for (var k = 0; k < a.Length; k++) { var r = AskStart[i] + k; a[k] = new(Price[r], Size[r], Orders[r]); }
        return new DepthBook(tUs, Times[i], b, a);
    }
}
