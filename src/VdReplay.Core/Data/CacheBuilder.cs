using System.Globalization;
using System.Text.RegularExpressions;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Data;

public sealed record BuildProgress(string Symbol, int Done, int Total, string Phase);

/// <summary>
/// Buduje i dobudowuje cache M1 symbolu z archiwum ticków — dzień po dniu (RAM!), z punktami kontrolnymi.
/// Archiwum: &lt;archive&gt;/tiki/&lt;SYM&gt;/&lt;YYYY-MM-DD&gt;.parquet (pliki zaczynające się od '_' pomijane).
/// </summary>
public sealed partial class CacheBuilder(string archiveRoot, string cacheDir)
{
    private const int CheckpointEveryDays = 100;

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}\.parquet$")]
    private static partial Regex DayFile();

    public string ArchiveRoot { get; } = archiveRoot;
    public string CacheDir { get; } = cacheDir;

    public static List<(string Day, string Path, long Size)> ListDays(string tickDir)
    {
        if (!Directory.Exists(tickDir)) return [];
        return new DirectoryInfo(tickDir).EnumerateFiles("*.parquet")
            .Where(f => !f.Name.StartsWith('_') && DayFile().IsMatch(f.Name))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => (Path.GetFileNameWithoutExtension(f.Name), f.FullName, f.Length))
            .ToList();
    }

    /// <summary>Zwraca komplet M1 symbolu po dobudowie brakujących dni. <paramref name="maxDays"/> ogranicza budowę do N ostatnich dni (tryb zrzutów). <paramref name="loadResult"/>=false: tylko dobuduj cache i zwróć pustą tablicę.</summary>
    public M1Bar[] EnsureBuilt(Instrument inst, IProgress<BuildProgress>? progress = null, CancellationToken ct = default, int? maxDays = null, bool loadResult = true)
    {
        var sym = inst.DataName;
        var bin = M1Cache.BinPath(CacheDir, sym);
        var statePath = M1Cache.StatePath(CacheDir, sym);

        var state = M1Cache.ReadState(statePath);
        if (M1Cache.ReadInfo(bin) is null || state is null || state.Symbol != sym)
            state = new CacheState { Symbol = sym };   // brak/uszkodzony cache: budowa od zera (stary plik zostanie nadpisany)
        var freshStart = state.Days.Count == 0 && !state.LegacyDone;

        var days = ListDays(inst.TickDir(ArchiveRoot));
        if (maxDays is { } md && days.Count > md) days = days.GetRange(days.Count - md, md);
        var todo = days.Where(d => !state.Days.TryGetValue(d.Day, out var sz) || sz != d.Size).ToList();

        var legacyPath = inst.LegacyM1 is null || maxDays is not null ? null : Path.Combine(ArchiveRoot, inst.LegacyM1);
        if (legacyPath is not null && !File.Exists(legacyPath)) legacyPath = null;
        var needLegacy = legacyPath is not null && !state.LegacyDone;

        if (todo.Count == 0 && !needLegacy) return loadResult ? M1Cache.Read(bin) ?? [] : [];

        var fresh = new List<M1Bar>(CheckpointEveryDays * 1500);
        var doneDays = new Dictionary<string, long>();
        for (var i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new BuildProgress(inst.UiName, i, todo.Count, "ticks"));
            var d = todo[i];
            var ticks = ParquetReaders.ReadTicks(d.Path);
            if (inst.RollThreshold is { } thr) ticks = ContractSplitter.Filter(ticks, thr);
            fresh.AddRange(M1Builder.FromTicks(ticks));
            doneDays[d.Day] = d.Size;

            if ((i + 1) % CheckpointEveryDays == 0 && i + 1 < todo.Count)
            {
                Commit(fresh, doneDays, state, legacyPath, bin, statePath, freshStart);
                freshStart = false;
                fresh.Clear(); doneDays.Clear();
            }
        }
        ParquetReaders.ReleaseBuffers();
        progress?.Report(new BuildProgress(inst.UiName, todo.Count, todo.Count, "saving"));
        Commit(fresh, doneDays, state, legacyPath, bin, statePath, freshStart);
        fresh = null!;
        GC.Collect();
        return loadResult ? M1Cache.Read(bin) ?? [] : [];
    }

    /// <summary>
    /// Zapisuje świeże minuty do pliku. Typowo (nowe dni po istniejących) dopisuje na końcu bez wczytywania cache do RAM;
    /// przy dniu cofniętym w czasie, zmienionym pliku lub dołożeniu legacy — pełne scalenie.
    /// </summary>
    private static void Commit(List<M1Bar> fresh, Dictionary<string, long> doneDays, CacheState state,
                               string? legacyPath, string bin, string statePath, bool freshStart)
    {
        var info = freshStart ? null : M1Cache.ReadInfo(bin);
        var oldFirst = state.FirstTickTime;
        if (oldFirst == long.MaxValue && info is { Count: > 0 }) oldFirst = info.Value.FirstTime; // cache sprzed legacy: same ticki
        var newFirst = fresh.Count > 0 ? Math.Min(oldFirst, fresh.Min(b => b.Time)) : oldFirst;
        var legacyNow = legacyPath is not null && (!state.LegacyDone || newFirst < oldFirst);

        var ordered = true;
        for (var i = 1; i < fresh.Count; i++) if (fresh[i].Time <= fresh[i - 1].Time) { ordered = false; break; }

        if (!legacyNow && ordered && info is { } inf && (fresh.Count == 0 || fresh[0].Time > inf.LastTime))
        {
            M1Cache.Append(bin, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fresh));
        }
        else if (!legacyNow && ordered && info is { } inf2 && fresh.Count > 0 && fresh[0].Time <= inf2.LastTime && fresh[^1].Time >= inf2.LastTime)
        {
            // przebudowany został najnowszy dzień (np. plik dnia urósł): odcinamy ogon od jego pierwszej minuty i dopisujemy świeże
            M1Cache.TruncateFrom(bin, fresh[0].Time);
            M1Cache.Append(bin, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fresh));
        }
        else
        {
            var existing = info is null ? [] : (M1Cache.Read(bin) ?? []);
            M1Bar[] legacy = [];
            if (legacyNow)
            {
                // minuty sprzed pierwszego ticka pochodzą z legacy; stare minuty legacy (< oldFirst) zastępujemy świeżym odczytem
                if (state.LegacyDone) existing = existing.Where(b => b.Time >= oldFirst).ToArray();
                ParquetReaders.ReleaseBuffers();
                GC.Collect();
                legacy = ParquetReaders.ReadLegacyM1(legacyPath!, newFirst).ToArray();
                state.LegacyDone = true;
            }
            M1Cache.Write(bin, MergeLastWins(legacy, existing, fresh));
        }

        foreach (var kv in doneDays) state.Days[kv.Key] = kv.Value;
        state.FirstTickTime = newFirst;
        M1Cache.WriteState(statePath, state);
    }

    /// <summary>
    /// Skleja części (legacy, stary cache, świeże dni) w jedną tablicę posortowaną po czasie; przy powtórzonym czasie wygrywa
    /// część późniejsza (jak unique(keep="last") w starej platformie). Ścieżka typowa (części już po kolei) = jedna kopia.
    /// </summary>
    public static M1Bar[] MergeLastWins(M1Bar[] legacy, M1Bar[] existing, List<M1Bar> fresh)
    {
        var freshArr = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fresh);
        if (StrictlyAscending(legacy) && StrictlyAscending(existing) && StrictlyAscending(freshArr))
        {
            // części posortowane: scalanie liniowe (późniejsza część wygrywa), bez sortowania całości
            var ab = Merge2(legacy, existing);
            return Merge2(ab, freshArr);
        }
        var all = new M1Bar[legacy.Length + existing.Length + fresh.Count];
        legacy.CopyTo(all, 0);
        existing.CopyTo(all, legacy.Length);
        fresh.CopyTo(all, legacy.Length + existing.Length);
        var ordered = all.OrderBy(b => b.Time).ToArray(); // OrderBy jest stabilne
        var res = new List<M1Bar>(ordered.Length);
        foreach (var b in ordered)
        {
            if (res.Count > 0 && res[^1].Time == b.Time) res[^1] = b; else res.Add(b);
        }
        return res.ToArray();
    }

    private static bool StrictlyAscending(ReadOnlySpan<M1Bar> a)
    {
        for (var i = 1; i < a.Length; i++) if (a[i].Time <= a[i - 1].Time) return false;
        return true;
    }

    /// <summary>Scalenie dwóch posortowanych ciągów; przy równym czasie wygrywa <paramref name="b"/>.</summary>
    private static M1Bar[] Merge2(ReadOnlySpan<M1Bar> a, ReadOnlySpan<M1Bar> b)
    {
        if (a.Length == 0) return b.ToArray();
        if (b.Length == 0) return a.ToArray();
        int i = 0, j = 0, dup = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i].Time < b[j].Time) i++;
            else if (a[i].Time > b[j].Time) j++;
            else { dup++; i++; j++; }
        }
        var res = new M1Bar[a.Length + b.Length - dup];
        i = 0; j = 0; var k = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i].Time < b[j].Time) res[k++] = a[i++];
            else if (a[i].Time > b[j].Time) res[k++] = b[j++];
            else { res[k++] = b[j++]; i++; }
        }
        while (i < a.Length) res[k++] = a[i++];
        while (j < b.Length) res[k++] = b[j++];
        return res;
    }
}
