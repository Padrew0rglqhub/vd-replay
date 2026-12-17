using VdReplay.Core.Data;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Order flow jednej świecy V/T, transakcja po transakcji (O(1), bez słownika): poziomy leżą w gęstej tablicy indeksowanej ceną (zakres cen świecy jest mały),
/// więc <see cref="ToBar"/> nie sortuje. Reguły (kupno/sprzedaż agresora, delta narastająca, MaxOne) takie same jak w <see cref="FootprintAccumulator"/>.
/// </summary>
public sealed class TickFlowAccumulator(double tickSize)
{
    private readonly double _inv = 1.0 / tickSize;
    private FpLevel[] _lv = new FpLevel[128];
    private int _base, _min = int.MaxValue, _max = int.MinValue;   // _lv[i] = poziom o indeksie _base + i; [_min, _max] = dotknięty zakres (indeksy cen)
    private long _vol, _buy, _sell, _trades, _bt, _st, _run, _dmax = long.MinValue, _dmin = long.MaxValue;

    public bool IsEmpty => _trades == 0;

    public void Reset()
    {
        if (_max >= _min) Array.Clear(_lv, _min - _base, _max - _min + 1);
        _min = int.MaxValue; _max = int.MinValue;
        _vol = _buy = _sell = _trades = _bt = _st = _run = 0; _dmax = long.MinValue; _dmin = long.MaxValue;
    }

    public int IndexOfPrice(double price) => (int)Math.Round(price * _inv, MidpointRounding.AwayFromZero);

    public void Add(double price, long volume, byte aggressor)
    {
        var idx = IndexOfPrice(price);
        if (_max < _min) { _base = idx - _lv.Length / 2; _min = _max = idx; }
        else if (idx < _min || idx > _max)
        {
            if (idx < _base || idx - _base >= _lv.Length) Regrow(idx);
            if (idx < _min) _min = idx; else _max = idx;
        }
        ref var l = ref _lv[idx - _base];
        if (l.Trades == 0) l.Idx = idx;
        var v = checked((int)volume);
        l.Volume += v; l.Trades++;
        if (v > l.MaxOne) l.MaxOne = v;
        _vol += volume; _trades++;
        if (aggressor == TickDay.AggrBuy) { l.Buy += v; l.BuyTrades++; _buy += volume; _bt++; _run += volume; }
        else if (aggressor == TickDay.AggrSell) { l.Sell += v; l.SellTrades++; _sell += volume; _st++; _run -= volume; }
        if (_run > _dmax) _dmax = _run;
        if (_run < _dmin) _dmin = _run;
    }

    /// <summary>Tablica obejmuje cenę <paramref name="idx"/> (a zakres już dotknięty zostaje): nowa tablica z nowym środkiem.</summary>
    private void Regrow(int idx)
    {
        var lo = Math.Min(_min, idx); var hi = Math.Max(_max, idx);
        var len = Math.Max(_lv.Length, (hi - lo + 1) * 2);
        var nb = lo - (len - (hi - lo + 1)) / 2;
        var nl = new FpLevel[len];
        Array.Copy(_lv, _min - _base, nl, _min - nb, _max - _min + 1);
        _lv = nl; _base = nb;
    }

    /// <summary>Przywraca stan zapisany wcześniej przez <see cref="ToBar"/> (kontynuacja świecy w budowie po cofnięciu do punktu kontrolnego).</summary>
    public void Load(FootprintBar b)
    {
        Reset();
        foreach (var l in b.Levels)
        {
            if (_max < _min) { _base = l.Idx - _lv.Length / 2; _min = _max = l.Idx; }
            else if (l.Idx < _min || l.Idx > _max)
            {
                if (l.Idx < _base || l.Idx - _base >= _lv.Length) Regrow(l.Idx);
                if (l.Idx < _min) _min = l.Idx; else _max = l.Idx;
            }
            _lv[l.Idx - _base] = l;
        }
        _vol = b.Volume; _buy = b.Buy; _sell = b.Sell; _trades = b.Trades; _bt = b.BuyTrades; _st = b.SellTrades;
        _run = b.Buy - b.Sell;
        if (b.Trades > 0) { _dmax = b.DMax; _dmin = b.DMin; }
    }

    public FootprintBar ToBar(long time)
    {
        var n = 0;
        for (var i = _min; i <= _max && _max >= _min; i++) if (_lv[i - _base].Trades > 0) n++;
        var lv = new FpLevel[n]; var k = 0;
        for (var i = _min; i <= _max && _max >= _min; i++) { ref var l = ref _lv[i - _base]; if (l.Trades > 0) lv[k++] = l; }
        return new FootprintBar
        {
            Time = time, Levels = lv,
            Volume = checked((int)_vol), Buy = checked((int)_buy), Sell = checked((int)_sell),
            Trades = (int)_trades, BuyTrades = (int)_bt, SellTrades = (int)_st,
            DMax = _trades == 0 ? 0 : checked((int)_dmax), DMin = _trades == 0 ? 0 : checked((int)_dmin),
        };
    }
}
