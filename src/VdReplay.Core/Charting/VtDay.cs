using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

/// <summary>
/// Dzień handlowy świec V/T: klucz = numer dnia (ETH: dzień kończący się o 18:00 NY, RTH: dzień kalendarzowy NY) i jego okno czasu w UTC.
/// Świeca V/T nigdy nie przekracza granicy dnia, więc dni są niezależne — można je budować, zapamiętywać i doczytywać osobno
/// (składanie dni daje dokładnie ten sam wynik co ciągłe budowanie przez <see cref="TickCandleBuilder"/>).
/// </summary>
public static class VtDay
{
    private const int DayStartShift = 6 * 3600;   // 18:00 NY -> 00:00 „dnia handlowego”

    /// <summary>Klucz dnia handlowego dla chwili <paramref name="timeUs"/> (µs, epoch UTC); taki sam jak liczy <see cref="TickCandleBuilder"/>.</summary>
    public static long KeyOf(long timeUs, bool rth)
    {
        var sec = FloorDiv(timeUs, 1_000_000L);
        var local = sec + (long)MarketTime.NewYork.GetUtcOffset(MarketTime.ToUtc(sec)).TotalSeconds;
        return FloorDiv(rth ? local : local + DayStartShift, 86400);
    }

    /// <summary>Data kalendarzowa (NY) dnia o kluczu <paramref name="key"/>; ETH: dzień, w którym sesja się kończy.</summary>
    public static DateTime DateOf(long key) => MarketTime.Epoch.AddDays(key).Date;

    /// <summary>Okno ticków dnia [start, end) w µs UTC: ETH 18:00 NY dzień wcześniej – 18:00 NY; RTH otwarcie – zamknięcie sesji instrumentu.</summary>
    public static (long StartUs, long EndUs) Window(long key, bool rth, Instrument inst)
    {
        var d = DateTime.SpecifyKind(DateOf(key), DateTimeKind.Unspecified);
        DateTime a, b;
        if (rth) { a = d + inst.RthOpen; b = d + inst.RthClose; }
        else { a = d.AddDays(-1).AddHours(18); b = d.AddHours(18); }
        return (MarketTime.FromZone(a, MarketTime.NewYork) * 1_000_000L, MarketTime.FromZone(b, MarketTime.NewYork) * 1_000_000L);
    }

    /// <summary>Dni UTC (yyyy-MM-dd) pokrywające okno [startUs, endUs).</summary>
    public static IEnumerable<string> UtcDays(long startUs, long endUs)
    {
        var d = MarketTime.Epoch.AddTicks(startUs * 10).Date;
        var last = MarketTime.Epoch.AddTicks((endUs - 1) * 10).Date;
        for (; d <= last; d = d.AddDays(1)) yield return d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && a < 0) ? q - 1 : q; }
}

/// <summary>
/// Gotowe świece jednego dnia handlowego (komplet: zamknięte + krótsza ostatnia) z czasami otwarcia/zamknięcia w µs i order flow każdej świecy
/// (<see cref="Bars"/>: poziomy cena × kupno/sprzedaż). Niezmienne po zbudowaniu.
/// </summary>
public sealed class TickCandleDay
{
    public TickCandleDay(long dayKey, Candle[] items, long[] openUs, long[] closeUs, OrderFlow.FootprintBar[]? bars = null)
    {
        DayKey = dayKey; Items = items; OpenUs = openUs; CloseUs = closeUs;
        Bars = bars ?? Enumerable.Range(0, items.Length).Select(i => new OrderFlow.FootprintBar { Time = items[i].Time }).ToArray();
        if (Bars.Length != items.Length) throw new ArgumentException("One footprint bar per candle expected.", nameof(bars));
        var n = 0L; foreach (var b in Bars) n += b.Levels.Length;
        LevelCount = n;
    }

    public long DayKey { get; }
    public Candle[] Items { get; }
    public long[] OpenUs { get; }
    public long[] CloseUs { get; }
    public OrderFlow.FootprintBar[] Bars { get; }
    public int Count => Items.Length;
    /// <summary>Łączna liczba poziomów cen wszystkich świec (waga w pamięci podręcznej).</summary>
    public long LevelCount { get; }
}
