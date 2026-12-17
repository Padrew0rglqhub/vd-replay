using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Footprint świec jednego wykresu: skleja minutowe świece footprintu (<see cref="FootprintStore"/>) w świece bieżącego interwału
/// (te same kubełki co <see cref="CandleBuilder"/>). W replayu minuta kursora pochodzi z ticków do T (nic z przyszłości), starsze —
/// z dni policzonych w tle. Świece zamknięte są pamiętane (limit <see cref="MaxCached"/>), świeca w budowie liczy się od nowa.
/// Wołać z jednego wątku (UI); <see cref="Updated"/> przychodzi z wątku puli, gdy dokończy się liczenie dnia.
/// </summary>
public sealed class FootprintFeed : IDisposable
{
    public const int MaxCached = 4000;
    private const long MinuteUs = 60_000_000L;

    private readonly Instrument _inst;
    private readonly FootprintStore _store;
    private readonly Dictionary<long, FootprintBar> _cache = [];
    private readonly FootprintMerger _merger = new();
    private readonly FootprintAccumulator _live;
    private (ChartInterval Iv, SessionMode Mode, int Step)? _key;
    private CandleLocator? _loc;
    private TickDay? _liveTd; private int _liveStart, _livePos; private long _liveMinute;
    private bool _disposed;

    public FootprintFeed(Instrument inst, FootprintStore store)
    {
        _inst = inst; _store = store; _live = new FootprintAccumulator(inst.TickSize);
        _store.DayReady += OnDay;
    }

    /// <summary>Dokończono liczenie dnia — wykres powinien się odświeżyć (wywoływane z wątku puli).</summary>
    public event Action? Updated;
    public FootprintStore Store => _store;
    public int CachedCount => _cache.Count;

    private void OnDay(string _) { if (!_disposed) Updated?.Invoke(); }
    public void Dispose() { _disposed = true; _store.DayReady -= OnDay; _cache.Clear(); }

    /// <summary>
    /// Footprint świec <paramref name="c"/>[first..last] (wynik: element i = świeca first+i; null = brak danych albo dzień jeszcze się liczy — wtedy
    /// <paramref name="pending"/>=true). <paramref name="engine"/> != null: replay — minuty od kursora w górę są odcięte, minuta kursora z ticków ≤ T.
    /// </summary>
    public FootprintBar?[] Get(Candle[] c, int n, int first, int last, ChartInterval iv, SessionMode mode, int step, ReplayEngine? engine, out bool pending, TickCandleBuilder? vt = null)
    {
        pending = false;
        first = Math.Max(first, 0); last = Math.Min(last, n - 1);
        if (last < first) return [];
        step = Math.Max(1, step);
        if (iv.IsTickBased) return vt is null || vt.Interval != iv ? [] : GetTick(vt, first, last, step);
        var key = (iv, mode, step);
        if (_key != key || _loc is null) { _cache.Clear(); _key = key; _loc = new CandleLocator(iv, mode, _inst); }
        if (_cache.Count > MaxCached) _cache.Clear();

        var res = new FootprintBar?[last - first + 1];
        int minMiss = int.MaxValue, maxMiss = -1;
        for (var i = first; i <= last; i++)
        {
            var closed = i < n - 1 || engine is null;
            if (closed && _cache.TryGetValue(c[i].Time, out var hit)) { res[i - first] = hit; continue; }
            if (i < minMiss) minMiss = i;
            maxMiss = i;
        }
        if (maxMiss < 0) return res;

        var limit = engine is null ? long.MaxValue : engine.OpenMinuteSec;
        long spanSec = Math.Max(1, iv.Minutes) * 60L;
        var invalid = new HashSet<int>();

        // minuty z dni policzonych z ticków
        var tFrom = c[minMiss].Time;
        var j = minMiss;
        var dayStart = M1Builder.FloorDiv(tFrom, 86400) * 86400;
        var curMerge = -1;
        bool Flush()
        {
            if (curMerge < 0) return false;
            var bar = _merger.IsEmpty ? null : _merger.ToBar(c[curMerge].Time, step);
            if (curMerge >= first && curMerge <= last) res[curMerge - first] = bar;
            if (bar is not null && !invalid.Contains(curMerge) && (curMerge < n - 1 || engine is null)) _cache[c[curMerge].Time] = bar;
            _merger.Reset(); curMerge = -1;
            return true;
        }

        var lastNeeded = c[maxMiss].Time + spanSec;
        for (; dayStart <= lastNeeded; dayStart += 86400)
        {
            if (limit != long.MaxValue && dayStart >= limit) break;
            var dayStr = ReplayEngine.UtcDay(dayStart * 1_000_000L);
            if (!_store.HasDay(dayStr)) continue;
            if (!_store.TryGetDay(dayStr, out var bars))
            {
                _store.Prefetch(dayStr); pending = true;
                for (var k = minMiss; k <= maxMiss; k++)
                    if (c[k].Time < dayStart + 86400 && c[k].Time + spanSec > dayStart) invalid.Add(k);
                continue;
            }
            if (engine is not null)
            {
                var next = ReplayEngine.UtcDay((dayStart + 86400) * 1_000_000L);
                if (_store.HasDay(next)) _store.Prefetch(next);   // kolejny dzień czeka, zanim kursor przejdzie przez północ UTC
            }

            // pierwsza minuta >= tFrom
            int lo = 0, hi = bars.Length;
            while (lo < hi) { var m = (lo + hi) >>> 1; if (bars[m].Time < tFrom) lo = m + 1; else hi = m; }
            for (var q = lo; q < bars.Length; q++)
            {
                var mb = bars[q];
                if (mb.Time >= limit) break;
                if (!_loc.TryStart(mb.Time, out var st)) continue;
                while (j <= maxMiss && c[j].Time < st) j++;
                if (j > maxMiss) break;
                if (c[j].Time != st) continue;
                if (curMerge != j) { Flush(); curMerge = j; }
                _merger.Add(mb);
            }
            if (j > maxMiss) break;
        }

        // minuta w budowie (replay)
        if (engine is not null && engine.TryGetLiveTicks(out var td, out var ls, out var le, out var lm) && n > 0 && _loc.TryStart(lm, out var lst) && c[n - 1].Time == lst && maxMiss == n - 1)
        {
            if (!ReferenceEquals(td, _liveTd) || ls != _liveStart || le < _livePos || lm != _liveMinute)
            {
                _live.Reset(); _liveTd = td; _liveStart = ls; _livePos = ls; _liveMinute = lm;
            }
            for (var i = _livePos; i < le; i++) _live.Add(td.Price[i], td.Volume[i], td.Aggressor[i]);
            _livePos = le;
            if (curMerge != n - 1) { Flush(); curMerge = n - 1; }
            _merger.Add(_live.ToBar(lm));
        }
        Flush();
        return res;
    }
    // ───────────────────────── świece V/T: order flow zbiera TickCandleBuilder ─────────────────────────
    private readonly Dictionary<FootprintBar, FootprintBar> _vtRebin = [];
    private int _vtStep = 1;

    private FootprintBar?[] GetTick(TickCandleBuilder vt, int first, int last, int step)
    {
        if (step != _vtStep || _vtRebin.Count > MaxCached) { _vtRebin.Clear(); _vtStep = step; }
        var res = new FootprintBar?[last - first + 1];
        for (var i = first; i <= last; i++)
        {
            var b = vt.BarAt(i);
            if (b is null || step <= 1) { res[i - first] = b; continue; }
            if (!_vtRebin.TryGetValue(b, out var r)) _vtRebin[b] = r = b.Rebin(step);
            res[i - first] = r;
        }
        return res;
    }

    // ───────────────────────── zakres świec V/T (profile) ─────────────────────────
    private sealed record RangeEntry(long StartUs, int Count, long EndUs, FootprintBar? Bar);
    private TickCandleBuilder? _rtVt;
    private readonly Dictionary<(long, int), RangeEntry> _rtExact = [];
    private readonly Dictionary<long, RangeEntry> _rtLongest = [];
    private readonly FootprintMerger _rtMerger = new();
    private (FootprintBar Closed, FootprintBar Live, FootprintBar Result)? _rtLive;

    /// <summary>
    /// Profil świec V/T o indeksach [<paramref name="i0"/>, <paramref name="i1"/>]: order flow tych świec sklejony w jedną świecę poziomów (suma po cenach; transakcja podzielona na progu liczy się w obu świecach).
    /// Zamknięta część jest pamiętana i rozszerzana przyrostowo (nowa zamknięta świeca = doklejenie jednej), świeca w budowie dochodzi na końcu bez zapamiętywania. Null = brak order flow w zakresie.
    /// </summary>
    public FootprintBar? RangeTick(TickCandleBuilder vt, int i0, int i1)
    {
        i0 = Math.Max(0, i0); i1 = Math.Min(i1, vt.Count - 1);
        if (i1 < i0) return null;
        if (!ReferenceEquals(_rtVt, vt) || _rtExact.Count > 200) { _rtVt = vt; _rtExact.Clear(); _rtLongest.Clear(); }
        var closedEnd = Math.Min(i1, vt.ClosedCount - 1);
        FootprintBar? closed = null;
        if (closedEnd >= i0)
        {
            var open = vt.OpenUs; var startUs = open[i0]; var cnt = closedEnd - i0 + 1;
            if (_rtExact.TryGetValue((startUs, cnt), out var hit) && hit.EndUs == open[closedEnd]) closed = hit.Bar;
            else
            {
                _rtMerger.Reset();
                var from = i0;
                // przedłużenie krótszego, już policzonego zakresu o tym samym początku (świece nie zmieniają się po zamknięciu)
                if (_rtLongest.TryGetValue(startUs, out var prev) && prev.Count < cnt && prev.Count > 0 && open[i0 + prev.Count - 1] == prev.EndUs)
                {
                    if (prev.Bar is not null) _rtMerger.Add(prev.Bar);
                    from = i0 + prev.Count;
                }
                for (var i = from; i <= closedEnd; i++) if (vt.BarAt(i) is { } b) _rtMerger.Add(b);
                closed = _rtMerger.IsEmpty ? null : _rtMerger.ToBar(startUs / 1_000_000L);
                var e = new RangeEntry(startUs, cnt, open[closedEnd], closed);
                _rtExact[(startUs, cnt)] = e;
                if (!_rtLongest.TryGetValue(startUs, out var lg) || lg.Count < cnt) _rtLongest[startUs] = e;
            }
        }
        if (i1 <= closedEnd) return closed;
        var live = vt.BarAt(i1);
        if (live is null) return closed;
        if (closed is null) return live;
        if (_rtLive is { } lc && ReferenceEquals(lc.Closed, closed) && ReferenceEquals(lc.Live, live)) return lc.Result;   // bez nowej transakcji ta sama klatka
        _rtMerger.Reset(); _rtMerger.Add(closed); _rtMerger.Add(live);
        var res = _rtMerger.ToBar(closed.Time);
        _rtLive = (closed, live, res);
        return res;
    }

    // ───────────────────────── zakres czasu (profile, statystyki) ─────────────────────────
    private readonly Dictionary<(long, long), FootprintBar?> _range = [];
    private FootprintAccumulator? _liveR; private TickDay? _liveRTd; private int _liveRStart, _liveRPos; private long _liveRMinute;

    /// <summary>
    /// Minuty o czasie z [<paramref name="fromSec"/>, <paramref name="toSec"/>) sklejone w jedną świecę poziomów (profil okresu). W replayu minuty od kursora w górę są odcięte,
    /// minuta kursora liczy się z ticków do T (nic z przyszłości). Zamknięta część jest pamiętana, więc kolejne klatki dokładają tylko minutę w budowie.
    /// Null = brak ticków w zakresie albo dzień jeszcze się liczy (<paramref name="pending"/>).
    /// </summary>
    public FootprintBar? Range(long fromSec, long toSec, ReplayEngine? engine, out bool pending)
    {
        pending = false;
        fromSec = M1Builder.FloorDiv(fromSec, 60) * 60;
        var limit = engine is null ? long.MaxValue : engine.OpenMinuteSec;
        var closedTo = Math.Min(toSec, limit);
        FootprintBar? closed = null;
        if (closedTo > fromSec)
        {
            if (!_range.TryGetValue((fromSec, closedTo), out closed))
            {
                var mg = new FootprintMerger();
                for (var dayStart = M1Builder.FloorDiv(fromSec, 86400) * 86400; dayStart < closedTo; dayStart += 86400)
                {
                    var dayStr = ReplayEngine.UtcDay(dayStart * 1_000_000L);
                    if (!_store.HasDay(dayStr)) continue;
                    if (!_store.TryGetDay(dayStr, out var bars)) { _store.Prefetch(dayStr); pending = true; continue; }
                    int lo = 0, hi = bars.Length;
                    while (lo < hi) { var m = (lo + hi) >>> 1; if (bars[m].Time < fromSec) lo = m + 1; else hi = m; }
                    for (var q = lo; q < bars.Length && bars[q].Time < closedTo; q++) mg.Add(bars[q]);
                }
                if (pending) return null;
                closed = mg.IsEmpty ? null : mg.ToBar(fromSec);
                if (_range.Count > 300) _range.Clear();
                _range[(fromSec, closedTo)] = closed;
            }
        }
        if (engine is null || toSec <= limit || !engine.TryGetLiveTicks(out var td, out var ls, out var le, out var lm) || lm < fromSec || lm >= toSec) return closed;

        _liveR ??= new FootprintAccumulator(_inst.TickSize);
        if (!ReferenceEquals(td, _liveRTd) || ls != _liveRStart || le < _liveRPos || lm != _liveRMinute)
        {
            _liveR.Reset(); _liveRTd = td; _liveRStart = ls; _liveRPos = ls; _liveRMinute = lm;
        }
        for (var i = _liveRPos; i < le; i++) _liveR.Add(td.Price[i], td.Volume[i], td.Aggressor[i]);
        _liveRPos = le;
        if (closed is null) return _liveR.ToBar(lm);
        var m2 = new FootprintMerger();
        m2.Add(closed); m2.Add(_liveR.ToBar(lm));
        return m2.ToBar(fromSec);
    }
}
