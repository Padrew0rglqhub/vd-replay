using System.Runtime.InteropServices;

using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Jeden poziom ceny świecy footprintu. Idx = cena / krok-ticka (całkowity indeks; przy własnym kroku: dolny indeks grupy).
/// Buy = wolumen agresora K (ask), Sell = agresora S (bid); ticki bez agresora liczą się tylko do Volume/Trades.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct FpLevel
{
    public int Idx;
    public int Volume, Buy, Sell, Trades, BuyTrades, SellTrades, MaxOne;
    public readonly int Delta => Buy - Sell;
}

/// <summary>
/// Świeca footprintu: poziomy (rosnąco po cenie) + sumy. DMax/DMin = ekstrema narastającej delty od pierwszego ticka świecy
/// (ta sama reguła co w M1: start nie od zera). Step = liczba ticków w jednym poziomie (1 = surowe ticki).
/// </summary>
public sealed class FootprintBar
{
    public long Time;
    public FpLevel[] Levels = [];
    public int Step = 1;
    public int Volume, Buy, Sell, Trades, BuyTrades, SellTrades, DMax, DMin;

    public int Delta => Buy - Sell;
    public int Count => Levels.Length;
    public bool IsEmpty => Levels.Length == 0 && Trades == 0;
    public int LowIdx => Levels[0].Idx;
    public int HighIdx => Levels[^1].Idx;

    /// <summary>Pozycja poziomu o indeksie <paramref name="idx"/> w <see cref="Levels"/> albo -1.</summary>
    public int IndexOf(int idx)
    {
        int lo = 0, hi = Levels.Length - 1;
        while (lo <= hi)
        {
            var m = (lo + hi) >>> 1;
            var v = Levels[m].Idx;
            if (v == idx) return m;
            if (v < idx) lo = m + 1; else hi = m - 1;
        }
        return -1;
    }

    /// <summary>Łączy sąsiednie poziomy w grupy po <paramref name="step"/> ticków (grupa = floor(idx / step)). Sumy bez zmian.</summary>
    public FootprintBar Rebin(int step)
    {
        if (step <= 1 || Levels.Length == 0 || step == Step) return this;
        var res = new List<FpLevel>(Levels.Length / Math.Min(step, 4) + 1);
        FpLevel cur = default; var have = false; var curGroup = 0;
        foreach (var l in Levels)
        {
            var g = FloorDiv(l.Idx, step);
            if (!have || g != curGroup)
            {
                if (have) res.Add(cur);
                cur = new FpLevel { Idx = g * step }; curGroup = g; have = true;
            }
            cur.Volume += l.Volume; cur.Buy += l.Buy; cur.Sell += l.Sell;
            cur.Trades += l.Trades; cur.BuyTrades += l.BuyTrades; cur.SellTrades += l.SellTrades;
            if (l.MaxOne > cur.MaxOne) cur.MaxOne = l.MaxOne;
        }
        if (have) res.Add(cur);
        return new FootprintBar
        {
            Time = Time, Levels = res.ToArray(), Step = step,
            Volume = Volume, Buy = Buy, Sell = Sell, Trades = Trades, BuyTrades = BuyTrades, SellTrades = SellTrades, DMax = DMax, DMin = DMin,
        };
    }

    internal static int FloorDiv(int a, int b) { var q = a / b; return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q; }
}

/// <summary>Tick po ticku → poziomy + sumy jednej świecy (jedna minuta albo bieżąca świeca replaya). Reguły delty identyczne jak <c>M1Accumulator</c>.</summary>
public sealed class FootprintAccumulator(double tickSize)
{
    private readonly double _inv = 1.0 / tickSize;
    private readonly Dictionary<int, int> _slot = [];
    private FpLevel[] _lv = new FpLevel[64];
    private int _n, _lastIdx = int.MinValue, _lastSlot;
    private long _vol, _buy, _sell, _trades, _bt, _st, _run, _dmax = long.MinValue, _dmin = long.MaxValue;

    public bool IsEmpty => _trades == 0;
    public double TickSize { get; } = tickSize;

    public void Reset()
    {
        _slot.Clear(); _n = 0; _lastIdx = int.MinValue;
        _vol = _buy = _sell = _trades = _bt = _st = _run = 0; _dmax = long.MinValue; _dmin = long.MaxValue;
    }

    public int IndexOfPrice(double price) => (int)Math.Round(price * _inv, MidpointRounding.AwayFromZero);

    public void Add(double price, long volume, byte aggressor)
    {
        var idx = IndexOfPrice(price);
        int s;
        if (idx == _lastIdx) s = _lastSlot;
        else if (!_slot.TryGetValue(idx, out s))
        {
            if (_n == _lv.Length) Array.Resize(ref _lv, _n * 2);
            s = _n++; _lv[s] = new FpLevel { Idx = idx }; _slot[idx] = s;
        }
        _lastIdx = idx; _lastSlot = s;
        ref var l = ref _lv[s];
        var v = checked((int)volume);
        l.Volume += v; l.Trades++;
        if (v > l.MaxOne) l.MaxOne = v;
        _vol += volume; _trades++;
        if (aggressor == TickDay.AggrBuy) { l.Buy += v; l.BuyTrades++; _buy += volume; _bt++; _run += volume; }
        else if (aggressor == TickDay.AggrSell) { l.Sell += v; l.SellTrades++; _sell += volume; _st++; _run -= volume; }
        if (_run > _dmax) _dmax = _run;
        if (_run < _dmin) _dmin = _run;
    }

    public FootprintBar ToBar(long time)
    {
        var lv = new FpLevel[_n];
        Array.Copy(_lv, lv, _n);
        Array.Sort(lv, static (a, b) => a.Idx.CompareTo(b.Idx));
        return new FootprintBar
        {
            Time = time, Levels = lv,
            Volume = checked((int)_vol), Buy = checked((int)_buy), Sell = checked((int)_sell),
            Trades = (int)_trades, BuyTrades = (int)_bt, SellTrades = (int)_st,
            DMax = _trades == 0 ? 0 : checked((int)_dmax), DMin = _trades == 0 ? 0 : checked((int)_dmin),
        };
    }
}

/// <summary>Skleja minuty (kolejno po czasie) w jedną świecę dowolnego interwału; DMax/DMin liczone dokładnie (delta narastająca przez minuty).</summary>
public sealed class FootprintMerger
{
    private readonly Dictionary<int, int> _slot = [];
    private FpLevel[] _lv = new FpLevel[64];
    private int _n;
    private long _vol, _buy, _sell, _trades, _bt, _st, _dmax = long.MinValue, _dmin = long.MaxValue;
    private bool _any;

    public bool IsEmpty => !_any;

    public void Reset()
    {
        _slot.Clear(); _n = 0; _any = false;
        _vol = _buy = _sell = _trades = _bt = _st = 0; _dmax = long.MinValue; _dmin = long.MaxValue;
    }

    public void Add(FootprintBar m)
    {
        if (m.Trades == 0 && m.Levels.Length == 0) return;
        var baseDelta = _buy - _sell;
        if (baseDelta + m.DMax > _dmax) _dmax = baseDelta + m.DMax;
        if (baseDelta + m.DMin < _dmin) _dmin = baseDelta + m.DMin;
        _any = true;
        _vol += m.Volume; _buy += m.Buy; _sell += m.Sell; _trades += m.Trades; _bt += m.BuyTrades; _st += m.SellTrades;
        foreach (var l in m.Levels)
        {
            if (!_slot.TryGetValue(l.Idx, out var s))
            {
                if (_n == _lv.Length) Array.Resize(ref _lv, _n * 2);
                s = _n++; _lv[s] = new FpLevel { Idx = l.Idx }; _slot[l.Idx] = s;
            }
            ref var d = ref _lv[s];
            d.Volume += l.Volume; d.Buy += l.Buy; d.Sell += l.Sell;
            d.Trades += l.Trades; d.BuyTrades += l.BuyTrades; d.SellTrades += l.SellTrades;
            if (l.MaxOne > d.MaxOne) d.MaxOne = l.MaxOne;
        }
    }

    public FootprintBar ToBar(long time, int step = 1)
    {
        var lv = new FpLevel[_n];
        Array.Copy(_lv, lv, _n);
        Array.Sort(lv, static (a, b) => a.Idx.CompareTo(b.Idx));
        var bar = new FootprintBar
        {
            Time = time, Levels = lv,
            Volume = checked((int)_vol), Buy = checked((int)_buy), Sell = checked((int)_sell),
            Trades = (int)_trades, BuyTrades = (int)_bt, SellTrades = (int)_st,
            DMax = _any ? checked((int)_dmax) : 0, DMin = _any ? checked((int)_dmin) : 0,
        };
        return step > 1 ? bar.Rebin(step) : bar;
    }
}

/// <summary>Cały dzień ticków → minutowe świece footprintu (te same minuty co <see cref="M1Builder"/>).</summary>
public static class FootprintDay
{
    private const long MinuteUs = 60_000_000L;

    public static FootprintBar[] Build(TickDay d, double tickSize)
    {
        d = d.EnsureSorted();
        var res = new List<FootprintBar>(1500);
        if (d.Count == 0) return [];
        var acc = new FootprintAccumulator(tickSize);
        long cur = long.MinValue; var any = false;
        for (var i = 0; i < d.Count; i++)
        {
            var m = M1Builder.FloorDiv(d.TimeUs[i], MinuteUs);
            if (!any || m != cur)
            {
                if (any) res.Add(acc.ToBar(cur * 60));
                acc.Reset(); cur = m; any = true;
            }
            acc.Add(d.Price[i], d.Volume[i], d.Aggressor[i]);
        }
        res.Add(acc.ToBar(cur * 60));
        return res.ToArray();
    }
}
