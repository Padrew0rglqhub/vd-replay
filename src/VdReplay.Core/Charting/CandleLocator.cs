namespace VdReplay.Core.Charting;

/// <summary>
/// Przypisuje minutę do świecy interwału (reguły kubełków opisane w <see cref="CandleBuilder"/>): dzień handlowy, numer kubełka i początek świecy.
/// Ma stan (kursor offsetu DST), więc jeden egzemplarz = jeden wątek.
/// </summary>
public sealed class CandleLocator
{
    private const int DayStartShift = 6 * 3600; // 18:00 NY -> 00:00 „dnia handlowego”

    private readonly ChartInterval _iv;
    private readonly int _minutes;
    private readonly bool _rth, _days;
    private readonly int _openSec, _closeSec;
    private MarketTime.OffsetCursor _off = new(MarketTime.NewYork);

    public CandleLocator(ChartInterval iv, SessionMode mode, Instrument inst)
    {
        if (iv.IsTickBased) throw new ArgumentException("Volume/tick intervals have no fixed time span.", nameof(iv));
        _iv = iv; _minutes = iv.Minutes; _days = iv.IsDays; _rth = mode == SessionMode.Rth;
        _openSec = (int)inst.RthOpen.TotalSeconds; _closeSec = (int)inst.RthClose.TotalSeconds;
    }

    /// <summary>Początek świecy, do której należy minuta; false = poza sesją RTH (w trybie RTH).</summary>
    public bool TryStart(long time, out long start) => Locate(time, out _, out _, out start);

    /// <summary>
    /// Koniec świecy, do której należy podany czas (s epoch): koniec kubełka, ale nie później niż koniec dnia handlowego
    /// (ETH: 17:00 NY, RTH: zamknięcie sesji instrumentu); świeca nD kończy się z ostatnim dniem swojej grupy (weekend pominięty).
    /// false = poza sesją RTH albo w przerwie po zamknięciu dnia.
    /// </summary>
    public bool TryEnd(long time, out long end)
    {
        end = 0;
        var t = time - (((time % 60) + 60) % 60);
        if (!Locate(t, out _, out var bucket, out var start)) return false;
        var dayMin = _rth ? (_closeSec - _openSec) / 60 : EthDayMinutes;
        if (_days)
        {
            end = start + dayMin * 60L;
            if (_iv.Value > 1)
            {
                var local = t + _off.At(t);
                var tdn = TradingDayNumber(FloorDiv(_rth ? local : local + DayStartShift, 86400));
                var left = (tdn / _iv.Value + 1) * _iv.Value - 1 - tdn;
                for (var i = 0; i < left; i++) end += (tdn + i) % 5 == 4 ? 3 * 86400L : 86400L;
            }
        }
        else
        {
            var dayStart = start - bucket * _minutes * 60L;
            end = dayStart + Math.Min((bucket + 1) * _minutes, dayMin) * 60L;
        }
        return end > time;
    }

    /// <summary>Długość dnia handlowego ETH w minutach: od 18:00 do 17:00 NY.</summary>
    internal const int EthDayMinutes = 23 * 60;

    /// <summary>Do którego kubełka należy minuta (day, bucket) i jaki jest czas początku świecy; false = poza sesją RTH.</summary>
    internal bool Locate(long time, out long day, out long bucket, out long start)
    {
        var local = time + _off.At(time);
        var secOfDay = (int)(((local % 86400) + 86400) % 86400);
        day = bucket = start = 0;
        if (_rth && (secOfDay < _openSec || secOfDay >= _closeSec)) return false;

        long offMin;
        if (_rth) { day = FloorDiv(local, 86400); offMin = (secOfDay - _openSec) / 60; }
        else
        {
            var shifted = local + DayStartShift;
            day = FloorDiv(shifted, 86400);
            offMin = (int)(((shifted % 86400) + 86400) % 86400) / 60;
        }
        if (_days)
        {
            if (_iv.Value > 1) day = TradingDayNumber(day) / _iv.Value;
            bucket = 0;
            start = time - offMin * 60;
        }
        else
        {
            bucket = offMin / _minutes;
            start = time - (offMin - bucket * _minutes) * 60;
        }
        return true;
    }

    /// <summary>Numer dnia handlowego (pon–pt, od poniedziałku 1969-12-29); sobota liczy się jak piątek, niedziela jak następny poniedziałek.</summary>
    internal static long TradingDayNumber(long daysSinceEpoch)
    {
        var shifted = daysSinceEpoch + 3;                 // 1970-01-01 to czwartek; 0 = poniedziałek
        var week = FloorDiv(shifted, 7);
        var dow = shifted - week * 7;                     // 0 = pon … 6 = nie
        return dow switch { <= 4 => week * 5 + dow, 5 => week * 5 + 4, _ => (week + 1) * 5 };
    }

    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && a < 0) ? q - 1 : q; }
}
