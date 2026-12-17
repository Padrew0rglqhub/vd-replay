using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Order flow świec V/T (footprint, delta, CVD) zbierany przez TickCandleBuilder oraz mapowanie stref Big trades na świece.</summary>
public class TickFlowTests
{
    private static readonly Instrument Nq = Instrument.Nq;
    private const byte K = TickDay.AggrBuy, S = TickDay.AggrSell;
    private static readonly long T0 = Syn.Us(2026, 5, 12, 14, 0);   // 10:00 NY

    private static TickCandleBuilder B(string iv, SessionMode m = SessionMode.Eth) => new(ChartInterval.Parse(iv), m, Nq);

    /// <summary>Niezależny wzorzec: ręczny podział transakcji na progu i sumowanie poziomów (bez TickCandleBuilder).</summary>
    private sealed record Ref(Dictionary<int, (int Vol, int Buy, int Sell)> Lv, int Vol, int Buy, int Sell, int Trades, int DMax, int DMin);

    private static List<Ref> Reference(TickDay td, bool volumeMode, long n)
    {
        var res = new List<Ref>(); var lv = new Dictionary<int, (int, int, int)>();
        int vol = 0, buy = 0, sell = 0, trades = 0, run = 0, dmax = int.MinValue, dmin = int.MaxValue; long acc = 0;
        void Flush() { res.Add(new Ref(lv, vol, buy, sell, trades, dmax, dmin)); lv = new(); vol = buy = sell = trades = run = 0; dmax = int.MinValue; dmin = int.MaxValue; acc = 0; }
        void Put(double price, int v, byte a)
        {
            var idx = (int)Math.Round(price / Nq.TickSize, MidpointRounding.AwayFromZero);
            lv.TryGetValue(idx, out var l);
            l.Item1 += v; if (a == K) l.Item2 += v; else if (a == S) l.Item3 += v;
            lv[idx] = l; vol += v; trades++;
            if (a == K) { buy += v; run += v; } else if (a == S) { sell += v; run -= v; }
            dmax = Math.Max(dmax, run); dmin = Math.Min(dmin, run);
        }
        for (var i = 0; i < td.Count; i++)
        {
            var left = (int)td.Volume[i];
            if (!volumeMode) { Put(td.Price[i], left, td.Aggressor[i]); if (++acc >= n) Flush(); continue; }
            while (left > 0)
            {
                var take = (int)Math.Min(left, n - acc);
                Put(td.Price[i], take, td.Aggressor[i]); acc += take; left -= take;
                if (acc >= n) Flush();
            }
        }
        if (acc > 0 || trades > 0) Flush();
        return res;
    }

    private static void AssertBar(Ref r, FootprintBar b, string what)
    {
        Assert.True(r.Vol == b.Volume && r.Buy == b.Buy && r.Sell == b.Sell && r.Trades == b.Trades, $"{what}: sumy {b.Volume}/{b.Buy}/{b.Sell}/{b.Trades} != {r.Vol}/{r.Buy}/{r.Sell}/{r.Trades}");
        Assert.True(r.DMax == b.DMax && r.DMin == b.DMin, $"{what}: ekstrema delty {b.DMax}/{b.DMin} != {r.DMax}/{r.DMin}");
        Assert.Equal(r.Lv.Count, b.Levels.Length);
        for (var k = 1; k < b.Levels.Length; k++) Assert.True(b.Levels[k - 1].Idx < b.Levels[k].Idx, $"{what}: poziomy rosnąco");
        foreach (var l in b.Levels)
        {
            var (v, bu, se) = r.Lv[l.Idx];
            Assert.True(l.Volume == v && l.Buy == bu && l.Sell == se, $"{what}: poziom {l.Idx}");
        }
    }

    [Fact]
    public void Split_Trade_Keeps_Aggressor_Side_In_Both_Candles()
    {
        var b = B("10V");
        b.Add(T0, 100, 7, K);
        b.Add(T0 + 1, 100.25, 7, S);      // 3 domyka pierwszą świecę, 4 otwiera drugą — obie części to sprzedaż
        Assert.Equal(2, b.Count);
        var c0 = b.BarAt(0)!; var c1 = b.BarAt(1)!;
        Assert.Equal((7, 3, 10, 2), (c0.Buy, c0.Sell, c0.Volume, c0.Trades));
        Assert.Equal(4, c0.Delta);
        Assert.Equal((0, 4, 4, 1), (c1.Buy, c1.Sell, c1.Volume, c1.Trades));
        Assert.Equal(-4, c1.Delta);
        Assert.Equal((-4, -4), (c1.DMax, c1.DMin));   // ekstrema delty narastającej tylko z transakcji tej świecy
        Assert.Equal((7, 4), (c0.DMax, c0.DMin));
        // zamknięta świeca nie zmienia się wraz z kolejnymi transakcjami, świeca w budowie rośnie
        var closed = b.BarAt(0);
        b.Add(T0 + 2, 100.25, 3, K);
        Assert.Same(closed, b.BarAt(0));
        Assert.Equal(-1, b.BarAt(1)!.Delta);
        Assert.Equal(7, b.BarAt(1)!.Volume);
    }

    [Theory]
    [InlineData("60V")] [InlineData("1V")] [InlineData("37T")] [InlineData("1T")]
    public void Candle_Order_Flow_Equals_Sum_Of_Trades_Including_Split_Ones(string ivText)
    {
        var td = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 13, 0), 5, maxGapMs: 3000);
        // grubsze transakcje, żeby część przekraczała próg
        var vol = td.Volume.ToArray(); for (var i = 0; i < vol.Length; i += 7) vol[i] = 25 + i % 90;
        td = new TickDay(td.TimeUs, td.Price, vol, td.Aggressor, td.Count);
        var iv = ChartInterval.Parse(ivText);
        var b = B(ivText); b.AddRange(td, 0, td.Count);
        var refs = Reference(td, iv.IsVolume, iv.Value);
        Assert.Equal(refs.Count, b.Count);
        for (var i = 0; i < b.Count; i++) AssertBar(refs[i], b.BarAt(i)!, $"świeca {i}");
        // zachowanie wolumenu: suma po świecach = suma transakcji; kupno/sprzedaż osobno
        long all = 0, buy = 0, sell = 0;
        for (var i = 0; i < td.Count; i++) { all += td.Volume[i]; if (td.Aggressor[i] == K) buy += td.Volume[i]; else if (td.Aggressor[i] == S) sell += td.Volume[i]; }
        Assert.Equal(all, Enumerable.Range(0, b.Count).Sum(i => (long)b.BarAt(i)!.Volume));
        Assert.Equal(buy, Enumerable.Range(0, b.Count).Sum(i => (long)b.BarAt(i)!.Buy));
        Assert.Equal(sell, Enumerable.Range(0, b.Count).Sum(i => (long)b.BarAt(i)!.Sell));
        for (var i = 0; i < b.Count; i++) Assert.Equal(b.Items[i].Volume, b.BarAt(i)!.Volume);   // wolumen świecy = wolumen jej footprintu
    }

    [Fact]
    public void Tick_Candle_Counts_One_Trade_Per_Tick_And_Zero_Volume_Trade_Is_Kept()
    {
        var b = B("3T");
        b.Add(T0, 100, 5, K); b.Add(T0 + 1, 100, 0, 0); b.Add(T0 + 2, 100.25, 2, S);
        var c = b.BarAt(0)!;
        Assert.Equal(3, c.Trades); Assert.Equal(7, c.Volume); Assert.Equal(3, c.Delta);
        Assert.Equal(1, c.BuyTrades); Assert.Equal(1, c.SellTrades);
    }

    [Fact]
    public void Day_Boundary_Closes_The_Open_Candle_Footprint()
    {
        var b = B("1000V");
        var before = Syn.NyUs(2026, 5, 12, 17, 59); var after = Syn.NyUs(2026, 5, 12, 18, 1);
        b.Add(before, 100, 3, K); b.Add(after, 101, 4, S);
        Assert.Equal(2, b.Count);
        Assert.Equal(3, b.BarAt(0)!.Delta); Assert.Equal(-4, b.BarAt(1)!.Delta);
        var day = b.ToDay(0);
        Assert.Equal(2, day.Bars.Length); Assert.Equal(3, day.Bars[0].Buy); Assert.Equal(4, day.Bars[1].Sell);
    }

    [Fact]
    public void Delta_And_Cvd_Come_From_Candles_And_Reset_On_New_Trading_Day()
    {
        var b = B("10V");
        var d1 = Syn.NyUs(2026, 5, 12, 17, 50); var d2 = Syn.NyUs(2026, 5, 12, 18, 5);
        b.Add(d1, 100, 10, K); b.Add(d1 + 1, 100, 10, S); b.Add(d1 + 2, 100, 10, K);   // +10, -10, +10 (dzień 1)
        b.Add(d2, 100, 10, S); b.Add(d2 + 1, 100, 10, S);                              // -10, -10 (dzień 2)
        var (d, c) = DeltaSeries.ComputeTick(b.Items, 0, b.Count - 1, b, Nq, CvdReset.TradingDay);
        Assert.Equal([10L, -10, 10, -10, -10], d.Select(x => x.Delta).ToArray());
        Assert.Equal([10L, 0, 10, -10, -20], c.Select(x => x.Close).ToArray());
        Assert.Equal(0L, c[3].Open);        // reset o 18:00 NY
        Assert.All(d, x => Assert.True(x.Has));
        // początek widoku w środku dnia: CVD liczone od początku sesji, nie od widocznej świecy
        var (_, c2) = DeltaSeries.ComputeTick(b.Items, 2, 4, b, Nq, CvdReset.TradingDay);
        Assert.Equal([10L, -10, -20], c2.Select(x => x.Close).ToArray());
        // None: suma od kotwicy
        var (_, c3) = DeltaSeries.ComputeTick(b.Items, 0, 4, b, Nq, CvdReset.None, 0);
        Assert.Equal([10L, 0, 10, 0, -10], c3.Select(x => x.Close).ToArray());
    }

    [Fact]
    public void Wide_Price_Range_Grows_The_Level_Array_Both_Ways_And_Stays_Sorted()
    {
        var b = B("1000V");
        b.Add(T0, 20000, 3, K); b.Add(T0 + 1, 20250, 2, S); b.Add(T0 + 2, 19700, 4, K); b.Add(T0 + 3, 20000, 1, S); b.Add(T0 + 4, 21000, 5, S);
        var c = b.BarAt(0)!;
        Assert.Equal(4, c.Levels.Length);
        Assert.Equal([19700.0, 20000.0, 20250.0, 21000.0], c.Levels.Select(l => l.Idx * Nq.TickSize).ToArray());
        Assert.Equal(4, c.Levels[1].Volume); Assert.Equal(3, c.Levels[1].Buy); Assert.Equal(1, c.Levels[1].Sell);
        Assert.Equal(15, c.Volume); Assert.Equal(7, c.Buy); Assert.Equal(8, c.Sell);
        // po zamknięciu świecy następna zaczyna z pustymi poziomami
        b.Add(T0 + 5, 100, 1000, K);
        Assert.Equal(2, b.Count);
        Assert.Single(b.BarAt(1)!.Levels);
    }

    [Fact]
    public void Open_Candle_Grows_Trade_By_Trade_And_Delta_Follows()
    {
        var b = B("100V");
        b.Add(T0, 100, 10, K);
        var (d0, _) = DeltaSeries.ComputeTick(b.Items, 0, 0, b, Nq, CvdReset.TradingDay);
        Assert.Equal(10, d0[0].Delta);
        b.Add(T0 + 1, 100, 4, S);
        var (d1, c1) = DeltaSeries.ComputeTick(b.Items, 0, 0, b, Nq, CvdReset.TradingDay);
        Assert.Equal(6, d1[0].Delta); Assert.Equal(6, c1[0].Close); Assert.Equal(10, d1[0].High);
    }

    [Fact]
    public void Zone_Times_Map_To_Candles_By_Open_Time()
    {
        var b = B("5V");
        var times = new List<long>();
        for (var i = 0; i < 40; i++) { var t = T0 + i * 700_000L; times.Add(t); b.Add(t, 100 + i % 5, 2, i % 2 == 0 ? K : S); }
        for (var i = 0; i < times.Count; i++)
        {
            var got = b.IndexAt(times[i]);
            Assert.True(b.OpenUs[got] <= times[i] && (got == b.Count - 1 || b.OpenUs[got + 1] > times[i]), $"transakcja {i}");
        }
        Assert.Equal(-1, b.IndexAt(T0 - 1));
        Assert.Equal(b.Count - 1, b.IndexAt(times[^1] + 10_000_000));
        // chwila w luce między zamknięciem a otwarciem następnej świecy należy do wcześniejszej
        for (var i = 0; i + 1 < b.Count; i++)
            if (b.CloseUs[i] < b.OpenUs[i + 1]) { Assert.Equal(i, b.IndexAt((b.CloseUs[i] + b.OpenUs[i + 1]) / 2)); break; }
        // strefa Big trades: początek i koniec strefy trafiają w świece, w których są jej pierwsza i ostatnia transakcja
        var z = new PowerZone(times[6], times[19], 20, 10, 10, 100, 104, 0.3);
        var i0 = b.IndexAt(z.StartUs); var i1 = b.IndexAt(z.EndUs);
        Assert.True(i0 >= 0 && i1 > i0);
        Assert.InRange(times[6], b.OpenUs[i0], b.CloseUs[i0]);
        Assert.InRange(times[19], b.OpenUs[i1], b.CloseUs[i1]);
    }
}

public class TickFlowEngineTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static (MemoryTicks prov, M1Bar[] m1, long ts) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 11, 12, 0), Syn.Us(2026, 5, 12, 0, 0), 1, maxGapMs: 2500);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 12, 0, 0), Syn.Us(2026, 5, 13, 0, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 2500);
        var d3 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 16, 0), 3, d2.Price[d2.Count - 1], maxGapMs: 2500);
        var prov = new MemoryTicks();
        prov.Add("2026-05-11", d1); prov.Add("2026-05-12", d2); prov.Add("2026-05-13", d3);
        var m1 = Syn.M1(d1, d2, d3);
        return (prov, m1, m1[0].Time);
    }

    internal static void SameFlow(TickCandleBuilder a, TickCandleBuilder b, string what)
    {
        Assert.True(a.Count == b.Count, $"{what}: {a.Count} != {b.Count}");
        for (var i = 0; i < a.Count; i++)
        {
            var x = a.BarAt(i)!; var y = b.BarAt(i)!;
            Assert.True(x.Volume == y.Volume && x.Buy == y.Buy && x.Sell == y.Sell && x.Trades == y.Trades && x.BuyTrades == y.BuyTrades && x.SellTrades == y.SellTrades && x.DMax == y.DMax && x.DMin == y.DMin, $"{what}: sumy świecy {i}");
            Assert.True(x.Levels.Length == y.Levels.Length, $"{what}: poziomy świecy {i}");
            for (var k = 0; k < x.Levels.Length; k++)
            {
                var p = x.Levels[k]; var q = y.Levels[k];
                Assert.True(p.Idx == q.Idx && p.Volume == q.Volume && p.Buy == q.Buy && p.Sell == q.Sell && p.Trades == q.Trades && p.BuyTrades == q.BuyTrades && p.SellTrades == q.SellTrades && p.MaxOne == q.MaxOne, $"{what}: poziom {k} świecy {i}");
            }
        }
    }

    [Theory]
    [InlineData("100T")] [InlineData("60V")]
    public void Rewind_From_Checkpoints_Gives_Same_Order_Flow_As_Building_From_Scratch(string ivText)
    {
        var (prov, m1, ts) = Setup();
        var iv = ChartInterval.Parse(ivText);
        var start = Syn.Us(2026, 5, 12, 20, 0);
        var mid = Syn.Us(2026, 5, 13, 3, 17);
        var end = Syn.Us(2026, 5, 13, 11, 5);

        var live = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => live.Seek(start));
        Syn.Sync(prov, () => live.AdvanceTo(mid));
        var fresh = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => fresh.Seek(mid));
        TickCandleEngineTests.LoadAllOlder(live); TickCandleEngineTests.LoadAllOlder(fresh);
        SameFlow(live.TickCandles!, fresh.TickCandles!, "AdvanceTo vs Seek");

        Syn.Sync(prov, () => live.Seek(end));
        Syn.Sync(prov, () => live.Rewind(mid));      // cofnięcie z punktu kontrolnego (kilka tysięcy transakcji)
        TickCandleEngineTests.LoadAllOlder(live);
        SameFlow(live.TickCandles!, fresh.TickCandles!, "Rewind vs fresh Seek");

        // krok po kroku do przodu po cofnięciu = świeża budowa tego samego momentu
        var next = mid + 90_000_000L;
        Syn.Sync(prov, () => live.AdvanceTo(next));
        var fresh2 = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
        Syn.Sync(prov, () => fresh2.Seek(next));
        TickCandleEngineTests.LoadAllOlder(live); TickCandleEngineTests.LoadAllOlder(fresh2);
        SameFlow(live.TickCandles!, fresh2.TickCandles!, "after rewind then forward");
    }

    [Fact]
    public void Day_Cache_Roundtrips_Order_Flow_On_Disk_And_Rejects_Old_Format()
    {
        var prov = new MemoryTicks();
        prov.Add("2026-05-12", Syn.Ticks(Syn.Us(2026, 5, 12, 0, 0), Syn.Us(2026, 5, 13, 0, 0), 9, maxGapMs: 3000));
        prov.Add("2026-05-13", Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 14, 0, 0), 10, maxGapMs: 3000));
        var iv = ChartInterval.Parse("80V"); var key = VtDay.KeyOf(Syn.Us(2026, 5, 12, 12, 0), false);
        var dir = Path.Combine(Path.GetTempPath(), "vdr-vtf-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = new StampedTicks(prov, 777);
            var c1 = new TickCandleDayCache(dir);
            var a = VtHistory.GetDay(src, Nq, SessionMode.Eth, iv, key, c1, prov.Load);
            Assert.Equal(1, c1.Misses);
            Assert.True(a.Count > 20 && a.LevelCount > a.Count);
            var c2 = new TickCandleDayCache(dir);
            var b = VtHistory.GetDay(src, Nq, SessionMode.Eth, iv, key, c2, prov.Load);
            Assert.Equal(1, c2.DiskHits);
            Assert.Equal(a.Count, b.Count); Assert.Equal(a.LevelCount, b.LevelCount);
            for (var i = 0; i < a.Count; i++)
            {
                var x = a.Bars[i]; var y = b.Bars[i];
                Assert.True(x.Volume == y.Volume && x.Buy == y.Buy && x.Sell == y.Sell && x.Trades == y.Trades && x.BuyTrades == y.BuyTrades && x.SellTrades == y.SellTrades && x.DMax == y.DMax && x.DMin == y.DMin, $"sumy {i}");
                Assert.Equal(x.Levels.Length, y.Levels.Length);
                for (var k = 0; k < x.Levels.Length; k++) Assert.True(x.Levels[k].Equals(y.Levels[k]), $"poziom {k} świecy {i}");
                Assert.Equal(a.Items[i].Time, y.Time);
            }
            // dzień z cache dokładany na początek bufora = ten sam order flow co budowa ciągła
            var asm = new TickCandleBuilder(iv, SessionMode.Eth, Nq); asm.Prepend(b);
            for (var i = 0; i < a.Count; i++) Assert.Same(b.Bars[i], asm.BarAt(i));
            // stary format pliku (wersja 1) nie jest czytany
            var file = Directory.EnumerateFiles(dir, "*.vtc", SearchOption.AllDirectories).First();
            var bytes = File.ReadAllBytes(file); BitConverter.GetBytes(TickCandleDayCache.FormatVersion - 1).CopyTo(bytes, 4); File.WriteAllBytes(file, bytes);
            var c3 = new TickCandleDayCache(dir);
            VtHistory.GetDay(src, Nq, SessionMode.Eth, iv, key, c3, prov.Load);
            Assert.Equal(0, c3.DiskHits); Assert.Equal(1, c3.Misses);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Day_Cache_Evicts_By_Level_Weight()
    {
        var prov = new MemoryTicks();
        prov.Add("2026-05-12", Syn.Ticks(Syn.Us(2026, 5, 12, 0, 0), Syn.Us(2026, 5, 13, 0, 0), 9, maxGapMs: 3000));
        prov.Add("2026-05-13", Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 14, 0, 0), 10, maxGapMs: 3000));
        var iv = ChartInterval.Parse("80V");
        var cache = new TickCandleDayCache(null, maxCandles: 1_000_000, maxLevels: 10);
        cache.Store("NQ", SessionMode.Eth, iv, 1, 0, VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, VtDay.KeyOf(Syn.Us(2026, 5, 12, 12, 0), false), null, prov.Load));
        cache.Store("NQ", SessionMode.Eth, iv, 2, 0, VtHistory.GetDay(prov, Nq, SessionMode.Eth, iv, VtDay.KeyOf(Syn.Us(2026, 5, 13, 12, 0), false), null, prov.Load));
        Assert.Equal(1, cache.Entries);
    }
}
