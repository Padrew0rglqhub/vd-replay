using VdReplay.Core.Charting;

namespace VdReplay.Core.Tpo;

/// <summary>
/// Podział świec na profile TPO (§7.1.6 pkt 1): profil co N minut/godzin/dni handlowych/tygodni/miesięcy albo — przy <see cref="TpoSettings.SplitSessions"/> —
/// osobno noc (18:00 NY → otwarcie RTH) i RTH (otwarcie → zamknięcie RTH; świece po zamknięciu są poza sesjami i nie wchodzą do profili).
/// Dzień handlowy jak świeca 1D: ETH od 18:00 NY dnia poprzedniego do 17:00 NY, RTH = godziny instrumentu. Strefa zawsze z DST. Czasy w sekundach epoki UTC.
/// </summary>
public sealed class TpoClock(TpoSettings s, SessionMode mode, Instrument inst)
{
    private static readonly TimeSpan EthOpenPrev = TimeSpan.FromHours(18), EthClose = TimeSpan.FromHours(17);
    private static readonly DateTime Monday0 = new(1969, 12, 29);
    private readonly bool _rth = mode == SessionMode.Rth;
    private readonly bool _split = s.SplitSessions && mode == SessionMode.Eth && s.BuildPeriod is TpoPeriod.Minute or TpoPeriod.Hour;
    private readonly TpoPeriod _p = s.ProfilePeriod;
    private readonly int _n = Math.Max(1, s.ProfileValue);
    private (DateTime Date, long Start, long End, long RthOpen, long RthClose) _day = (DateTime.MinValue, 0, 0, 0, 0);

    /// <summary>Profil, do którego należy świeca o początku <paramref name="t"/>: [from, to). false = świeca poza sesjami (pomijana).</summary>
    public bool TryKey(long t, out long from, out long to)
    {
        from = to = 0;
        var date = TradingDate(t);
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        var d = Day(date);
        if (_split)
        {
            if (t < d.RthOpen) { from = d.Start; to = d.RthOpen; return true; }
            if (t < d.RthClose) { from = d.RthOpen; to = d.RthClose; return true; }
            return false;
        }
        switch (_p)
        {
            case TpoPeriod.Minute or TpoPeriod.Hour:
            {
                long len = _n * (_p == TpoPeriod.Hour ? 3600L : 60L);
                var bucket = Math.Max(0, (t - d.Start) / len);
                from = d.Start + bucket * len; to = Math.Min(from + len, d.End);
                if (to <= from) to = from + len;
                return true;
            }
            case TpoPeriod.Day or TpoPeriod.Week:
            {
                var size = _n * (_p == TpoPeriod.Week ? 5 : 1);
                var g = FloorDiv(TradingDayNumber(date), size);
                from = Day(DateOfNumber(g * size)).Start; to = Day(DateOfNumber(g * size + size - 1)).End;
                return true;
            }
            default:
            {
                int m = date.Year * 12 + date.Month - 1;
                var g = (int)FloorDiv(m, _n) * _n;
                var first = new DateTime(g / 12, g % 12 + 1, 1);
                var lastMonth = g + _n - 1;
                var last = new DateTime(lastMonth / 12, lastMonth % 12 + 1, 1).AddMonths(1).AddDays(-1);
                while (first.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) first = first.AddDays(1);
                while (last.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) last = last.AddDays(-1);
                from = Day(first).Start; to = Day(last).End;
                return true;
            }
        }
    }

    /// <summary>Data dnia handlowego świecy (ETH: dzień kończący się o 17:00 NY; RTH: data NY).</summary>
    public DateTime TradingDate(long t)
    {
        var ny = MarketTime.ToNewYork(t);
        return (_rth ? ny : ny.AddHours(6)).Date;
    }

    /// <summary>Początek dnia handlowego <paramref name="date"/> (ETH 18:00 NY dnia poprzedniego, RTH otwarcie).</summary>
    public long DayStart(DateTime date) => Day(date).Start;

    /// <summary>Początek historii: <paramref name="days"/> dni handlowych wstecz licząc dzień świecy <paramref name="lastTime"/> jako pierwszy.</summary>
    public long HistoryStart(long lastTime, int days)
    {
        var n = TradingDayNumber(TradingDate(lastTime)) - Math.Max(1, days) + 1;
        return Day(DateOfNumber(n)).Start;
    }

    private (DateTime Date, long Start, long End, long RthOpen, long RthClose) Day(DateTime date)
    {
        if (_day.Date == date) return _day;
        var tz = MarketTime.NewYork;
        var rthOpen = ToSec(tz, date + inst.RthOpen); var rthClose = ToSec(tz, date + inst.RthClose);
        long start, end;
        if (_rth) { start = rthOpen; end = rthClose; }
        else { start = ToSec(tz, date.AddDays(-1) + EthOpenPrev); end = ToSec(tz, date + EthClose); }
        return _day = (date, start, end, rthOpen, rthClose);
    }

    private static long ToSec(TimeZoneInfo tz, DateTime wall)
    {
        var w = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        return (long)(w - MarketTime.Epoch).TotalSeconds - (long)tz.GetUtcOffset(w).TotalSeconds;
    }

    /// <summary>Numer dnia roboczego (pon–pt) liczony od poniedziałku 1969-12-29.</summary>
    internal static long TradingDayNumber(DateTime date)
    {
        var days = (long)(date.Date - Monday0).TotalDays;
        var week = FloorDiv(days, 7); var dow = days - week * 7;
        return week * 5 + Math.Min(dow, 4);
    }

    internal static DateTime DateOfNumber(long n)
    {
        var week = FloorDiv(n, 5); var dow = n - week * 5;
        return Monday0.AddDays(week * 7 + dow);
    }

    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }
}
