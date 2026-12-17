using VdReplay.Core.Charting;

namespace VdReplay.Core.OrderFlow;

/// <summary>Okresy profili Left/Right (lista jak w Volume Analysis settings).</summary>
public enum VaPeriod
{
    Min15, Min30, Hour1, Today, Yesterday, CurrentWeek, PreviousWeek, CurrentMonth, PreviousMonth, FullChartRange, VisibleRange,
    /// <summary>Dopisane na końcu: zapisy ustawień trzymają numer, więc stare wartości się nie przesuwają.</summary>
    CurrentSession,
}

/// <summary>Jednostka okresu (Step profile, VWAP): Minutes … Years.</summary>
public enum VaUnit { Minutes, Hours, Days, Weeks, Months, Years }

/// <summary>
/// Granice okresów. Minuty i godziny: wielokrotności okresu od epoki UTC (4 h = 00/04/08/12/16/20 UTC). Dni, tygodnie, miesiące, lata:
/// dzień handlowy jak w świecach (od 18:00 czasu NY, pon = niedziela 18:00), tydzień od poniedziałku, miesiąc/rok od 1. dnia.
/// </summary>
public static class VaPeriods
{
    private const int DayShift = 6 * 3600;

    public static long Floor(long a, long b) { var q = a / b; return (a % b != 0 && a < 0) ? q - 1 : q; }

    private static long Offset(long sec) => (long)MarketTime.NewYork.GetUtcOffset(MarketTime.ToUtc(sec)).TotalSeconds;

    /// <summary>„Przesunięty” czas lokalny NY: dzień handlowy = pełna doba kalendarzowa tego czasu.</summary>
    private static DateTime Shifted(long sec) => MarketTime.Epoch.AddSeconds(sec + Offset(sec) + DayShift);

    private static long FromShifted(DateTime s)
    {
        var local = s.AddSeconds(-DayShift);
        var off = (long)MarketTime.NewYork.GetUtcOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified)).TotalSeconds;
        return (long)(local - MarketTime.Epoch).TotalSeconds - off;
    }

    public static long Length(VaUnit u, int v) => u switch { VaUnit.Minutes => v * 60L, VaUnit.Hours => v * 3600L, _ => 0 };

    /// <summary>Początek okresu zawierającego czas <paramref name="sec"/>.</summary>
    public static long Start(long sec, VaUnit unit, int value)
    {
        value = Math.Max(1, value);
        if (unit is VaUnit.Minutes or VaUnit.Hours) { var len = Length(unit, value); return Floor(sec, len) * len; }
        var s = Shifted(sec);
        DateTime st;
        switch (unit)
        {
            case VaUnit.Days:
            {
                var dn = Floor((long)(s.Date - MarketTime.Epoch).TotalDays, 1);
                st = MarketTime.Epoch.AddDays(Floor(dn, value) * value);
                break;
            }
            case VaUnit.Weeks: st = s.Date.AddDays(-(((int)s.DayOfWeek + 6) % 7)); break;
            case VaUnit.Months: st = new DateTime(s.Year, (s.Month - 1) / value * value + 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
            default: st = new DateTime(s.Year - (s.Year - 1970) % value, 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
        }
        return FromShifted(DateTime.SpecifyKind(st, DateTimeKind.Utc));
    }

    /// <summary>Początek następnego okresu po okresie zaczynającym się w <paramref name="start"/>.</summary>
    public static long Next(long start, VaUnit unit, int value)
    {
        value = Math.Max(1, value);
        if (unit is VaUnit.Minutes or VaUnit.Hours) return start + Length(unit, value);
        var s = Shifted(start + 6 * 3600);   // środek doby (pewnie ta sama doba handlowa)
        var d = s.Date;
        var n = unit switch
        {
            VaUnit.Days => d.AddDays(value), VaUnit.Weeks => d.AddDays(7 * value), VaUnit.Months => d.AddMonths(value), _ => d.AddYears(value),
        };
        return FromShifted(DateTime.SpecifyKind(n, DateTimeKind.Utc));
    }

    public static string Label(VaUnit unit, int value) => $"{value} {(value == 1 ? unit.ToString().TrimEnd('s') : unit.ToString())}".ToLowerInvariant();

    public static string Label(VaPeriod p) => p switch
    {
        VaPeriod.Min15 => "15 minutes", VaPeriod.Min30 => "30 minutes", VaPeriod.Hour1 => "1 hour", VaPeriod.Today => "Today", VaPeriod.Yesterday => "Yesterday",
        VaPeriod.CurrentWeek => "Current week", VaPeriod.PreviousWeek => "Previous week", VaPeriod.CurrentMonth => "Current month", VaPeriod.PreviousMonth => "Previous month",
        VaPeriod.FullChartRange => "Full chart range", VaPeriod.CurrentSession => "Current session", _ => "Visible range",
    };

    /// <summary>
    /// Koniec „ostatnich danych” wykresu = odniesienie okresów Left/Right (jedno dla obu stron, niezależne od przewijania i zoomu):
    /// koniec ostatniej świecy wykresu, a w replayu najwyżej koniec minuty kursora T (okres liczy się „do teraz”, ticki &gt; T i tak są odcięte).
    /// </summary>
    public static long Reference(long lastCandleEndSec, long? replayCursorMinuteSec) =>
        replayCursorMinuteSec is { } m ? Math.Min(lastCandleEndSec, m + 60) : lastCandleEndSec;

    /// <summary>
    /// Zakres czasu [from, to) okresu profilu bocznego. <paramref name="refSec"/> = <see cref="Reference"/> (ten sam dla Left i Right),
    /// <paramref name="chartStart"/> = pierwsza świeca wykresu. <paramref name="visFrom"/>/<paramref name="visTo"/> (widoczny zakres) liczą się TYLKO dla <see cref="VaPeriod.VisibleRange"/>; <paramref name="sessionStart"/> (<see cref="VaSessions.CurrentSessionStart"/>) tylko dla <see cref="VaPeriod.CurrentSession"/>.
    /// </summary>
    public static (long From, long To) Range(VaPeriod p, long refSec, long chartStart, long visFrom, long visTo, long? sessionStart = null)
    {
        switch (p)
        {
            case VaPeriod.Min15: return (refSec - 15 * 60, refSec);
            case VaPeriod.Min30: return (refSec - 30 * 60, refSec);
            case VaPeriod.Hour1: return (refSec - 3600, refSec);
            case VaPeriod.Today: return (Start(refSec - 1, VaUnit.Days, 1), refSec);
            case VaPeriod.Yesterday:
            {
                var td = Start(refSec - 1, VaUnit.Days, 1);
                var prev = PreviousTradingDay(td);
                return (prev, Next(prev, VaUnit.Days, 1));
            }
            case VaPeriod.CurrentWeek: return (Start(refSec - 1, VaUnit.Weeks, 1), refSec);
            case VaPeriod.PreviousWeek: { var w = Start(refSec - 1, VaUnit.Weeks, 1); var pw = Start(w - 1, VaUnit.Weeks, 1); return (pw, w); }
            case VaPeriod.CurrentMonth: return (Start(refSec - 1, VaUnit.Months, 1), refSec);
            case VaPeriod.PreviousMonth: { var m = Start(refSec - 1, VaUnit.Months, 1); return (Start(m - 1, VaUnit.Months, 1), m); }
            case VaPeriod.FullChartRange: return (chartStart, refSec);
            case VaPeriod.CurrentSession: return (sessionStart ?? Start(refSec - 1, VaUnit.Days, 1), refSec);
            default: return (visFrom, visTo);
        }
    }

    /// <summary>Poprzedni dzień handlowy (pomija sobotę i niedzielę: dzień handlowy sob/nie nie istnieje).</summary>
    public static long PreviousTradingDay(long dayStart)
    {
        var p = Start(dayStart - 1, VaUnit.Days, 1);
        for (var i = 0; i < 3; i++)
        {
            var dow = Shifted(p + 6 * 3600).DayOfWeek;
            if (dow is DayOfWeek.Saturday or DayOfWeek.Sunday) p = Start(p - 1, VaUnit.Days, 1); else break;
        }
        return p;
    }
}
