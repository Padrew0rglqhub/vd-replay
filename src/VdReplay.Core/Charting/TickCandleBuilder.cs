using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Charting;

/// <summary>
/// Buduje świece wolumenowe (V: zamknięcie po N kontraktach) i tickowe (T: po N transakcjach) z ticków, inkrementalnie — jeden tick = O(1).
/// Reguły:
/// <list type="bullet">
/// <item>Wolumen: transakcja, która przekracza próg, jest dzielona — brakująca część domyka bieżącą świecę, nadmiar otwiera następną
/// (jeśli nadmiar sam przekracza N, powstaje kilka pełnych świec). Każda zamknięta świeca V ma więc dokładnie N kontraktów (poza ostatnią świecą dnia).
/// Cena transakcji trafia do każdej z dotkniętych świec.</item>
/// <item>Tiki: transakcja = jeden tik; świeca zamyka się z N-tym tikiem. Wolumen świecy = suma wolumenów jej transakcji.</item>
/// <item>Świeca nigdy nie przekracza granicy dnia handlowego (jak świece D: 18:00 NY, w RTH — dzień kalendarzowy NY): pierwszy tik nowego dnia
/// zawsze otwiera nową świecę, a ostatnia świeca poprzedniego dnia zostaje krótsza niż N.</item>
/// <item>Świeca zamknięta po N-tej jednostce jest kompletna od razu; następna powstaje dopiero z kolejnym tikiem (nie ma pustych świec).</item>
/// <item>W trybie RTH tiki spoza sesji RTH instrumentu są pomijane.</item>
/// </list>
/// Każda świeca ma czas otwarcia (<see cref="Candle.Time"/> w sekundach oraz <see cref="OpenUs"/>) i zamknięcia (<see cref="CloseUs"/> = czas ostatniej
/// transakcji w świecy; dla świecy w budowie — dotychczasowej ostatniej). Czasy kolejnych świec nie maleją, ale mogą się powtarzać (kilka świec w jednej sekundzie).
/// Items[0..Count) = świece zamknięte + ewentualnie świeca w budowie (<see cref="HasOpen"/>).
/// </summary>
public sealed class TickCandleBuilder
{
    private const int DayStartShift = 6 * 3600;   // 18:00 NY -> 00:00 „dnia handlowego”

    private readonly long _n;
    private readonly bool _isVolume, _rth;
    private readonly int _openSec, _closeSec;
    private MarketTime.OffsetCursor _off = new(MarketTime.NewYork);

    private Candle[] _items;
    private long[] _openUs, _closeUs;
    private FootprintBar?[] _fp;      // order flow świec zamkniętych (null = świeca w budowie: jej stan jest w _acc)
    private readonly TickFlowAccumulator _acc;
    private FootprintBar? _liveBar; private int _liveBarVer = -1, _ver;   // podgląd świecy w budowie, przeliczany tylko po zmianie
    private int _count;
    private bool _open;           // ostatnia świeca jest w budowie
    private long _day = long.MinValue;
    private long _accVol, _accTicks;
    // punkty kontrolne: stan budowy przed pierwszą transakcją o czasie TimeUs (co ~CheckpointEvery transakcji) — cofnięcie nie musi liczyć całego dnia od nowa
    private const int CheckpointEvery = 8192;
    private readonly record struct Checkpoint(long TimeUs, int Count, int DaysCount, bool Open, long AccVol, long AccTicks, long Day, Candle Last, long LastOpenUs, long LastCloseUs, FootprintBar? OpenBar);
    private readonly List<Checkpoint> _cps = [];
    private int _sinceCp;
    private long _lastAddUs = long.MinValue;
    private readonly List<(long Day, int Start)> _days = [];   // dni handlowe w buforze (rosnąco): klucz dnia i indeks jego pierwszej świecy

    public TickCandleBuilder(ChartInterval iv, SessionMode mode, Instrument inst, int capacity = 1024)
    {
        if (!iv.IsTickBased) throw new ArgumentException("Volume (V) or tick (T) interval expected.", nameof(iv));
        Interval = iv; _n = iv.Value; _isVolume = iv.IsVolume; _rth = mode == SessionMode.Rth;
        _openSec = (int)inst.RthOpen.TotalSeconds; _closeSec = (int)inst.RthClose.TotalSeconds;
        var cap = Math.Max(capacity, 16) + 4;
        _items = new Candle[cap]; _openUs = new long[cap]; _closeUs = new long[cap]; _fp = new FootprintBar?[cap];
        _acc = new TickFlowAccumulator(inst.TickSize);
    }

    public ChartInterval Interval { get; }
    /// <summary>Bufor świec (może zostać podmieniony przy wzroście — czytaj zawsze przez tę właściwość). Ważne [0, Count).</summary>
    public Candle[] Items => _items;
    /// <summary>Czas otwarcia (µs, epoch UTC) = czas pierwszej transakcji świecy.</summary>
    public long[] OpenUs => _openUs;
    /// <summary>Czas zamknięcia (µs) = czas ostatniej transakcji świecy (świeca w budowie: dotychczasowej).</summary>
    public long[] CloseUs => _closeUs;
    public int Count => _count;
    /// <summary>Ostatnia świeca jest jeszcze w budowie.</summary>
    public bool HasOpen => _open;
    public int ClosedCount => _open ? _count - 1 : _count;

    /// <summary>Ile jednostek (kontraktów lub transakcji) brakuje do zamknięcia bieżącej świecy; bez świecy w budowie — pełne N.</summary>
    public long Remaining => _open ? _n - (_isVolume ? _accVol : _accTicks) : _n;

    /// <summary>Dodaje transakcję (kolejno, rosnąco po czasie). Zwraca true, gdy przybyła przynajmniej jedna nowa świeca.</summary>
    public bool Add(long timeUs, double price, long volume, byte aggressor = 0)
    {
        if (++_sinceCp >= CheckpointEvery && timeUs != _lastAddUs) { TakeCheckpoint(timeUs); _sinceCp = 0; }
        _lastAddUs = timeUs;
        var sec = FloorDiv(timeUs, 1_000_000L);
        var local = sec + _off.At(sec);
        var secOfDay = (int)(((local % 86400) + 86400) % 86400);
        long day;
        if (_rth)
        {
            if (secOfDay < _openSec || secOfDay >= _closeSec) return false;
            day = FloorDiv(local, 86400);
        }
        else day = FloorDiv(local + DayStartShift, 86400);

        var before = _count;
        if (day != _day)
        {
            if (_open) CloseCandle();   // granica dnia handlowego: bieżąca świeca zostaje krótsza
            _open = false;
            _days.Add((day, _count));
            _day = day;
        }

        if (!_isVolume)
        {
            if (!_open) Begin(timeUs, price);
            ref var c = ref _items[_count - 1];
            Touch(ref c, price, volume, timeUs);
            _acc.Add(price, volume, aggressor); _ver++;
            if (++_accTicks >= _n) { CloseCandle(); _open = false; }
            return _count > before;
        }

        if (volume <= 0)
        {
            // transakcja bez wolumenu: tylko cena (nie otwiera świecy, jeśli żadna nie jest w budowie)
            if (_open) Touch(ref _items[_count - 1], price, 0, timeUs);
            return false;
        }
        var left = volume;
        while (left > 0)
        {
            if (!_open) Begin(timeUs, price);
            var take = Math.Min(left, _n - _accVol);
            Touch(ref _items[_count - 1], price, take, timeUs);
            _acc.Add(price, take, aggressor); _ver++;   // część transakcji przechodzi do następnej świecy z tą samą stroną agresora
            _accVol += take; left -= take;
            if (_accVol >= _n) { CloseCandle(); _open = false; }
        }
        return _count > before;
    }

    /// <summary>Dodaje ticki <paramref name="from"/>..<paramref name="to"/> (wyłącznie) z dnia ticków.</summary>
    public void AddRange(TickDay td, int from, int to)
    {
        var t = td.TimeUs; var p = td.Price; var v = td.Volume; var g = td.Aggressor;
        for (var i = from; i < to; i++) Add(t[i], p[i], v[i], g[i]);
    }

    /// <summary>Najstarszy dzień handlowy w buforze (także dzień bez świec, doczytany z historii); null, gdy bufor jest pusty.</summary>
    public long? OldestDay => _days.Count > 0 ? _days[0].Day : null;

    /// <summary>Liczba świec dni wcześniejszych niż <paramref name="day"/> (= indeks pierwszej świecy tego dnia lub dnia późniejszego).</summary>
    public int CountBefore(long day)
    {
        foreach (var (d, s) in _days) if (d >= day) return s;
        return _count;
    }

    /// <summary>
    /// Dokłada na początek bufora kompletny dzień z historii (starszy niż wszystko, co już jest). Indeksy świec przesuwają się o <c>day.Count</c>.
    /// Wołać tylko, gdy nikt nie czyta bufora (wątek UI).
    /// </summary>
    public void Prepend(TickCandleDay day)
    {
        if (_days.Count > 0 && day.DayKey >= _days[0].Day) throw new InvalidOperationException("Prepended day must be older than the buffer.");
        var n = day.Count;
        if (n > 0)
        {
            var need = _count + n + 4;
            if (need >= _items.Length)
            {
                var len = (int)Math.Min(int.MaxValue / 2L, Math.Max(need, _items.Length * 3L / 2));
                var ni = new Candle[len]; var no = new long[len]; var nc = new long[len]; var nf = new FootprintBar?[len];
                Array.Copy(_items, 0, ni, n, _count); Array.Copy(_openUs, 0, no, n, _count); Array.Copy(_closeUs, 0, nc, n, _count); Array.Copy(_fp, 0, nf, n, _count);
                _items = ni; _openUs = no; _closeUs = nc; _fp = nf;
            }
            else
            {
                Array.Copy(_items, 0, _items, n, _count); Array.Copy(_openUs, 0, _openUs, n, _count); Array.Copy(_closeUs, 0, _closeUs, n, _count); Array.Copy(_fp, 0, _fp, n, _count);
            }
            Array.Copy(day.Items, 0, _items, 0, n); Array.Copy(day.OpenUs, 0, _openUs, 0, n); Array.Copy(day.CloseUs, 0, _closeUs, 0, n); Array.Copy(day.Bars, 0, _fp, 0, n);
            _count += n;
            for (var i = 0; i < _days.Count; i++) _days[i] = (_days[i].Day, _days[i].Start + n);
        }
        _days.Insert(0, (day.DayKey, 0));
        for (var i = 0; i < _cps.Count; i++) _cps[i] = _cps[i] with { Count = _cps[i].Count + n, DaysCount = _cps[i].DaysCount + 1 };
    }

    /// <summary>
    /// Cofnięcie: usuwa świece dnia <paramref name="day"/> i dni późniejszych (starsze zostają), zeruje stan budowy. Potem trzeba na nowo
    /// podać ticki dnia <paramref name="day"/> (od jego początku).
    /// </summary>
    public void RewindToDay(long day)
    {
        var i = 0;
        while (i < _days.Count && _days[i].Day < day) i++;
        if (i < _days.Count) { _count = _days[i].Start; _days.RemoveRange(i, _days.Count - i); }
        _open = false; _day = long.MinValue; _accVol = 0; _accTicks = 0; _acc.Reset(); _ver++;
        _cps.Clear(); _sinceCp = 0; _lastAddUs = long.MinValue;
    }

    private void TakeCheckpoint(long timeUs)
    {
        var last = _count > 0 ? _items[_count - 1] : default;
        _cps.Add(new Checkpoint(timeUs, _count, _days.Count, _open, _accVol, _accTicks, _day, last, _count > 0 ? _openUs[_count - 1] : 0, _count > 0 ? _closeUs[_count - 1] : 0, _open ? _acc.ToBar(0) : null));
    }

    /// <summary>
    /// Cofnięcie do ostatniego punktu kontrolnego o czasie &lt;= <paramref name="timeUs"/>: bufor wraca do stanu sprzed pierwszej transakcji o czasie równym punktowi.
    /// Zwraca ten czas (µs) — trzeba podać ponownie transakcje od niego wzwyż; null = brak punktu (wtedy <see cref="RewindToDay"/>).
    /// </summary>
    public long? RestoreBefore(long timeUs)
    {
        var i = _cps.Count - 1;
        while (i >= 0 && _cps[i].TimeUs > timeUs) i--;
        if (i < 0) return null;
        var cp = _cps[i];
        _cps.RemoveRange(i + 1, _cps.Count - i - 1);
        _count = cp.Count;
        if (_days.Count > cp.DaysCount) _days.RemoveRange(cp.DaysCount, _days.Count - cp.DaysCount);
        _open = cp.Open; _accVol = cp.AccVol; _accTicks = cp.AccTicks; _day = cp.Day;
        if (_count > 0) { _items[_count - 1] = cp.Last; _openUs[_count - 1] = cp.LastOpenUs; _closeUs[_count - 1] = cp.LastCloseUs; }
        if (_open && cp.OpenBar is { } ob) { _acc.Load(ob); _fp[_count - 1] = null; } else _acc.Reset();
        _ver++;
        _sinceCp = 0; _lastAddUs = long.MinValue;
        return cp.TimeUs;
    }

    /// <summary>Zamknięte + bieżąca — wynik jednorazowej budowy.</summary>
    public Candle[] ToArray() { var r = new Candle[_count]; Array.Copy(_items, r, _count); return r; }

    /// <summary>Świece i czasy bieżącego bufora jako niezmienny dzień o kluczu <paramref name="dayKey"/> (po zbudowaniu pojedynczego dnia).</summary>
    public TickCandleDay ToDay(long dayKey)
    {
        var it = new Candle[_count]; var o = new long[_count]; var c = new long[_count];
        Array.Copy(_items, it, _count); Array.Copy(_openUs, o, _count); Array.Copy(_closeUs, c, _count);
        var f = new FootprintBar[_count];
        for (var i = 0; i < _count; i++) f[i] = BarAt(i) ?? new FootprintBar { Time = it[i].Time };
        return new TickCandleDay(dayKey, it, o, c, f);
    }

    private void Begin(long timeUs, double price)
    {
        if (_count + 4 >= _items.Length)
        {
            var len = (int)Math.Min(int.MaxValue / 2L, _items.Length * 3L / 2);
            Array.Resize(ref _items, len); Array.Resize(ref _openUs, len); Array.Resize(ref _closeUs, len); Array.Resize(ref _fp, len);
        }
        _items[_count] = new Candle { Time = FloorDiv(timeUs, 1_000_000L), Open = price, High = price, Low = price, Close = price };
        _openUs[_count] = timeUs; _closeUs[_count] = timeUs; _fp[_count] = null;
        _count++; _open = true; _accVol = 0; _accTicks = 0; _acc.Reset();
    }

    /// <summary>
    /// Indeks świecy, do której należy chwila <paramref name="timeUs"/> (µs): ostatniej o czasie otwarcia &lt;= chwila (wyszukiwanie binarne); -1 = przed pierwszą świecą.
    /// Chwila w luce między świecami (po zamknięciu jednej, przed otwarciem następnej — nie ma tam transakcji) należy do wcześniejszej. Służy do mapowania stref Big trades na oś X.
    /// </summary>
    public int IndexAt(long timeUs) => IndexAt(_openUs, _count, timeUs);

    public static int IndexAt(long[] openUs, int count, long timeUs)
    {
        int lo = 0, hi = Math.Min(count, openUs.Length);
        while (lo < hi) { var m = (lo + hi) >>> 1; if (openUs[m] <= timeUs) lo = m + 1; else hi = m; }
        return lo - 1;
    }

    /// <summary>Zamyka order flow ostatniej świecy (zamyka ją licznik N albo granica dnia): od teraz jest to niezmienny <see cref="FootprintBar"/>.</summary>
    private void CloseCandle() => _fp[_count - 1] = _acc.ToBar(_items[_count - 1].Time);

    /// <summary>
    /// Order flow świecy <paramref name="i"/> (poziomy cena × kupno/sprzedaż agresora, delta, ekstrema delty narastającej): suma ze wszystkich jej transakcji,
    /// także tych podzielonych na progu (część transakcji w kolejnej świecy ma tę samą stronę agresora). Świeca w budowie jest przeliczana po każdej nowej
    /// transakcji (bez ruchu w buforze — ten sam obiekt). Poza zakresem: null.
    /// </summary>
    public FootprintBar? BarAt(int i)
    {
        if ((uint)i >= (uint)_count) return null;
        if (i == _count - 1 && _open)
        {
            if (_liveBar is null || _liveBarVer != _ver)
            {
                // silnik może w tle przebudowywać bufor (skok/cofnięcie) w chwili rysowania: wtedy klatka dostaje ostatni podgląd, następna już świeży
                try { _liveBar = _acc.ToBar(_items[i].Time); _liveBarVer = _ver; }
                catch (IndexOutOfRangeException) { return _liveBar; }
            }
            return _liveBar;
        }
        return _fp[i];
    }

    private void Touch(ref Candle c, double price, long volume, long timeUs)
    {
        if (price > c.High) c.High = price;
        if (price < c.Low) c.Low = price;
        c.Close = price;
        c.Volume += volume;
        _closeUs[_count - 1] = timeUs;
    }

    private static long FloorDiv(long a, long b) { var q = a / b; return (a % b != 0 && a < 0) ? q - 1 : q; }
}
