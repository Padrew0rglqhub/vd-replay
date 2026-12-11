using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.OrderFlow;

/// <summary>
/// Minutowe świece footprintu symbolu, dzień (UTC) po dniu, liczone z ticków przy pierwszym użyciu. W pamięci co najwyżej
/// <c>maxDays</c> dni (wypada najdawniej używany), jeden dzień ≈ 2 MB (NQ). Wczytania w tle są szeregowane (jedno naraz).
/// Cache na dysku nie jest potrzebny: przeliczenie dnia z ticków to jedno wczytanie pliku (patrz pomiary w raporcie).
/// </summary>
public sealed class FootprintStore
{
    private readonly Instrument _inst;
    private readonly string _dir;
    private readonly int _maxDays;
    private readonly object _lock = new(), _buildLock = new();
    private readonly Dictionary<string, (FootprintBar[] Bars, long Used)> _loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inflight = [], _failed = [];
    private readonly string[] _days;
    private long _tick;

    public FootprintStore(string archiveRoot, Instrument inst, int maxDays = 6)
    {
        _inst = inst; _maxDays = Math.Max(2, maxDays);
        _dir = inst.TickDir(archiveRoot);
        _days = CacheBuilder.ListDays(_dir).Select(d => d.Day).ToArray();
    }

    /// <summary>Magazyn z ticków podanych przez <paramref name="loader"/> (testy, źródła inne niż pliki archiwum).</summary>
    public FootprintStore(Instrument inst, IEnumerable<string> days, Func<string, TickDay> loader, int maxDays = 6)
    {
        _inst = inst; _maxDays = Math.Max(2, maxDays); _dir = "";
        _days = days.OrderBy(d => d, StringComparer.Ordinal).ToArray();
        _loader = loader;
    }

    private readonly Func<string, TickDay>? _loader;

    public Instrument Instrument => _inst;
    /// <summary>Dni z ticków, rosnąco (yyyy-MM-dd).</summary>
    public IReadOnlyList<string> Days => _days;
    /// <summary>Źródło już wczytanych ticków (np. replay) — oszczędza ponowne czytanie pliku; null/zwrot null = czytaj plik.</summary>
    public Func<string, TickDay?>? TickSource { get; set; }
    public Action<string, Exception>? OnError { get; set; }
    /// <summary>Dzień policzony w tle (wątek puli).</summary>
    public event Action<string>? DayReady;
    public int LoadedCount { get { lock (_lock) return _loaded.Count; } }
    public long ApproxBytes { get { lock (_lock) return _loaded.Values.Sum(v => v.Bars.Sum(b => 64L + b.Levels.Length * 32L)); } }

    public bool HasDay(string day) => Array.BinarySearch(_days, day, StringComparer.Ordinal) >= 0;

    public bool TryGetDay(string day, out FootprintBar[] bars)
    {
        lock (_lock)
        {
            if (_loaded.TryGetValue(day, out var v)) { _loaded[day] = (v.Bars, ++_tick); bars = v.Bars; return true; }
        }
        bars = [];
        return false;
    }

    /// <summary>Liczy dzień (blokuje; wołać poza wątkiem UI).</summary>
    public FootprintBar[] GetDay(string day)
    {
        if (TryGetDay(day, out var have)) return have;
        lock (_buildLock)
        {
            if (TryGetDay(day, out have)) return have;
            var td = TickSource?.Invoke(day) ?? _loader?.Invoke(day) ?? TickFiles.Read(_inst, Path.Combine(_dir, day + ".parquet"));
            var bars = FootprintDay.Build(td, _inst.TickSize);
            lock (_lock)
            {
                _loaded[day] = (bars, ++_tick);
                while (_loaded.Count > _maxDays)
                {
                    var oldest = _loaded.MinBy(kv => kv.Value.Used).Key;
                    _loaded.Remove(oldest);
                }
            }
            return bars;
        }
    }

    public void Prefetch(string day)
    {
        lock (_lock)
        {
            if (_loaded.ContainsKey(day) || _failed.Contains(day) || !_inflight.Add(day)) return;
        }
        Task.Run(() =>
        {
            try { GetDay(day); DayReady?.Invoke(day); }
            catch (Exception ex) { lock (_lock) _failed.Add(day); OnError?.Invoke(day, ex); }
            finally { lock (_lock) _inflight.Remove(day); }
        });
    }

    // ───────────────────────── surowe ticki (taśma T&S) ─────────────────────────
    private readonly Dictionary<string, (TickDay Td, long Used)> _ticks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ticksInflight = [], _ticksFailed = [];
    /// <summary>Dzień ticków wczytany w tle (wątek puli).</summary>
    public event Action<string>? TicksReady;

    /// <summary>Ticki dnia, jeśli są w pamięci (w pamięci najwyżej 2 dni).</summary>
    public bool TryGetTicks(string day, out TickDay td)
    {
        lock (_lock)
        {
            if (_ticks.TryGetValue(day, out var v)) { _ticks[day] = (v.Td, ++_tick); td = v.Td; return true; }
        }
        td = null!;
        return false;
    }

    /// <summary>Wczytuje ticki dnia w tle (replay: z już wczytanych przez silnik; inaczej z pliku); po zakończeniu <see cref="TicksReady"/>.</summary>
    public void PrefetchTicks(string day)
    {
        lock (_lock)
        {
            if (_ticks.ContainsKey(day) || _ticksFailed.Contains(day) || !_ticksInflight.Add(day)) return;
        }
        Task.Run(() =>
        {
            try
            {
                var td = (TickSource?.Invoke(day) ?? _loader?.Invoke(day) ?? TickFiles.Read(_inst, Path.Combine(_dir, day + ".parquet"))).EnsureSorted();
                lock (_lock)
                {
                    _ticks[day] = (td, ++_tick);
                    while (_ticks.Count > 2) _ticks.Remove(_ticks.MinBy(kv => kv.Value.Used).Key);
                }
                TicksReady?.Invoke(day);
            }
            catch (Exception ex) { lock (_lock) _ticksFailed.Add(day); OnError?.Invoke(day, ex); }
            finally { lock (_lock) _ticksInflight.Remove(day); }
        });
    }

    public void Clear() { lock (_lock) { _loaded.Clear(); _ticks.Clear(); } }
}
