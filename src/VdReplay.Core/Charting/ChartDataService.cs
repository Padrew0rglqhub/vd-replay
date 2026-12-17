using VdReplay.Core.Data;

namespace VdReplay.Core.Charting;

/// <summary>Ładuje M1 symbolu (dobudowując cache, jeśli trzeba). Budowy są szeregowane — jedna naraz, żeby nie mnożyć zużycia RAM.</summary>
public sealed class ChartDataService(string archiveRoot, string cacheDir)
{
    private static readonly object BuildLock = new();
    private readonly CacheBuilder _builder = new(archiveRoot, cacheDir);

    public string ArchiveRoot { get; } = archiveRoot;
    public string CacheDir { get; } = cacheDir;

    public M1Bar[] LoadM1(Instrument inst, IProgress<BuildProgress>? progress = null, CancellationToken ct = default, int? maxDays = null)
    {
        lock (BuildLock)
        {
            ct.ThrowIfCancellationRequested();
            return _builder.EnsureBuilt(inst, progress, ct, maxDays);
        }
    }

    private readonly Dictionary<(string Sym, int? MaxDays), (M1Bar[] Data, long Stamp)> _shared = [];

    /// <summary>
    /// Jak <see cref="LoadM1"/>, ale wykresy tego samego symbolu dzielą jedną tablicę M1 (RAM!). Tablica jest ponownie wczytywana tylko wtedy,
    /// gdy plik cache zmienił się od ostatniego wczytania (np. po dobudowie nowych dni).
    /// </summary>
    public M1Bar[] LoadM1Shared(Instrument inst, IProgress<BuildProgress>? progress = null, CancellationToken ct = default, int? maxDays = null)
    {
        lock (BuildLock)
        {
            ct.ThrowIfCancellationRequested();
            var key = (inst.DataName, maxDays);
            _builder.EnsureBuilt(inst, progress, ct, maxDays, loadResult: false);
            var fi = new FileInfo(M1Cache.BinPath(CacheDir, inst.DataName));
            var stamp = fi.Exists ? fi.LastWriteTimeUtc.Ticks ^ fi.Length : 0;
            if (_shared.TryGetValue(key, out var have) && have.Stamp == stamp) return have.Data;
            var data = _builder.EnsureBuilt(inst, progress, ct, maxDays);
            _shared[key] = (data, stamp);
            return data;
        }
    }

    private readonly Dictionary<string, Replay.TickDayStore> _tickStores = [];

    /// <summary>Wspólne źródło ticków symbolu (replay i podgląd świec V/T czytają te same dni — jedno wczytanie pliku).</summary>
    public Replay.TickDayStore TickStore(Instrument inst)
    {
        lock (_tickStores)
        {
            if (!_tickStores.TryGetValue(inst.DataName, out var s)) _tickStores[inst.DataName] = s = new Replay.TickDayStore(ArchiveRoot, inst);
            return s;
        }
    }

    private TickCandleDayCache? _vtCache;
    /// <summary>Pamięć podręczna dni świec V/T (pamięć + <c>&lt;cache&gt;/vt</c> na dysku), wspólna dla wszystkich wykresów.</summary>
    public TickCandleDayCache VtCache => _vtCache ??= new TickCandleDayCache(Path.Combine(CacheDir, "vt"));

    private readonly Dictionary<string, OrderFlow.FootprintStore> _footprints = [];

    /// <summary>Wspólny magazyn footprintu symbolu (dni liczone z ticków w tle) — wszystkie wykresy tego symbolu korzystają z jednego.</summary>
    public OrderFlow.FootprintStore Footprints(Instrument inst)
    {
        lock (_footprints)
        {
            if (!_footprints.TryGetValue(inst.DataName, out var s)) _footprints[inst.DataName] = s = new OrderFlow.FootprintStore(ArchiveRoot, inst);
            return s;
        }
    }

    /// <summary>Tylko dobudowuje cache symbolu (bez wczytywania go do pamięci) — do budowy w tle.</summary>
    public void EnsureCache(Instrument inst, IProgress<BuildProgress>? progress = null, CancellationToken ct = default)
    {
        lock (BuildLock)
        {
            ct.ThrowIfCancellationRequested();
            _builder.EnsureBuilt(inst, progress, ct, null, loadResult: false);
        }
    }

    /// <summary>Zakres cache M1 symbolu (pierwsza i ostatnia minuta, epoch s) bez wczytywania go do pamięci; null = brak cache.</summary>
    public M1Cache.Info? CacheRange(Instrument inst)
    {
        var i = M1Cache.ReadInfo(M1Cache.BinPath(CacheDir, inst.DataName));
        return i is { Count: > 0 } ? i : null;
    }

    /// <summary>Dni handlowe symbolu dostępne jako start sesji (pon–pt z danymi); pusty zbiór = brak cache.</summary>
    public SortedSet<DateOnly> TradingDays(Instrument inst) => Replay.SessionDays.Load(ArchiveRoot, CacheDir, inst);

    /// <summary>Pierwsza minuta zbudowana z ticków (epoch s); wcześniejsze minuty to sam M1 (legacy). Bez stanu cache: pierwsza minuta cache.</summary>
    public long FirstTickMinute(Instrument inst)
    {
        var st = M1Cache.ReadState(M1Cache.StatePath(CacheDir, inst.DataName));
        if (st is not null && st.FirstTickTime != long.MaxValue) return st.FirstTickTime;
        return CacheRange(inst)?.FirstTime ?? 0;
    }
}
