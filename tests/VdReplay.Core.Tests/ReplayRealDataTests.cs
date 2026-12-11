using System.Diagnostics;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using Xunit.Abstractions;

namespace VdReplay.Core.Tests;

/// <summary>
/// Test zgodności na prawdziwych danych: cały dzień ticków przegrany silnikiem replaya (tick po ticku) daje M1 identyczne z cache'em.
/// Wymaga archiwum i cache'u M1 (budowanego przez aplikację); bez nich testy są pomijane po cichu.
/// </summary>
public class ReplayRealDataTests(ITestOutputHelper output)
{
    private const string Archive = "";

    private static string? CacheDir()
    {
        var env = Environment.GetEnvironmentVariable("VDR_CACHE_DIR");
        var cands = new[] { env, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VdReplay", "cache") };
        return cands.FirstOrDefault(c => !string.IsNullOrEmpty(c) && Directory.Exists(c));
    }

    [Theory]
    [InlineData("NQ", "2026-08-18")]
    [InlineData("NQ", "2025-03-14")]
    [InlineData("ES", "2026-06-12")]
    [InlineData("MGC", "2026-08-18")]
    public void Full_Day_Replay_Equals_Cache_M1(string ui, string day)
    {
        var inst = Instrument.ByUiName(ui);
        var cache = CacheDir();
        var tickFile = Path.Combine(Archive, "tiki", inst.DataName, day + ".parquet");
        if (cache is null || !File.Exists(tickFile) || !File.Exists(M1Cache.BinPath(cache, inst.DataName))) { output.WriteLine("pominięto: brak archiwum/cache"); return; }

        var dayStart = (long)(DateTime.ParseExact(day, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) - MarketTime.Epoch).TotalSeconds;
        var want = M1Cache.ReadRange(M1Cache.BinPath(cache, inst.DataName), dayStart, dayStart + 86400)!;
        Assert.NotEmpty(want);

        var store = new TickDayStore(Archive, inst);
        var m1 = new[] { new M1Bar { Time = dayStart - 60 } }.Concat(want).ToArray();   // dodatkowa pusta minuta przed dniem: kursor startuje przed pierwszym tickiem
        var e = new ReplayEngine(inst, m1, store, dayStart - 60, ChartInterval.M1, SessionMode.Eth);
        var got = new List<M1Bar>();
        e.MinuteClosed += got.Add;

        var sw = Stopwatch.StartNew();
        Syn.Sync(store, () => e.Seek(dayStart * 1_000_000L - 1));
        var seekMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var r = Syn.Sync(store, () => e.AdvanceTo((dayStart + 86400) * 1_000_000L - 1));
        var playMs = sw.ElapsedMilliseconds;
        Assert.Equal(AdvanceStatus.Done, r.Status);
        if (e.Partial is { } p) got.Add(p);
        got.RemoveAll(b => b.Time < dayStart);

        var diffs = 0;
        var n = Math.Max(got.Count, want.Length);
        for (var i = 0; i < n; i++) if (i >= got.Count || i >= want.Length || !got[i].Equals(want[i])) diffs++;
        output.WriteLine($"{ui} {day}: cache {want.Length} min, replay {got.Count} min, różnic {diffs}; wczytanie+start {seekMs} ms, przegranie całego dnia {playMs} ms");
        Assert.Equal(want.Length, got.Count);
        Assert.Equal(0, diffs);
        Assert.True(store.LoadedCount <= 3);
    }
}
