using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

/// <summary>
/// Składa świece interwału z zamkniętych M1 (kolejno, rosnąco po czasie) + opcjonalnie „minuty w budowie” (partial).
/// Kotwice kubełków (czas nowojorski, z DST): ETH — 18:00 NY (start dnia handlowego), RTH — otwarcie sesji RTH instrumentu.
/// Dzień handlowy futures trwa od 18:00 NY dnia poprzedniego do 17:00 NY; kubełek nigdy nie przekracza jego granicy
/// (np. 90m: ostatni kubełek dnia ma 30 min i kończy się o 17:00 NY, kolejny zaczyna się o 18:00). Interwał w dniach (nD) =
/// n kolejnych dni handlowych (pon–pt), liczonych od stałego poniedziałku, więc podział nie zależy od początku danych.
/// Items[0..Count) to świece do pokazania: zamknięte + bieżąca (+ ewentualnie świeca z partiala). Po Add/SetPartial wołaj <see cref="Materialize"/>.
/// </summary>
public sealed class CandleBuilder
{
    private readonly CandleLocator _loc;

    private Candle[] _buf;
    private int _closed;
    private Candle _cur;
    private bool _have;
    private long _curDay, _curBucket;

    private bool _hasPartial;
    private long _pTime;
    private double _pO, _pH, _pL, _pC;
    private long _pVol;
    private int _tailExtra;

    public CandleBuilder(ChartInterval iv, SessionMode mode, Instrument inst, int capacity = 1024)
    {
        _loc = new CandleLocator(iv, mode, inst);
        _buf = new Candle[Math.Max(capacity, 16) + 4];
    }

    /// <summary>Bufor świec (może zostać podmieniony przy wzroście — czytaj zawsze przez tę właściwość). Ważne [0, Count).</summary>
    public Candle[] Items => _buf;
    public int Count => _closed + (_have ? 1 : 0) + _tailExtra;
    /// <summary>Liczba świec definitywnie zamkniętych (bez bieżącej).</summary>
    public int ClosedCount => _closed;

    /// <summary>Dodaje zamkniętą minutę. Minuty poza sesją RTH (w trybie RTH) są pomijane.</summary>
    public void Add(in M1Bar b)
    {
        if (!_loc.Locate(b.Time, out var day, out var bucket, out var start)) return;
        if (!_have || day != _curDay || bucket != _curBucket)
        {
            if (_have) Push(_cur);
            _have = true; _curDay = day; _curBucket = bucket;
            _cur = new Candle { Time = start, Open = b.Open, High = b.High, Low = b.Low, Close = b.Close, Volume = b.Volume };
        }
        else
        {
            if (b.High > _cur.High) _cur.High = b.High;
            if (b.Low < _cur.Low) _cur.Low = b.Low;
            _cur.Close = b.Close;
            _cur.Volume += b.Volume;
        }
    }

    /// <summary>
    /// Cofa budowniczego do stanu „zawiera tylko M1 o indeksach [0, <paramref name="end"/>)” (bez partiala): świece sprzed bucketu ostatniej minuty zostają,
    /// ten bucket jest budowany od nowa z minut tablicy (kosztuje jeden bucket, nie całą historię). Minuty poza sesją (RTH) są pomijane jak w <see cref="Add"/>.
    /// </summary>
    public void TruncateTo(M1Bar[] m1, int end)
    {
        _hasPartial = false; _tailExtra = 0;
        end = Math.Clamp(end, 0, m1.Length);
        var k = end - 1;
        long start = 0;
        for (; k >= 0; k--) if (_loc.Locate(m1[k].Time, out _, out _, out start)) break;
        if (k < 0) { _closed = 0; _have = false; return; }
        int lo = 0, hi = _closed;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (_buf[m].Time < start) lo = m + 1; else hi = m; }
        _closed = lo; _have = false;
        var i = k;
        while (i > 0 && m1[i - 1].Time >= start) i--;
        for (; i < end; i++) Add(in m1[i]);
    }

    public void SetPartial(long minuteSec, double o, double h, double l, double c, long vol)
    {
        _hasPartial = true; _pTime = minuteSec; _pO = o; _pH = h; _pL = l; _pC = c; _pVol = vol;
    }

    public void ClearPartial() => _hasPartial = false;

    /// <summary>Zapisuje do Items bieżącą świecę i świecę z partiala (jeśli jest i mieści się w sesji).</summary>
    public void Materialize()
    {
        var n = _closed;
        _tailExtra = 0;
        if (_have) _buf[n] = _cur;
        if (_hasPartial && _loc.Locate(_pTime, out var day, out var bucket, out var start))
        {
            if (_have && day == _curDay && bucket == _curBucket)
            {
                ref var c = ref _buf[n];
                if (_pH > c.High) c.High = _pH;
                if (_pL < c.Low) c.Low = _pL;
                c.Close = _pC;
                c.Volume += _pVol;
            }
            else
            {
                _buf[n + (_have ? 1 : 0)] = new Candle { Time = start, Open = _pO, High = _pH, Low = _pL, Close = _pC, Volume = _pVol };
                _tailExtra = 1;
            }
        }
    }

    /// <summary>Zamknięte + bieżąca (bez partiala) — wynik klasycznej agregacji.</summary>
    public Candle[] ToArray()
    {
        var n = _closed + (_have ? 1 : 0);
        var res = new Candle[n];
        Array.Copy(_buf, res, _closed);
        if (_have) res[_closed] = _cur;
        return res;
    }

    private void Push(in Candle c)
    {
        if (_closed + 4 >= _buf.Length) Array.Resize(ref _buf, (int)Math.Min(int.MaxValue / 2L, _buf.Length * 3L / 2));
        _buf[_closed++] = c;
    }
}
