using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Replay;

/// <summary>Źródło ticków dla replaya: pliki dni (UTC) symbolu. Wątkowo bezpieczne; silnik używa tylko TryGet (nie blokuje) i Prefetch.</summary>
public interface ITickDayProvider
{
    /// <summary>Dni z danymi, rosnąco (yyyy-MM-dd, porównanie porządkowe).</summary>
    IReadOnlyList<string> Days { get; }
    /// <summary>Dzień, jeśli jest w pamięci (bez wczytywania).</summary>
    bool TryGet(string day, out TickDay ticks);
    /// <summary>Wczytuje dzień (blokuje; wołać poza wątkiem UI).</summary>
    TickDay Load(string day);
    /// <summary>Zaczyna wczytywanie w tle.</summary>
    void Prefetch(string day);
    /// <summary>Odcisk źródła dnia (rozmiar i czas zapisu pliku); zmiana = dane dnia się zmieniły. 0 = brak odcisku (cache na dysku wtedy nie jest używany).</summary>
    long Stamp(string day) => 0;
}

/// <summary>
/// Ticki z archiwum &lt;archive&gt;/tiki/&lt;SYM&gt;/&lt;YYYY-MM-DD&gt;.parquet (dzień = doba UTC). Ta sama czystka co w cache (rozdzielenie kontraktów ES,
/// sortowanie). W pamięci co najwyżej <c>maxDays</c> dni (wypada najstarszy); wczytywania są szeregowane (jedno naraz — pilnuje RAM).
/// </summary>
public sealed class TickDayStore : ITickDayProvider
{
    private readonly Instrument _inst;
    private readonly string _dir;
    private readonly int _maxDays;
    private readonly object _lock = new();
    private readonly object _loadLock = new();
    private readonly SortedDictionary<string, TickDay> _loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inflight = [];

    public TickDayStore(string archiveRoot, Instrument inst, int maxDays = 3)
    {
        _inst = inst; _maxDays = Math.Max(2, maxDays);
        _dir = inst.TickDir(archiveRoot);
        var list = CacheBuilder.ListDays(_dir);
        Days = list.Select(d => d.Day).ToArray();
    }

    public IReadOnlyList<string> Days { get; }
    public Action<string, Exception>? OnError { get; set; }
    public int LoadedCount { get { lock (_lock) return _loaded.Count; } }

    public bool TryGet(string day, out TickDay ticks)
    {
        lock (_lock) return _loaded.TryGetValue(day, out ticks!);
    }

    public TickDay Load(string day)
    {
        if (TryGet(day, out var have)) return have;
        lock (_loadLock)
        {
            if (TryGet(day, out have)) return have;
            var t = TickFiles.Read(_inst, Path.Combine(_dir, day + ".parquet"));
            lock (_lock)
            {
                _loaded[day] = t;
                while (_loaded.Count > _maxDays) _loaded.Remove(_loaded.Keys.First());
            }
            return t;
        }
    }

    public void Prefetch(string day)
    {
        lock (_lock)
        {
            if (_loaded.ContainsKey(day) || !_inflight.Add(day)) return;
        }
        Task.Run(() =>
        {
            try { Load(day); }
            catch (Exception ex) { OnError?.Invoke(day, ex); }
            finally { lock (_lock) _inflight.Remove(day); }
        });
    }

    public long Stamp(string day)
    {
        var fi = new FileInfo(Path.Combine(_dir, day + ".parquet"));
        return fi.Exists ? (fi.LastWriteTimeUtc.Ticks * 31) ^ fi.Length : 0;
    }

    public void Clear() { lock (_lock) _loaded.Clear(); }
}
