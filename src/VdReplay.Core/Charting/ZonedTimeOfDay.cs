namespace VdReplay.Core.Charting;

/// <summary>
/// Godzina dnia w strefie (z DST) → kolejne / poprzednie wystąpienie w UTC. Jedna implementacja dla „Jump” (własne cele skoku) i własnych separatorów wykresu.
/// Dni tygodnia liczone w strefie celu (maska: bit 0 = poniedziałek … bit 6 = niedziela), więc weekend pomijany jest tam, gdzie godzina jest podana.
/// Godzina z luki wiosennej = godzinę później, z podwójnej jesiennej = wcześniejsze wystąpienie (jak <see cref="MarketTime.FromZone"/>).
/// </summary>
public static class ZonedTimeOfDay
{
    /// <summary>Poniedziałek–piątek.</summary>
    public const int Weekdays = 0b0011111;
    public const int AllDays = 0b1111111;
    public const int None = -1;

    public static int Bit(DayOfWeek d) => 1 << (((int)d + 6) % 7);

    /// <summary>Wystąpienie dnia <paramref name="day"/> (czas ścienny w strefie) jako sekundy epoch UTC albo <see cref="long.MinValue"/>, gdy dzień jest poza maską.</summary>
    private static long At(DateTime day, int minuteOfDay, TimeZoneInfo tz, int days)
    {
        if ((days & Bit(day.DayOfWeek)) == 0) return long.MinValue;
        return MarketTime.FromZone(day.AddMinutes(minuteOfDay), tz);
    }

    private static DateTime LocalDay(long sec, TimeZoneInfo tz) => MarketTime.ToZone(sec, tz).Date;

    /// <summary>Najbliższe wystąpienie ściśle po <paramref name="afterSec"/> (s epoch UTC); <see cref="long.MinValue"/>, gdy maska dni jest pusta.</summary>
    public static long NextUtc(long afterSec, int minuteOfDay, TimeZoneInfo tz, int days = Weekdays)
    {
        if ((days & AllDays) == 0) return long.MinValue;
        var day = LocalDay(afterSec, tz).AddDays(-1);   // dzień wcześniej: bezpiecznik przy zmianie czasu
        for (var k = 0; k < 10; k++)
        {
            var t = At(day.AddDays(k), minuteOfDay, tz, days);
            if (t != long.MinValue && t > afterSec) return t;
        }
        return long.MinValue;
    }

    /// <summary>Najbliższe wystąpienie ściśle przed <paramref name="beforeSec"/>; <see cref="long.MinValue"/>, gdy maska dni jest pusta.</summary>
    public static long PrevUtc(long beforeSec, int minuteOfDay, TimeZoneInfo tz, int days = Weekdays)
    {
        if ((days & AllDays) == 0) return long.MinValue;
        var day = LocalDay(beforeSec, tz).AddDays(1);
        for (var k = 0; k < 10; k++)
        {
            var t = At(day.AddDays(-k), minuteOfDay, tz, days);
            if (t != long.MinValue && t < beforeSec) return t;
        }
        return long.MinValue;
    }

    /// <summary>Wszystkie wystąpienia w [<paramref name="fromSec"/>, <paramref name="toSec"/>] rosnąco, dopisane do <paramref name="into"/> (lista używana ponownie — bez alokacji co klatkę).</summary>
    public static void Occurrences(long fromSec, long toSec, int minuteOfDay, TimeZoneInfo tz, int days, List<long> into)
    {
        if ((days & AllDays) == 0 || toSec < fromSec) return;
        var day = LocalDay(fromSec, tz).AddDays(-1);
        var end = LocalDay(toSec, tz).AddDays(1);
        for (; day <= end; day = day.AddDays(1))
        {
            var t = At(day, minuteOfDay, tz, days);
            if (t != long.MinValue && t >= fromSec && t <= toSec) into.Add(t);
        }
    }
}
