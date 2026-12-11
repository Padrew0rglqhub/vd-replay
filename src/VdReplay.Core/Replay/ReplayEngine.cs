using System.Globalization;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Replay;

public enum AdvanceStatus
{
    /// <summary>Zrobione (kursor dotarł do celu / następnego ticka).</summary>
    Done,
    /// <summary>Brakuje w pamięci dnia z tickami (<see cref="AdvanceResult.Day"/>) — wczytaj go poza wątkiem UI i ponów to samo wywołanie.</summary>
    Waiting,
    /// <summary>Koniec archiwum.</summary>
    End,
    /// <summary>Odrzucone: skok do tyłu w sesji jest niedozwolony.</summary>
    Rejected,
}

public readonly record struct AdvanceResult(AdvanceStatus Status, string? Day = null)
{
    public static readonly AdvanceResult Done = new(AdvanceStatus.Done);
    public static readonly AdvanceResult End = new(AdvanceStatus.End);
    public static readonly AdvanceResult Rejected = new(AdvanceStatus.Rejected);
    public static AdvanceResult Waiting(string day) => new(AdvanceStatus.Waiting, day);
}

/// <summary>
/// Silnik replaya po tickach (bez UI). Kursor czasu T (µs, epoch UTC): ticki o czasie &lt;= T są „zużyte”. Wykres (<see cref="Items"/>/<see cref="Count"/>)
/// zawiera świece zamknięte przed minutą T oraz świecę w budowie z ticków do T — niczego z przyszłości. Zamknięte minuty pochodzą z cache M1
/// (Seek) lub z ticków (odtwarzanie; są z nimi zgodne co do bajtu — ta sama <see cref="M1Accumulator"/>). Okres bez ticków (początek archiwum MNQ,
/// sam M1) odtwarza się minuta po minucie. Skok do tyłu jest odrzucany. Wszystkie wywołania z jednego wątku naraz.
/// </summary>
public sealed class ReplayEngine
{
    public const long MinuteUs = 60_000_000L;
    /// <summary>Przerwy w tickach dłuższe niż to (weekend, przerwa 17–18 NY) są przeskakiwane podczas odtwarzania.</summary>
    public const long GapSkipUs = 30 * 60 * 1_000_000L;

    private readonly Instrument _inst;
    private readonly M1Bar[] _m1;
    private readonly ITickDayProvider? _provider;
    private readonly long _tickStartUs, _startUs, _endUs;

    private ChartInterval _iv;
    private SessionMode _mode;
    private CandleBuilder _b;

    private bool _init;
    private long _cursor;
    private long _closedUntil = long.MinValue;     // s: builder zawiera wszystkie M1 o Time < tej wartości
    private M1Accumulator _acc;
    private bool _hasAcc;
    private TickDay? _td;
    private string? _tdDay;
    private int _pos;
    private string? _minDay;                        // najwcześniejszy dzień, od którego wolno szukać następnego pliku
    private long _lastTickUs = long.MinValue;

    /// <summary>Zamknięto minutę zbudowaną z ticków (do testów zgodności z cache i — później — footprintu).</summary>
    public event Action<M1Bar>? MinuteClosed;

    public ReplayEngine(Instrument inst, M1Bar[] m1, ITickDayProvider? provider, long tickStartSec, ChartInterval iv, SessionMode mode)
    {
        _inst = inst; _m1 = m1; _provider = provider; _iv = iv; _mode = mode;
        _tickStartUs = provider is null ? long.MaxValue : tickStartSec * 1_000_000L;
        _startUs = m1.Length > 0 ? m1[0].Time * 1_000_000L : 0;
        _endUs = m1.Length > 0 ? m1[^1].Time * 1_000_000L + MinuteUs - 1 : 0;
        _b = new CandleBuilder(iv, mode, inst);
    }

    public Instrument Instrument => _inst;
    /// <summary>Źródło ticków (null = sam M1). Silniki tego samego symbolu mogą dzielić jedno źródło.</summary>
    public ITickDayProvider? Provider => _provider;
    /// <summary>Po pierwszym <see cref="Seek"/>.</summary>
    public bool Initialized => _init;
    public ChartInterval Interval => _iv;
    public SessionMode Mode => _mode;
    public bool RthSkip { get; set; }
    /// <summary>Replay jest teraz odtwarzany (Play) — ustawia ViewModel; wykres używa tego do dźwięku nowych Big trades (tylko podczas odtwarzania).</summary>
    public bool Playing { get; set; }
    public long CursorUs => _cursor;
    public long StartLimitUs => _startUs;
    public long EndLimitUs => _endUs;
    public bool AtEnd => _init && _cursor >= _endUs;
    public bool IsTickMode => _cursor >= _tickStartUs;
    public Candle[] Items => _b.Items;
    public int Count => _b.Count;
    /// <summary>Minuta w budowie (z ticków do T) lub null.</summary>
    public M1Bar? Partial => _hasAcc ? _acc.ToBar() : null;

    // ───────────────────────── wykres ─────────────────────────
    /// <summary>Przebudowuje świece dla nowego interwału/sesji z zamkniętych M1 (kursor bez zmian). Ciężkie — wołać poza wątkiem UI.</summary>
    public void Rebuild(ChartInterval iv, SessionMode mode)
    {
        _iv = iv; _mode = mode;
        var end = LowerBound(_closedUntil);
        var b = new CandleBuilder(iv, mode, _inst, iv == ChartInterval.M1 ? end : Math.Max(64, end / Math.Max(1, iv.Minutes / 2)));
        for (var i = 0; i < end; i++) b.Add(in _m1[i]);
        _b = b;
        Publish();
    }

    private void Publish()
    {
        if (_hasAcc) _b.SetPartial(_acc.Minute, _acc.Open, _acc.High, _acc.Low, _acc.Close, _acc.Volume);
        else _b.ClearPartial();
        _b.Materialize();
    }

    /// <summary>
    /// Ticki minuty w budowie (do kursora włącznie): <paramref name="td"/>[<paramref name="start"/>, <paramref name="end"/>) — dla footprintu bieżącej świecy.
    /// false = brak ticków minuty w pamięci (okres bez ticków, minuta z poprzedniego dnia pliku, kursor przed pierwszym tickiem minuty).
    /// </summary>
    public bool TryGetLiveTicks(out TickDay td, out int start, out int end, out long minuteSec)
    {
        td = null!; start = end = 0; minuteSec = 0;
        if (!_hasAcc || _td is null || _tdDay is null) return false;
        var minute = _acc.Minute;
        if (UtcDay(minute * 1_000_000L) != _tdDay) return false;
        td = _td; minuteSec = minute; start = LowerBound(td, minute * 1_000_000L); end = _pos;
        return end > start;
    }

    /// <summary>Minuty o czasie &lt; tej wartości (s) są zamknięte (kursor leży w minucie o tym czasie); używane do odcięcia przyszłości w footprincie.</summary>
    public long OpenMinuteSec => FloorMin(_cursor);

    // ───────────────────────── kursor ─────────────────────────
    /// <summary>Ustawia kursor (tylko do przodu): zamknięte minuty bierze z cache, minutę w budowie odtwarza z ticków. Pierwsze wywołanie ustawia stan początkowy.</summary>
    public AdvanceResult Seek(long target) => SeekCore(target, back: false);

    /// <summary>
    /// Cofnięcie (lub ustawienie) kursora na <paramref name="target"/>: stan jest przeliczany od nowa dla tego T — świece z cache M1 sprzed bieżącej minuty, minuta w budowie z ticków ≤ T,
    /// niczego z przyszłości (jak po Seek na świeżym silniku). Do przodu zachowuje się jak <see cref="Seek"/>. Przy <see cref="AdvanceStatus.Waiting"/> nic się nie zmienia — ponów po wczytaniu dnia.
    /// </summary>
    public AdvanceResult Rewind(long target) => SeekCore(target, back: true);

    /// <summary>Koniec ostatniej minuty z danymi, która leży w całości przed minutą kursora (µs) — do przeskakiwania luk przy cofaniu.</summary>
    public long PrevDataEndUs(long us)
    {
        var idx = LowerBound(FloorMin(us));
        return idx <= 0 ? _startUs : (_m1[idx - 1].Time + 60) * 1_000_000L;
    }

    /// <summary>Ostatnie zamknięcie RTH (pon–pt) nie później niż <paramref name="us"/>.</summary>
    public long PrevRthCloseUs(long us)
    {
        var day = MarketTime.ToNewYork(M1Builder.FloorDiv(us, 1_000_000L)).Date;
        for (var k = 0; k < 14; k++)
        {
            var d = day.AddDays(-k);
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var t = ToUs(NyToUtc(d + _inst.RthClose));
            if (t <= us) return t;
        }
        return us;
    }

    private AdvanceResult SeekCore(long target, bool back)
    {
        target = Math.Min(target, _endUs);
        if (_init && target < _cursor && !back) return AdvanceResult.Rejected;
        if (target < _startUs) target = _startUs;
        var tm = FloorMin(target);

        TickDay? td = null; string? day = null;
        if (target >= _tickStartUs && _provider is not null)
        {
            day = UtcDay(target);
            if (HasDay(day) && !_provider.TryGet(day, out td!)) return AdvanceResult.Waiting(day);
            if (td is null) day = null;
        }

        if (_init && target < _cursor)
        {
            _b.TruncateTo(_m1, LowerBound(tm));      // cofanie: builder ma tylko minuty < tm
            _closedUntil = tm; _lastTickUs = long.MinValue;
        }
        AddCacheBars(tm);
        _hasAcc = false;
        _td = td; _tdDay = day; _minDay = null; _pos = 0;
        if (td is not null)
        {
            _pos = UpperBound(td, target);
            var s = LowerBound(td, tm * 1_000_000L);
            if (s < _pos)
            {
                _acc.Start(tm, td.Price[s]);
                for (var i = s; i < _pos; i++) _acc.Add(td.Price[i], td.Volume[i], td.Aggressor[i]);
                _hasAcc = true;
                _lastTickUs = td.TimeUs[_pos - 1];
            }
            PrefetchAfter(day!);
        }
        _cursor = target; _init = true;
        Publish();
        return AdvanceResult.Done;
    }

    /// <summary>Zużywa ticki do czasu <paramref name="target"/> włącznie (kursor = target). Wywołanie można ponowić po <see cref="AdvanceStatus.Waiting"/>.</summary>
    public AdvanceResult AdvanceTo(long target) => AdvanceCore(target, -1);

    /// <summary>Odtwarzanie: o <paramref name="deltaUs"/> czasu rynkowego (z przeskokiem przerw bez ticków i — w RTH z opcją — nocy do otwarcia).</summary>
    public AdvanceResult Play(long deltaUs)
    {
        if (AtEnd) return AdvanceResult.End;
        var target = _cursor + deltaUs;
        if (RthSkip && _mode == SessionMode.Rth)
        {
            if (!IsRth(_cursor)) target = NextRthOpenUs(_cursor);
            else { var close = RthCloseUs(_cursor); if (target > close) target = close; }
        }
        else if (PeekNext(out var nt, out _) == AdvanceStatus.Done && nt - _cursor > GapSkipUs && nt > target) target = nt;
        return AdvanceCore(target, -1);
    }

    /// <summary>Krok: następny tick (w okresie bez ticków — następna minuta z M1).</summary>
    public AdvanceResult StepTick()
    {
        var st = PeekNext(out var nt, out var day);
        if (st == AdvanceStatus.Waiting) return AdvanceResult.Waiting(day!);
        if (st != AdvanceStatus.Done) return AdvanceResult.End;
        return AdvanceCore(nt, -1);
    }

    /// <summary>Krok: do momentu, w którym zaczyna się następna świeca bieżącego interwału (pierwszy tick nowej świecy).</summary>
    public AdvanceResult StepCandle()
    {
        if (AtEnd) return AdvanceResult.End;
        return AdvanceCore(_endUs, _b.Count);
    }

    /// <summary>Do przodu o <paramref name="deltaUs"/> (skoki „+15 min”, „+1 h”).</summary>
    public AdvanceResult Jump(long targetUs) => Seek(targetUs);

    private AdvanceResult AdvanceCore(long target, int stopCount)
    {
        if (target < _cursor) return AdvanceResult.Rejected;
        target = Math.Min(target, _endUs);
        var stop = stopCount >= 0;

        // okres bez ticków: minuta po minucie z cache
        if (_cursor < _tickStartUs)
        {
            var lim = Math.Min(target, _tickStartUs);
            if (stop)
            {
                for (;;)
                {
                    var idx = LowerBound(_closedUntil);
                    if (idx >= _m1.Length) break;
                    var e = (_m1[idx].Time + 60) * 1_000_000L;
                    if (e > lim || e <= _cursor) break;
                    AddCacheBars(_m1[idx].Time + 60);
                    _cursor = e; Publish();
                    if (_b.Count != stopCount) return AdvanceResult.Done;
                }
                if (lim >= _tickStartUs) { _cursor = Math.Max(_cursor, _tickStartUs - 1); }   // ticki od tickStart jeszcze nie zużyte
                else { _cursor = Math.Max(_cursor, lim); Publish(); return lim >= _endUs ? AdvanceResult.End : AdvanceResult.Done; }
            }
            else
            {
                AddCacheBars(FloorMin(lim));
                _cursor = Math.Min(lim, _tickStartUs - 1); Publish();
                if (target < _tickStartUs) { _cursor = target; return AdvanceResult.Done; }
            }
        }

        for (;;)
        {
            if (_td is not null)
            {
                var td = _td; var n = td.Count; var tt = td.TimeUs; var pos = _pos;
                while (pos < n && tt[pos] <= target)
                {
                    var changed = Consume(td, pos);
                    pos++;
                    if (stop && changed)
                    {
                        _pos = pos; _cursor = tt[pos - 1];
                        Publish();
                        if (_b.Count != stopCount)
                        {
                            while (pos < n && tt[pos] == _cursor) { Consume(td, pos); pos++; }
                            _pos = pos; Publish();
                            return AdvanceResult.Done;
                        }
                    }
                }
                _pos = pos;
                if (pos < n) { _cursor = Math.Max(_cursor, target); Publish(); return AdvanceResult.Done; }
                var dayEnd = DayEndUs(_tdDay!);
                if (target < dayEnd) { _cursor = Math.Max(_cursor, target); Publish(); return AdvanceResult.Done; }
                _minDay = NextDay(_tdDay!); _td = null; _tdDay = null;
            }

            var from = MaxDay(UtcDay(_cursor), _minDay);
            var d = FirstDayAtOrAfter(from);
            if (d is null || _provider is null)
            {
                _cursor = Math.Max(_cursor, _lastTickUs);
                if (!stop || _cursor < target) _cursor = Math.Max(_cursor, Math.Min(target, _endUs));
                Publish();
                return _cursor >= _endUs ? AdvanceResult.End : AdvanceResult.Done;
            }
            if (DayStartUs(d) > target)
            {
                if (!stop) { _cursor = Math.Max(_cursor, target); Publish(); return AdvanceResult.Done; }
                _cursor = Math.Max(_cursor, _lastTickUs); // szukamy nowej świecy dalej niż cel — nic więcej nie zużyjemy
                Publish();
                return AdvanceResult.Done;
            }
            if (!_provider.TryGet(d, out var next))
            {
                _cursor = Math.Max(_cursor, _lastTickUs); Publish();
                return AdvanceResult.Waiting(d);
            }
            _td = next; _tdDay = d; _pos = UpperBound(next, _cursor);
            PrefetchAfter(d);
        }
    }

    /// <summary>true = zaczęła się nowa minuta (poprzednia została zamknięta).</summary>
    private bool Consume(TickDay td, int i)
    {
        var t = td.TimeUs[i];
        var m = MarketMinuteSec(t);
        var changed = false;
        if (!_hasAcc || m != _acc.Minute)
        {
            if (_hasAcc)
            {
                var bar = _acc.ToBar();
                _b.Add(in bar);
                MinuteClosed?.Invoke(bar);
            }
            _acc.Start(m, td.Price[i]); _hasAcc = true; _closedUntil = m;
            changed = true;
        }
        _acc.Add(td.Price[i], td.Volume[i], td.Aggressor[i]);
        _lastTickUs = t;
        return changed;
    }

    /// <summary>Czas następnego zdarzenia: tick (lub koniec minuty z M1 w okresie bez ticków).</summary>
    public AdvanceStatus PeekNext(out long timeUs, out string? waitDay)
    {
        timeUs = 0; waitDay = null;
        if (!_init) return AdvanceStatus.End;
        if (_cursor < _tickStartUs)
        {
            var idx = LowerBound(_closedUntil);
            if (idx < _m1.Length && _m1[idx].Time * 1_000_000L < _tickStartUs)
            {
                timeUs = (_m1[idx].Time + 60) * 1_000_000L;
                return AdvanceStatus.Done;
            }
        }
        if (_provider is null) return AdvanceStatus.End;
        if (_td is not null && _pos < _td.Count) { timeUs = _td.TimeUs[_pos]; return AdvanceStatus.Done; }
        var from = _td is not null ? MaxDay(NextDay(_tdDay!), _minDay) : MaxDay(UtcDay(_cursor), _minDay);
        var d = FirstDayAtOrAfter(from);
        if (d is null) return AdvanceStatus.End;
        if (!_provider.TryGet(d, out var next)) { _provider.Prefetch(d); waitDay = d; return AdvanceStatus.Waiting; }
        if (next.Count == 0) return AdvanceStatus.End;
        timeUs = Math.Max(next.TimeUs[0], _cursor + 1);
        return AdvanceStatus.Done;
    }

    // ───────────────────────── pomocnicze ─────────────────────────
    private void AddCacheBars(long untilSec)
    {
        var i = LowerBound(_closedUntil);
        for (; i < _m1.Length && _m1[i].Time < untilSec; i++) _b.Add(in _m1[i]);
        if (untilSec > _closedUntil) _closedUntil = untilSec;
    }

    private int LowerBound(long timeSec)
    {
        int lo = 0, hi = _m1.Length;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (_m1[m].Time < timeSec) lo = m + 1; else hi = m; }
        return lo;
    }

    private static int LowerBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }

    private static int UpperBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] <= us) lo = m + 1; else hi = m; }
        return lo;
    }

    private void PrefetchAfter(string day)
    {
        var d = FirstDayAtOrAfter(NextDay(day));
        if (d is not null) _provider?.Prefetch(d);
    }

    private static long FloorMin(long us) => MarketMinuteSec(us);
    private static long MarketMinuteSec(long us) => M1Builder.FloorDiv(us, MinuteUs) * 60;

    public static string UtcDay(long us) => MarketTime.Epoch.AddTicks(us * 10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTime ParseDay(string day) => DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    private static long DayStartUs(string day) => (ParseDay(day) - MarketTime.Epoch).Ticks / 10;
    private static long DayEndUs(string day) => DayStartUs(day) + 86_400L * 1_000_000L;
    private static string NextDay(string day) => ParseDay(day).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string MaxDay(string a, string? b) => b is not null && string.CompareOrdinal(b, a) > 0 ? b : a;

    private bool HasDay(string day)
    {
        var days = _provider!.Days; int lo = 0, hi = days.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (string.CompareOrdinal(days[m], day) < 0) lo = m + 1; else hi = m; }
        return lo < days.Count && days[lo] == day;
    }

    private string? FirstDayAtOrAfter(string day)
    {
        if (_provider is null) return null;
        var days = _provider.Days; int lo = 0, hi = days.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (string.CompareOrdinal(days[m], day) < 0) lo = m + 1; else hi = m; }
        return lo < days.Count ? days[lo] : null;
    }

    // ───────────────────────── czas rynkowy (NY) ─────────────────────────
    private static long ToUs(DateTime utc) => (utc - MarketTime.Epoch).Ticks / 10;
    private static DateTime NyToUtc(DateTime nyLocal) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nyLocal, DateTimeKind.Unspecified), MarketTime.NewYork);

    public bool IsRth(long us)
    {
        var sec = M1Builder.FloorDiv(us, 1_000_000L);
        var ny = MarketTime.ToNewYork(sec).TimeOfDay;
        return ny >= _inst.RthOpen && ny < _inst.RthClose;
    }

    /// <summary>Pierwsze otwarcie RTH (pon–pt) po <paramref name="us"/>.</summary>
    public long NextRthOpenUs(long us)
    {
        var day = MarketTime.ToNewYork(M1Builder.FloorDiv(us, 1_000_000L)).Date;
        for (var k = 0; k < 14; k++)
        {
            var d = day.AddDays(k);
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var t = ToUs(NyToUtc(d + _inst.RthOpen));
            if (t > us) return t;
        }
        return us;
    }

    public long RthCloseUs(long us) =>
        ToUs(NyToUtc(MarketTime.ToNewYork(M1Builder.FloorDiv(us, 1_000_000L)).Date + _inst.RthClose));

    /// <summary>Następny początek dnia handlowego (18:00 NY po <paramref name="us"/>; piątek/sobota → niedziela 18:00).</summary>
    public static long NextTradingDayStartUs(long us)
    {
        var day = MarketTime.ToNewYork(M1Builder.FloorDiv(us, 1_000_000L)).Date;
        for (var k = 0; k < 8; k++)
        {
            var d = day.AddDays(k);
            if (d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday) continue;
            var t = ToUs(NyToUtc(d.AddHours(18)));
            if (t > us) return t;
        }
        return us;
    }
}
