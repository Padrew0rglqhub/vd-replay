using System.Globalization;

namespace VdReplay.Core.Depth;

/// <summary>
/// Dane księgi dla apki: pliki <c>&lt;korzeń&gt;/&lt;SYMBOL&gt;/YYYY-MM-DD.parquet</c> (jeden plik = jedna doba UTC) w kilku korzeniach
/// (folder wskazany w ustawieniach, &lt;data&gt;/depth, &lt;archiwum&gt;/ksiega) — pierwszy korzeń z plikiem wygrywa, nic nie jest kopiowane.
/// Dni wczytywane leniwie (w tle albo na żądanie) i trzymane w pamięci najwyżej <see cref="MaxDays"/> naraz (najdawniej użyty wypada).
/// </summary>
public sealed class DepthStore
{
    private readonly object _lock = new();
    private readonly Dictionary<(string, DateOnly), DepthDay> _loaded = [];
    private readonly LinkedList<(string, DateOnly)> _lru = new();
    private readonly HashSet<(string, DateOnly)> _inflight = [];
    private readonly Dictionary<(string, DateOnly), string> _failed = [];
    private readonly Dictionary<string, SortedDictionary<DateOnly, string>> _index = new(StringComparer.OrdinalIgnoreCase);

    public DepthStore(IEnumerable<string?> roots, int maxDays = 2)
    {
        Roots = [.. roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        MaxDays = Math.Max(1, maxDays);
    }

    /// <summary>Korzenie domyślne: ustawienie usera, &lt;data&gt;/depth, &lt;archiwum&gt;/ksiega (folder nagrywarki).</summary>
    public static DepthStore Default(string? userRoot, string? dataDir, string? archiveRoot) =>
        new([userRoot, dataDir is null ? null : Path.Combine(dataDir, "depth"), archiveRoot is null ? null : Path.Combine(archiveRoot, "ksiega")]);

    public IReadOnlyList<string> Roots { get; }
    public int MaxDays { get; }
    /// <summary>Dzień wczytany w tle (wątek puli) — wykresy i DOM przerysowują się.</summary>
    public event Action<string, DateOnly>? Loaded;

    public static DateOnly UtcDay(long tUs) => DateOnly.FromDateTime(DateTime.UnixEpoch.AddTicks(Math.Max(0, tUs) * 10));

    /// <summary>Dni z plikiem dla symbolu (lista folderów czytana raz; <see cref="Rescan"/> odświeża).</summary>
    public IReadOnlyCollection<DateOnly> Days(string symbol) => Index(symbol).Keys;

    public bool HasSymbol(string symbol) => Index(symbol).Count > 0;

    public string? FileFor(string symbol, DateOnly day) => Index(symbol).TryGetValue(day, out var p) ? p : null;

    public void Rescan() { lock (_lock) _index.Clear(); }

    private SortedDictionary<DateOnly, string> Index(string symbol)
    {
        lock (_lock)
        {
            if (_index.TryGetValue(symbol, out var have)) return have;
            var d = new SortedDictionary<DateOnly, string>();
            foreach (var root in Roots)
            {
                var dir = Path.Combine(root, symbol);
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.parquet"))
                        if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                            d.TryAdd(day, f);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            _index[symbol] = d;
            return d;
        }
    }

    /// <summary>Dzień już w pamięci (bez czytania dysku).</summary>
    public DepthDay? TryGet(string symbol, DateOnly day)
    {
        lock (_lock)
        {
            if (!_loaded.TryGetValue((symbol, day), out var d)) return null;
            Touch((symbol, day));
            return d;
        }
    }

    /// <summary>Błąd ostatniego wczytania (plik uszkodzony / zły format); null = brak błędu.</summary>
    public string? Error(string symbol, DateOnly day) { lock (_lock) return _failed.GetValueOrDefault((symbol, day)); }

    public bool IsLoading(string symbol, DateOnly day) { lock (_lock) return _inflight.Contains((symbol, day)); }

    /// <summary>Wczytuje dzień synchronicznie (MCP, testy); null = brak pliku albo błąd.</summary>
    public DepthDay? Load(string symbol, DateOnly day)
    {
        if (TryGet(symbol, day) is { } have) return have;
        if (FileFor(symbol, day) is not { } path) return null;
        lock (_lock) if (_failed.ContainsKey((symbol, day))) return null;
        try
        {
            // Parquet.Net jest asynchroniczny w środku: czytanie poza kontekstem synchronizacji (wątek UI WPF zakleszczyłby się na GetResult)
            var d = Task.Run(() => DepthReader.Read(path, symbol, day)).GetAwaiter().GetResult();
            lock (_lock)
            {
                if (_loaded.TryGetValue((symbol, day), out var other)) return other;
                _loaded[(symbol, day)] = d; Touch((symbol, day));
                while (_loaded.Count > MaxDays && _lru.Last is { } old) { _loaded.Remove(old.Value); _lru.RemoveLast(); }
            }
            return d;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            lock (_lock) _failed[(symbol, day)] = ex.Message;
            return null;
        }
    }

    /// <summary>Dzień z pamięci albo start wczytania w tle (po wczytaniu <see cref="Loaded"/>); null = jeszcze nie ma / brak pliku.</summary>
    public DepthDay? GetOrRequest(string symbol, DateOnly day)
    {
        if (TryGet(symbol, day) is { } have) return have;
        if (FileFor(symbol, day) is null) return null;
        lock (_lock)
        {
            if (_failed.ContainsKey((symbol, day)) || !_inflight.Add((symbol, day))) return null;
        }
        Task.Run(() =>
        {
            DepthDay? d = null;
            try { d = Load(symbol, day); }
            finally { lock (_lock) _inflight.Remove((symbol, day)); }
            if (d is not null) Loaded?.Invoke(symbol, day);
        });
        return null;
    }

    /// <summary>Stan księgi symbolu na czas t (wczytuje dzień synchronicznie); null = brak danych / luka.</summary>
    public DepthBook? At(string symbol, long tUs, int levels = int.MaxValue) => Load(symbol, UtcDay(tUs))?.At(tUs, levels);

    /// <summary>Łączna pamięć wczytanych dni (bajty).</summary>
    public long LoadedBytes { get { lock (_lock) return _loaded.Values.Sum(d => d.Bytes); } }
    public int LoadedCount { get { lock (_lock) return _loaded.Count; } }

    private void Touch((string, DateOnly) k)
    {
        _lru.Remove(k);
        _lru.AddFirst(k);
    }
}
