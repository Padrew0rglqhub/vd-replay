using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class FootprintAccumulationTests
{
    private const double Tick = 0.25;

    private static FootprintBar Acc(params (double price, long vol, byte aggr)[] ticks)
    {
        var a = new FootprintAccumulator(Tick);
        foreach (var (p, v, g) in ticks) a.Add(p, v, g);
        return a.ToBar(60);
    }

    [Fact]
    public void Levels_Accumulate_Buy_Sell_Trades_And_MaxOneTrade()
    {
        var f = Acc((100.00, 5, TickDay.AggrBuy), (100.25, 3, TickDay.AggrSell), (100.00, 2, TickDay.AggrSell), (100.00, 9, TickDay.AggrBuy), (100.25, 1, TickDay.AggrBuy));
        Assert.Equal(2, f.Levels.Length);
        var l0 = f.Levels[0]; var l1 = f.Levels[1];
        Assert.Equal(400, l0.Idx); Assert.Equal(401, l1.Idx);                       // idx = cena / tick, rosnąco
        Assert.Equal((16, 14, 2, 3, 2, 1, 9), (l0.Volume, l0.Buy, l0.Sell, l0.Trades, l0.BuyTrades, l0.SellTrades, l0.MaxOne));
        Assert.Equal((4, 1, 3, 2, 1, 1, 3), (l1.Volume, l1.Buy, l1.Sell, l1.Trades, l1.BuyTrades, l1.SellTrades, l1.MaxOne));
        Assert.Equal((20, 15, 5, 5), (f.Volume, f.Buy, f.Sell, f.Trades));
        Assert.Equal(10, f.Delta);
    }

    [Fact]
    public void Unknown_Aggressor_Counts_Only_Volume_And_Trades()
    {
        var f = Acc((10.0, 4, 0), (10.0, 6, TickDay.AggrBuy), (10.0, 3, 0));
        var l = Assert.Single(f.Levels);
        Assert.Equal(13, l.Volume); Assert.Equal(6, l.Buy); Assert.Equal(0, l.Sell);
        Assert.Equal(3, l.Trades); Assert.Equal(1, l.BuyTrades); Assert.Equal(0, l.SellTrades);
        Assert.Equal(6, f.Delta);   // brak agresora nie wchodzi do delty
    }

    [Fact]
    public void Delta_Extremes_Follow_M1_Rules_Start_At_First_Tick()
    {
        // narastająca delta: +5, +2, -2, -1  => dmax 5, dmin -2
        var f = Acc((100, 5, TickDay.AggrBuy), (103, 3, TickDay.AggrSell), (99, 4, TickDay.AggrSell), (101, 1, TickDay.AggrBuy));
        Assert.Equal(5, f.DMax); Assert.Equal(-2, f.DMin); Assert.Equal(-1, f.Delta);
        var g = Acc((10, 4, TickDay.AggrSell), (10, 1, TickDay.AggrBuy));
        Assert.Equal(-3, g.DMax); Assert.Equal(-4, g.DMin);   // nie obcięte do zera
    }

    [Fact]
    public void Matches_M1_Accumulator_On_Random_Ticks()
    {
        var d = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 20, 0), 7, maxGapMs: 3000);
        var m1 = M1Builder.FromTicks(d);
        var fp = FootprintDay.Build(d, Tick);
        Assert.Equal(m1.Count, fp.Length);
        for (var i = 0; i < fp.Length; i++)
        {
            Assert.Equal((m1[i].Time, m1[i].Volume, m1[i].Buy, m1[i].Sell, m1[i].DMax, m1[i].DMin), (fp[i].Time, fp[i].Volume, fp[i].Buy, fp[i].Sell, fp[i].DMax, fp[i].DMin));
            Assert.Equal(m1[i].Volume, fp[i].Levels.Sum(l => l.Volume));
            Assert.Equal(m1[i].Buy, fp[i].Levels.Sum(l => l.Buy));
            Assert.Equal(m1[i].Sell, fp[i].Levels.Sum(l => l.Sell));
        }
    }

    [Fact]
    public void CustomStep_Groups_Levels_By_Floor_And_Keeps_Sums()
    {
        // idx 400..405 (tick 0.25), krok 4 => grupy 400..403 i 404..407
        var f = Acc((100.00, 1, TickDay.AggrBuy), (100.25, 2, TickDay.AggrSell), (100.75, 7, TickDay.AggrBuy), (101.00, 3, TickDay.AggrSell), (101.25, 4, TickDay.AggrBuy));
        var r = f.Rebin(4);
        Assert.Equal(4, r.Step);
        Assert.Equal(2, r.Levels.Length);
        Assert.Equal(400, r.Levels[0].Idx); Assert.Equal(404, r.Levels[1].Idx);
        Assert.Equal((10, 8, 2, 3, 7), (r.Levels[0].Volume, r.Levels[0].Buy, r.Levels[0].Sell, r.Levels[0].Trades, r.Levels[0].MaxOne));
        Assert.Equal((7, 4, 3, 2, 4), (r.Levels[1].Volume, r.Levels[1].Buy, r.Levels[1].Sell, r.Levels[1].Trades, r.Levels[1].MaxOne));
        Assert.Equal((f.Volume, f.Buy, f.Sell, f.Trades, f.DMax, f.DMin), (r.Volume, r.Buy, r.Sell, r.Trades, r.DMax, r.DMin));
        Assert.Same(f, f.Rebin(1));
    }

    [Fact]
    public void Merged_Minutes_Equal_Tick_Level_Accumulation_Including_Delta_Extremes()
    {
        var d = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 14, 0), 11, maxGapMs: 2000);
        var minutes = FootprintDay.Build(d, Tick);
        // pierwsze 15 minut kalendarzowych
        var t0 = minutes[0].Time;
        var group = minutes.Where(m => m.Time >= t0 && m.Time < t0 + 15 * 60).ToList();
        var merger = new FootprintMerger();
        foreach (var m in group) merger.Add(m);
        var merged = merger.ToBar(t0);

        var direct = new FootprintAccumulator(Tick);
        for (var i = 0; i < d.Count; i++)
            if (d.TimeUs[i] >= t0 * 1_000_000L && d.TimeUs[i] < (t0 + 15 * 60) * 1_000_000L) direct.Add(d.Price[i], d.Volume[i], d.Aggressor[i]);
        var want = direct.ToBar(t0);
        Assert.Equal(want.Levels.Length, merged.Levels.Length);
        for (var i = 0; i < want.Levels.Length; i++) Assert.Equal(want.Levels[i], merged.Levels[i]);
        Assert.Equal((want.Volume, want.Buy, want.Sell, want.Trades, want.BuyTrades, want.SellTrades, want.DMax, want.DMin),
                     (merged.Volume, merged.Buy, merged.Sell, merged.Trades, merged.BuyTrades, merged.SellTrades, merged.DMax, merged.DMin));
    }
}

public class FootprintFeedTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static (FootprintStore store, TickDay d1, TickDay d2) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 1, maxGapMs: 4000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 10, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 4000);
        var days = new Dictionary<string, TickDay> { ["2026-05-12"] = d1, ["2026-05-13"] = d2 };
        return (new FootprintStore(Nq, days.Keys, k => days[k]), d1, d2);
    }

    private static FootprintBar?[] GetBlocking(FootprintFeed feed, Candle[] c, int first, int last, ChartInterval iv, SessionMode mode, int step = 1, ReplayEngine? e = null)
    {
        for (var i = 0; i < 400; i++)
        {
            var r = feed.Get(c, c.Length, first, last, iv, mode, step, e, out var pending);
            if (!pending) return r;
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("dzień się nie policzył");
    }

    private static void AssertEqual(FootprintBar want, FootprintBar got)
    {
        Assert.Equal(want.Levels.Length, got.Levels.Length);
        for (var i = 0; i < want.Levels.Length; i++) Assert.Equal(want.Levels[i], got.Levels[i]);
        Assert.Equal((want.Time, want.Volume, want.Buy, want.Sell, want.Trades, want.DMax, want.DMin), (got.Time, got.Volume, got.Buy, got.Sell, got.Trades, got.DMax, got.DMin));
    }

    [Theory]
    [InlineData("1m", "ETH")]
    [InlineData("5m", "ETH")]
    [InlineData("90m", "ETH")]
    [InlineData("1h", "ETH")]
    [InlineData("15m", "RTH")]
    public void Candle_Footprint_Sums_Equal_Aggregated_M1_And_Brute_Force_Ticks(string ivs, string modes)
    {
        var (store, d1, d2) = Setup();
        var iv = ChartInterval.Parse(ivs); var mode = modes == "RTH" ? SessionMode.Rth : SessionMode.Eth;
        var m1 = Syn.M1(d1, d2);
        var candles = Aggregator.Aggregate(m1, iv, mode, Nq);
        using var feed = new FootprintFeed(Nq, store);
        var fps = GetBlocking(feed, candles, 0, candles.Length - 1, iv, mode);
        var loc = new CandleLocator(iv, mode, Nq);

        var nonEmpty = 0;
        for (var i = 0; i < candles.Length; i++)
        {
            var mins = m1.Where(m => loc.TryStart(m.Time, out var s) && s == candles[i].Time).ToList();
            if (mins.Count == 0) { Assert.Null(fps[i]); continue; }
            var f = fps[i]!; nonEmpty++;
            Assert.Equal(candles[i].Time, f.Time);
            Assert.Equal(mins.Sum(m => m.Volume), f.Volume); Assert.Equal(mins.Sum(m => m.Volume), f.Levels.Sum(l => l.Volume));
            Assert.Equal(mins.Sum(m => m.Buy), f.Buy); Assert.Equal(mins.Sum(m => m.Buy), f.Levels.Sum(l => l.Buy));
            Assert.Equal(mins.Sum(m => m.Sell), f.Sell); Assert.Equal(mins.Sum(m => m.Sell), f.Levels.Sum(l => l.Sell));
            Assert.Equal(f.Buy - f.Sell, f.Delta);
            // ekstrema delty: z ticków świecy
            var direct = new FootprintAccumulator(Nq.TickSize);
            foreach (var d in new[] { d1, d2 })
                for (var k = 0; k < d.Count; k++)
                    if (loc.TryStart(d.TimeUs[k] / 1_000_000L / 60 * 60, out var s2) && s2 == candles[i].Time) direct.Add(d.Price[k], d.Volume[k], d.Aggressor[k]);
            AssertEqual(direct.ToBar(candles[i].Time), f);
            Assert.Equal(candles[i].High, f.HighIdx * Nq.TickSize); Assert.Equal(candles[i].Low, f.LowIdx * Nq.TickSize);
        }
        Assert.True(nonEmpty > 5);
    }

    [Fact]
    public void Custom_Step_Feed_Groups_And_Keeps_Totals()
    {
        var (store, d1, d2) = Setup();
        var candles = Aggregator.Aggregate(Syn.M1(d1, d2), ChartInterval.M5, SessionMode.Eth, Nq);
        using var feed = new FootprintFeed(Nq, store);
        var raw = GetBlocking(feed, candles, 10, 20, ChartInterval.M5, SessionMode.Eth);
        var st = GetBlocking(feed, candles, 10, 20, ChartInterval.M5, SessionMode.Eth, step: 4);
        for (var i = 0; i < raw.Length; i++)
        {
            Assert.Equal(raw[i]!.Volume, st[i]!.Volume); Assert.Equal(raw[i]!.Levels.Sum(l => l.Buy), st[i]!.Levels.Sum(l => l.Buy));
            Assert.All(st[i]!.Levels, l => Assert.Equal(0, ((l.Idx % 4) + 4) % 4));
            Assert.True(st[i]!.Levels.Length <= raw[i]!.Levels.Length);
        }
    }

    [Fact]
    public void Replay_Footprint_At_T_Equals_Sum_Of_Ticks_Up_To_T_And_Never_Sees_The_Future()
    {
        var (store, d1, d2) = Setup();
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var iv = ChartInterval.Parse("5m");
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        using var feed = new FootprintFeed(Nq, store);
        var loc = new CandleLocator(iv, SessionMode.Eth, Nq);

        var checkpoints = new[]
        {
            Syn.Us(2026, 5, 12, 14, 3, 17, 250), Syn.Us(2026, 5, 12, 14, 5, 0), Syn.Us(2026, 5, 12, 14, 7, 59, 999),
            Syn.Us(2026, 5, 12, 23, 58, 31), Syn.Us(2026, 5, 13, 0, 0, 0), Syn.Us(2026, 5, 13, 0, 2, 44), Syn.Us(2026, 5, 13, 6, 41, 3),
        };
        foreach (var t in checkpoints)
        {
            Syn.Sync(prov, () => e.Seek(t));
            var fps = GetBlocking(feed, e.Items.Take(e.Count).ToArray(), Math.Max(0, e.Count - 8), e.Count - 1, iv, SessionMode.Eth, 1, e);
            for (var k = 0; k < fps.Length; k++)
            {
                var ci = Math.Max(0, e.Count - 8) + k;
                var cStart = e.Items[ci].Time;
                var direct = new FootprintAccumulator(Nq.TickSize);
                foreach (var d in new[] { d1, d2 })
                    for (var q = 0; q < d.Count; q++)
                        if (d.TimeUs[q] <= t && loc.TryStart(d.TimeUs[q] / 1_000_000L / 60 * 60, out var s) && s == cStart) direct.Add(d.Price[q], d.Volume[q], d.Aggressor[q]);
                if (direct.IsEmpty) { Assert.Null(fps[k]); continue; }
                AssertEqual(direct.ToBar(cStart), fps[k]!);
            }
        }

        // tick po ticku: ostatnia świeca rośnie razem z kursorem
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 15, 0, 0)));
        for (var s = 0; s < 120; s++)
        {
            Syn.Sync(prov, () => e.StepTick());
            var c = e.Items.Take(e.Count).ToArray();
            var f = GetBlocking(feed, c, e.Count - 1, e.Count - 1, iv, SessionMode.Eth, 1, e)[0]!;
            var vol = 0L; var cur = e.CursorUs;
            foreach (var d in new[] { d1, d2 })
                for (var q = 0; q < d.Count; q++)
                    if (d.TimeUs[q] <= cur && loc.TryStart(d.TimeUs[q] / 1_000_000L / 60 * 60, out var st) && st == c[^1].Time) vol += d.Volume[q];
            Assert.Equal(vol, f.Volume);
            Assert.Equal(c[^1].Volume, f.Volume);   // zgodne ze świecą silnika
        }
    }
}
