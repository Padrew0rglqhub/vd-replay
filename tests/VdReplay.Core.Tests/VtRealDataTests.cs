using System.Diagnostics;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;
using Xunit.Abstractions;

namespace VdReplay.Core.Tests;

/// <summary>
/// Pomiary i zgodność świec V/T na prawdziwych tickach MNQ z archiwum (wolny dzień 2025-04-07 = jeden z największych w archiwum).
/// Bez archiwum test jest pomijany po cichu. Liczby (czasy) idą do wyjścia testu — uruchamiać w Release.
/// </summary>
public class VtRealDataTests(ITestOutputHelper output)
{
    private const string Archive = "";
    private static readonly Instrument Inst = Instrument.Nq;

    private static bool Have() => File.Exists(Path.Combine(Archive, "tiki", "MNQ", "2025-04-08.parquet"));

    private static double Ms(Stopwatch sw) => sw.Elapsed.TotalMilliseconds;

    private static ReplayEngine NewEngine(TickDayStore store, string iv, TickCandleDayCache cache, SessionMode mode = SessionMode.Eth)
    {
        // minimalne M1 (znaczniki początku/końca); świece V/T nie korzystają z M1
        var m1 = new[] { new M1Bar { Time = Syn.Us(2025, 4, 1, 0, 0) / 1_000_000L }, new M1Bar { Time = Syn.Us(2025, 4, 30, 0, 0) / 1_000_000L } };
        return new ReplayEngine(Inst, m1, store, m1[0].Time, ChartInterval.Parse(iv), mode, cache);
    }

    [Theory]
    [InlineData("1000V")] [InlineData("500T")]
    public void Measure_Build_Open_Older_And_Rewind(string ivText)
    {
        if (!Have()) { output.WriteLine("pominięto: brak archiwum"); return; }
        var iv = ChartInterval.Parse(ivText);
        var dir = Path.Combine(Path.GetTempPath(), "vdr-vt-real-" + Guid.NewGuid().ToString("N"));
        try
        {
            // A. jeden dzień: wczytanie plików (zimne) i samo budowanie (ticki w pamięci)
            var store = new TickDayStore(Archive, Inst, 6);
            var key = VtDay.KeyOf(Syn.Us(2025, 4, 7, 12, 0), false);
            var sw = Stopwatch.StartNew();
            foreach (var d in VtDay.UtcDays(VtDay.Window(key, false, Inst).StartUs, VtDay.Window(key, false, Inst).EndUs)) store.Load(d);
            var tRead = Ms(sw);
            sw.Restart();
            var day = VtHistory.GetDay(store, Inst, SessionMode.Eth, iv, key, null, store.Load);
            var tBuild = Ms(sw);
            output.WriteLine($"[{ivText}] day 2025-04-07 ETH: read 2 files {tRead:F0} ms, build {tBuild:F1} ms, {day.Count} candles");

            // zgodność: dzień złożony = ciągłe budowanie przez dwie doby UTC (całe 04-06..04-08)
            var cont = new TickCandleBuilder(iv, SessionMode.Eth, Inst);
            foreach (var d in new[] { "2025-04-06", "2025-04-07", "2025-04-08" }) if (store.Days.Contains(d)) { var td = store.Load(d); cont.AddRange(td, 0, td.Count); }
            var asm = new TickCandleBuilder(iv, SessionMode.Eth, Inst);
            for (var k = key + 1; k >= key - 1; k--) asm.Prepend(VtHistory.GetDay(store, Inst, SessionMode.Eth, iv, k, null, store.Load));
            // ciągłe zaczyna od pierwszego ticka pliku 04-06 (dzień 04-07 handlowy zaczyna się 22:00Z 04-06) — porównaj od dnia key
            var from = Array.FindIndex(cont.OpenUs, 0, cont.Count, t => VtDay.KeyOf(t, false) == key);
            var from2 = Array.FindIndex(asm.OpenUs, 0, asm.Count, t => VtDay.KeyOf(t, false) == key);
            var end = Array.FindIndex(cont.OpenUs, from, cont.Count - from, t => VtDay.KeyOf(t, false) > key + 1);
            Assert.True(from >= 0 && from2 >= 0);
            var n = (end < 0 ? cont.Count : end) - from;
            for (var i = 0; i < n; i++) Assert.True(cont.Items[from + i].Equals(asm.Items[from2 + i]), $"świeca {i}");
            output.WriteLine($"[{ivText}] assembled == continuous over {n} candles of two trading days");

            // B. pierwsze otwarcie: kursor 2025-04-08 15:00Z, zimne ticki, zimna pamięć podręczna
            var cache = new TickCandleDayCache(dir);
            store = new TickDayStore(Archive, Inst, 6);
            var e = NewEngine(store, ivText, cache);
            sw.Restart();
            Syn.Sync(store, () => e.Seek(Syn.Us(2025, 4, 8, 15, 0)));
            output.WriteLine($"[{ivText}] first open (cold ticks + cold cache), cursor 2025-04-08 15:00Z: {Ms(sw):F0} ms, {e.Count} candles, history misses {cache.Misses}");
            // to samo z pamięcią podręczną na dysku (nowy proces: zimne ticki bieżącego dnia, dni historii z dysku)
            cache = new TickCandleDayCache(dir); store = new TickDayStore(Archive, Inst, 6);
            e = NewEngine(store, ivText, cache);
            sw.Restart();
            Syn.Sync(store, () => e.Seek(Syn.Us(2025, 4, 8, 15, 0)));
            output.WriteLine($"[{ivText}] reopen (cold ticks, history from disk cache): {Ms(sw):F0} ms, disk hits {cache.DiskHits}, misses {cache.Misses}");

            // C. doczytanie kolejnego dnia przy przewijaniu w lewo
            var cold = new TickCandleDayCache(Path.Combine(dir, "x"));
            e = NewEngine(store, ivText, cold);
            Syn.Sync(store, () => e.Seek(Syn.Us(2025, 4, 8, 15, 0)));
            TickCandleDay one = null!; var times = new List<double>();
            for (var i = 0; i < 4; i++)
            {
                sw.Restart();
                var req = e.BeginOlder()!.Value; one = e.BuildOlder(req); var n2 = e.ApplyOlder(req, one);
                times.Add(Ms(sw));
            }
            output.WriteLine($"[{ivText}] older day (cold cache, ticks from file / memo): " + string.Join(", ", times.Select(t => t.ToString("F0") + " ms")));
            var warm = new TickCandleDayCache(Path.Combine(dir, "x"));
            var store2 = new TickDayStore(Archive, Inst, 6);
            var e2 = NewEngine(store2, ivText, warm);
            Syn.Sync(store2, () => e2.Seek(Syn.Us(2025, 4, 8, 15, 0)));
            times.Clear();
            for (var i = 0; i < 4; i++)
            {
                sw.Restart();
                var req = e2.BeginOlder()!.Value; e2.ApplyOlder(req, e2.BuildOlder(req));
                times.Add(Ms(sw));
            }
            output.WriteLine($"[{ivText}] older day (disk cache): " + string.Join(", ", times.Select(t => t.ToString("F1") + " ms")));

            // D. krok wstecz i seek wstecz na dniu o dużym wolumenie (ticki w pamięci)
            store = new TickDayStore(Archive, Inst, 6);
            e = NewEngine(store, ivText, new TickCandleDayCache());
            Syn.Sync(store, () => e.Seek(Syn.Us(2025, 4, 7, 19, 30)));   // 15:30 NY, późno w dniu handlowym 04-07
            var back = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var target = e.Items[e.Count - 1].Time * 1_000_000L - 1;
                sw.Restart();
                Syn.Sync(store, () => e.Rewind(target));
                back.Add(Ms(sw));
            }
            output.WriteLine($"[{ivText}] step back 1 candle at 15:30 NY on 2025-04-07 (day has {e.Count} candles incl. history): median {back.OrderBy(x => x).ElementAt(10):F1} ms, max {back.Max():F1} ms");
            // cofnięcie o 1 s w trakcie dnia (przytrzymana strzałka): 30 klatek
            back.Clear();
            var cur = e.CursorUs;
            for (var i = 0; i < 30; i++)
            {
                cur -= 500_000L;
                sw.Restart();
                Syn.Sync(store, () => e.Rewind(cur));
                back.Add(Ms(sw));
            }
            output.WriteLine($"[{ivText}] hold-back frame (rewind 0.5 s of market time) at the same spot: median {back.OrderBy(x => x).ElementAt(15):F1} ms, max {back.Max():F1} ms");
            // zmiana interwału na ten sam (przebudowa do kursora; dni zamknięte z pamięci)
            sw.Restart();
            e.Rebuild(iv, SessionMode.Eth);
            output.WriteLine($"[{ivText}] interval switch back to the same interval at that spot (history from memory cache): {Ms(sw):F0} ms");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("1000V")] [InlineData("500T")]
    public void Measure_Range_Profile_Of_A_Whole_Day(string ivText)
    {
        if (!Have()) { output.WriteLine("pominięto: brak archiwum"); return; }
        var iv = ChartInterval.Parse(ivText);
        var store = new TickDayStore(Archive, Inst, 6);
        var key = VtDay.KeyOf(Syn.Us(2025, 4, 7, 12, 0), false);
        var (a, b) = VtDay.Window(key, false, Inst);
        var ticks = VtDay.UtcDays(a, b).Select(d => store.Load(d)).ToList();
        var bld = new TickCandleBuilder(iv, SessionMode.Eth, Inst);
        for (var q = 0; q < ticks.Count; q++) bld.AddRange(ticks[q], LowerBound(ticks[q], a), LowerBound(ticks[q], b));
        var n = bld.Count;
        using var feed = new FootprintFeed(Inst, new FootprintStore(Inst, [], _ => throw new InvalidOperationException()));
        for (var w = 0; w < 2; w++) { using var wf = new FootprintFeed(Inst, new FootprintStore(Inst, [], _ => throw new InvalidOperationException())); wf.RangeTick(bld, 0, n - 1); }
        var sw = Stopwatch.StartNew(); var full = feed.RangeTick(bld, 0, n - 2)!; var tFull = Ms(sw);
        sw.Restart(); feed.RangeTick(bld, 0, n - 1); var tExt = Ms(sw);   // jedna świeca więcej: przyrostowo
        sw.Restart(); for (var r = 0; r < 100; r++) feed.RangeTick(bld, 0, n - 1); var tHit = Ms(sw) / 100;
        output.WriteLine($"[{ivText}] profile of the whole day ({n} candles, {full.Levels.Length} price levels): first merge {tFull:F1} ms, one more candle {tExt:F2} ms, repeated frame {tHit:F3} ms");
    }

    [Theory]
    [InlineData("1000V")] [InlineData("500T")]
    public void Measure_Order_Flow_Build_Memory_And_Disk(string ivText)
    {
        if (!Have()) { output.WriteLine("pominięto: brak archiwum"); return; }
        var iv = ChartInterval.Parse(ivText);
        var dir = Path.Combine(Path.GetTempPath(), "vdr-vtf-real-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TickDayStore(Archive, Inst, 6);
            var key = VtDay.KeyOf(Syn.Us(2025, 4, 7, 12, 0), false);
            var (a, b) = VtDay.Window(key, false, Inst);
            var ticks = VtDay.UtcDays(a, b).Select(d => store.Load(d)).ToList();
            // rozgrzewka JIT, potem 5 pomiarów budowy dnia (ticki w pamięci), mediana
            for (var w = 0; w < 2; w++) { var wb = new TickCandleBuilder(iv, SessionMode.Eth, Inst); for (var q = 0; q < ticks.Count; q++) wb.AddRange(ticks[q], LowerBound(ticks[q], a), LowerBound(ticks[q], b)); }
            var times = new List<double>(); TickCandleDay day = null!;
            for (var r = 0; r < 5; r++)
            {
                var sw = Stopwatch.StartNew();
                var bld = new TickCandleBuilder(iv, SessionMode.Eth, Inst);
                for (var q = 0; q < ticks.Count; q++) bld.AddRange(ticks[q], LowerBound(ticks[q], a), LowerBound(ticks[q], b));
                day = bld.ToDay(key);
                times.Add(Ms(sw));
            }
            var trades = ticks.Sum(t => (long)(LowerBound(t, b) - LowerBound(t, a)));
            output.WriteLine($"[{ivText}] day 2025-04-07 with order flow: build median {times.OrderBy(x => x).ElementAt(2):F1} ms (min {times.Min():F1}), {trades} trades -> {day.Count} candles, {day.LevelCount} price levels ({day.LevelCount / (double)day.Count:F1} per candle)");
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var before = GC.GetTotalMemory(true);
            var keep = VtHistory.GetDay(store, Inst, SessionMode.Eth, iv, key, null, store.Load);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var after = GC.GetTotalMemory(true);
            output.WriteLine($"[{ivText}] memory of one day in the cache: {(after - before) / 1048576.0:F2} MB ({keep.Count} candles, {keep.LevelCount} levels)");
            var cache = new TickCandleDayCache(dir);
            // tylko pełny dzień (późniejszy istnieje) trafia na dysk; wymuś zapis
            cache.Store("MNQ", SessionMode.Eth, iv, key, 99, keep);
            var f = Directory.EnumerateFiles(dir, "*.vtc", SearchOption.AllDirectories).First();
            var c2 = new TickCandleDayCache(dir);
            var sw2 = Stopwatch.StartNew();
            var rd = c2.TryGet("MNQ", SessionMode.Eth, iv, key, 99);
            output.WriteLine($"[{ivText}] disk file {new FileInfo(f).Length / 1048576.0:F2} MB, read back {Ms(sw2):F1} ms (hit={rd is not null})");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static int LowerBound(TickDay td, long us)
    {
        int lo = 0, hi = td.Count;
        while (lo < hi) { var m = (lo + hi) >>> 1; if (td.TimeUs[m] < us) lo = m + 1; else hi = m; }
        return lo;
    }
}
