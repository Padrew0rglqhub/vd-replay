using System.Diagnostics;
using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using Xunit.Abstractions;

namespace VdReplay.Core.Tests;

/// <summary>Zgodność footprintu z cache M1 na pełnych dniach prawdziwych ticków (bez archiwum/cache testy są pomijane po cichu).</summary>
public class FootprintRealDataTests(ITestOutputHelper output)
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
    [InlineData("ES", "2026-03-18")]   // tydzień rolowania ES: dwa kontrakty w jednym pliku
    [InlineData("MGC", "2026-08-18")]
    public void Full_Day_Footprint_Equals_Cache_M1(string ui, string day)
    {
        var inst = Instrument.ByUiName(ui);
        var cache = CacheDir();
        var file = Path.Combine(Archive, "tiki", inst.DataName, day + ".parquet");
        if (cache is null || !File.Exists(file) || !File.Exists(M1Cache.BinPath(cache, inst.DataName))) { output.WriteLine("pominięto: brak archiwum/cache"); return; }

        var dayStart = (long)(DateTime.ParseExact(day, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) - MarketTime.Epoch).TotalSeconds;
        var want = M1Cache.ReadRange(M1Cache.BinPath(cache, inst.DataName), dayStart, dayStart + 86400)!;
        Assert.NotEmpty(want);

        var sw = Stopwatch.StartNew();
        var ticks = TickFiles.Read(inst, file);
        var readMs = sw.ElapsedMilliseconds; sw.Restart();
        var fp = FootprintDay.Build(ticks, inst.TickSize);
        var buildMs = sw.ElapsedMilliseconds;

        int diffs = 0, levelOffGrid = 0; long levels = 0;
        Assert.Equal(want.Length, fp.Length);
        for (var i = 0; i < want.Length; i++)
        {
            var m = want[i]; var f = fp[i];
            long v = 0, b = 0, s = 0;
            foreach (var l in f.Levels) { v += l.Volume; b += l.Buy; s += l.Sell; }
            levels += f.Levels.Length;
            foreach (var l in f.Levels) if (Math.Abs(l.Idx * inst.TickSize - Math.Round(l.Idx * inst.TickSize / inst.TickSize) * inst.TickSize) > 1e-9) levelOffGrid++;
            var ok = f.Time == m.Time && v == m.Volume && b == m.Buy && s == m.Sell && f.Volume == m.Volume && f.Buy == m.Buy && f.Sell == m.Sell
                     && f.Delta == m.Buy - m.Sell && f.DMax == m.DMax && f.DMin == m.DMin
                     && f.Levels[0].Idx * inst.TickSize >= m.Low - 1e-9 && f.Levels[^1].Idx * inst.TickSize <= m.High + 1e-9
                     && Math.Abs(f.Levels[0].Idx * inst.TickSize - m.Low) < 1e-6 && Math.Abs(f.Levels[^1].Idx * inst.TickSize - m.High) < 1e-6;
            if (!ok) diffs++;
        }
        output.WriteLine($"{ui} {day}: {want.Length} min, {ticks.Count} ticków, {levels} poziomów ({levels / (double)want.Length:F1}/min), różnic z M1: {diffs}; wczytanie {readMs} ms, budowa {buildMs} ms");
        Assert.Equal(0, diffs);
    }

    [Theory]
    [InlineData("NQ", "2026-08-18", "5m")]
    [InlineData("NQ", "2026-08-18", "90m")]
    [InlineData("ES", "2026-03-18", "15m")]
    [InlineData("MGC", "2026-08-18", "1h")]
    public void Feed_Candle_Sums_Equal_Cache_M1_Aggregated_To_The_Interval(string ui, string day, string ivs)
    {
        var inst = Instrument.ByUiName(ui); var iv = ChartInterval.Parse(ivs);
        var cache = CacheDir();
        if (cache is null || !File.Exists(Path.Combine(Archive, "tiki", inst.DataName, day + ".parquet")) || !File.Exists(M1Cache.BinPath(cache, inst.DataName))) { output.WriteLine("pominięto: brak archiwum/cache"); return; }
        var dayStart = (long)(DateTime.ParseExact(day, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) - MarketTime.Epoch).TotalSeconds;
        var m1 = M1Cache.ReadRange(M1Cache.BinPath(cache, inst.DataName), dayStart, dayStart + 86400)!;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, inst);
        var store = new FootprintStore(Archive, inst);
        using var feed = new FootprintFeed(inst, store);
        FootprintBar?[] fps;
        for (var tries = 0; ; tries++)
        {
            fps = feed.Get(candles, candles.Length, 0, candles.Length - 1, iv, SessionMode.Eth, 1, null, out var pending);
            if (!pending) break;
            Assert.True(tries < 600, "dzień się nie policzył");
            Thread.Sleep(50);
        }
        var loc = new CandleLocator(iv, SessionMode.Eth, inst);
        int diffs = 0, checkedCandles = 0;
        for (var i = 0; i < candles.Length; i++)
        {
            var mins = m1.Where(m => loc.TryStart(m.Time, out var s) && s == candles[i].Time).ToList();
            var f = fps[i];
            if (f is null) { diffs += mins.Count > 0 && candles[i].Time >= dayStart + 120 ? 1 : 0; continue; }
            checkedCandles++;
            // pierwsza/ostatnia świeca dnia UTC może sięgać do sąsiedniego pliku — tam porównujemy tylko świece w całości z tego dnia
            if (candles[i].Time < dayStart || candles[i].Time + iv.Minutes * 60L > dayStart + 86400) continue;
            if (f.Volume != mins.Sum(m => m.Volume) || f.Buy != mins.Sum(m => m.Buy) || f.Sell != mins.Sum(m => m.Sell)
                || f.Levels.Sum(l => l.Volume) != f.Volume || f.Levels.Sum(l => l.Buy) != f.Buy || f.Levels.Sum(l => l.Sell) != f.Sell) diffs++;
        }
        output.WriteLine($"{ui} {day} {ivs}: świec {candles.Length}, sprawdzonych {checkedCandles}, różnic z M1: {diffs}");
        Assert.Equal(0, diffs);
    }

    [Theory]
    [InlineData("NQ", "2026-08-18", "1m")]
    [InlineData("NQ", "2026-08-18", "15m")]
    [InlineData("ES", "2026-03-18", "5m")]
    [InlineData("MGC", "2026-08-18", "30m")]
    public void Delta_Series_From_Cache_M1_Equals_Footprint_Delta_And_Extremes(string ui, string day, string ivs)
    {
        var inst = Instrument.ByUiName(ui); var iv = ChartInterval.Parse(ivs);
        var cache = CacheDir();
        if (cache is null || !File.Exists(Path.Combine(Archive, "tiki", inst.DataName, day + ".parquet")) || !File.Exists(M1Cache.BinPath(cache, inst.DataName))) { output.WriteLine("pominięto: brak archiwum/cache"); return; }
        var dayStart = (long)(DateTime.ParseExact(day, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal) - MarketTime.Epoch).TotalSeconds;
        var m1 = M1Cache.ReadRange(M1Cache.BinPath(cache, inst.DataName), dayStart, dayStart + 86400)!;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, inst);
        var store = new FootprintStore(Archive, inst);
        using var feed = new FootprintFeed(inst, store);
        FootprintBar?[] fps;
        for (var tries = 0; ; tries++)
        {
            fps = feed.Get(candles, candles.Length, 0, candles.Length - 1, iv, SessionMode.Eth, 1, null, out var pending);
            if (!pending) break;
            Assert.True(tries < 600); Thread.Sleep(50);
        }
        var (delta, _) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, inst, CvdReset.TradingDay, null);
        int diffs = 0, n = 0;
        for (var i = 0; i < candles.Length; i++)
        {
            if (candles[i].Time < dayStart || candles[i].Time + iv.Minutes * 60L > dayStart + 86400 || fps[i] is not { } f) continue;
            n++;
            if (!delta[i].Has || delta[i].Delta != f.Delta || delta[i].High != f.DMax || delta[i].Low != f.DMin) diffs++;
        }
        output.WriteLine($"{ui} {day} {ivs}: świec {n}, różnic delta/dmax/dmin (M1 vs footprint): {diffs}");
        Assert.True(n > 0);
        Assert.Equal(0, diffs);
    }
}
