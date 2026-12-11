namespace VdReplay.Core.Data;

/// <summary>
/// Minuta w budowie, tick po ticku. Jedyna implementacja reguł M1 (open/high/low/close/volume, buy/sell = wolumen agresora K/S,
/// dmax/dmin = ekstrema narastającej delty od pierwszego ticka minuty) — używają jej zarówno budowa cache'u, jak i replay.
/// </summary>
public struct M1Accumulator
{
    private long _minute;
    private double _o, _h, _l, _c;
    private long _vol, _buy, _sell, _run, _dmax, _dmin;

    public long Minute => _minute;
    public double Open => _o; public double High => _h; public double Low => _l; public double Close => _c;
    public long Volume => _vol;

    public void Start(long minuteSec, double firstPrice)
    {
        _minute = minuteSec; _o = _h = _l = _c = firstPrice;
        _vol = _buy = _sell = _run = 0; _dmax = long.MinValue; _dmin = long.MaxValue;
    }

    public void Add(double price, long volume, byte aggressor)
    {
        if (price > _h) _h = price;
        if (price < _l) _l = price;
        _c = price;
        _vol += volume;
        if (aggressor == TickDay.AggrBuy) { _buy += volume; _run += volume; }
        else if (aggressor == TickDay.AggrSell) { _sell += volume; _run -= volume; }
        if (_run > _dmax) _dmax = _run;
        if (_run < _dmin) _dmin = _run;
    }

    public readonly M1Bar ToBar() => new()
    {
        Time = _minute, Open = _o, High = _h, Low = _l, Close = _c,
        Volume = checked((int)_vol), Buy = checked((int)_buy), Sell = checked((int)_sell),
        DMax = checked((int)_dmax), DMin = checked((int)_dmin),
    };
}

public static class M1Builder
{
    private const long MinuteUs = 60_000_000L;

    /// <summary>Buduje M1 z posortowanych ticków. Minuta = [t, t+60 s), etykieta lewa.</summary>
    public static List<M1Bar> FromTicks(TickDay d)
    {
        d = d.EnsureSorted();
        var bars = new List<M1Bar>(1500);
        if (d.Count == 0) return bars;

        var acc = new M1Accumulator();
        long curMin = long.MinValue;
        var any = false;

        for (var i = 0; i < d.Count; i++)
        {
            var m = FloorDiv(d.TimeUs[i], MinuteUs);
            if (!any || m != curMin)
            {
                if (any) bars.Add(acc.ToBar());
                any = true; curMin = m;
                acc.Start(m * 60, d.Price[i]);
            }
            acc.Add(d.Price[i], d.Volume[i], d.Aggressor[i]);
        }
        bars.Add(acc.ToBar());
        return bars;
    }

    public static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }
}
