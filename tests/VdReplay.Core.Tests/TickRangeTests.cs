using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

/// <summary>Profile, VWAP i statystyki na świecach V/T: order flow zakresu świec (FootprintFeed.RangeTick) oraz VWAP ze świec buildera.</summary>
public class TickRangeTests
{
    private static readonly Instrument Nq = Instrument.Nq;
    private const byte K = TickDay.AggrBuy, S = TickDay.AggrSell;
    private static readonly long T0 = Syn.Us(2026, 5, 12, 14, 0);

    private static FootprintFeed Feed() => new(Nq, new FootprintStore(Nq, [], _ => throw new InvalidOperationException()));

    private static (TickCandleBuilder B, List<(double P, int V, byte A)> Trades) Build(string iv, int trades, int seed)
    {
        var b = new TickCandleBuilder(ChartInterval.Parse(iv), SessionMode.Eth, Nq);
        var rnd = new Random(seed); var list = new List<(double, int, byte)>(); double px = 20000;
        for (var i = 0; i < trades; i++)
        {
            px = Math.Round((px + (rnd.Next(-3, 4)) * Nq.TickSize) / Nq.TickSize) * Nq.TickSize;
            var v = rnd.Next(1, 25); var a = rnd.Next(3) switch { 0 => K, 1 => S, _ => (byte)0 };
            b.Add(T0 + i * 7_000L, px, v, a); list.Add((px, v, a));
        }
        return (b, list);
    }

    private static void AssertSame(FootprintBar x, FootprintBar y)
    {
        Assert.Equal((x.Volume, x.Buy, x.Sell, x.Trades, x.DMax, x.DMin), (y.Volume, y.Buy, y.Sell, y.Trades, y.DMax, y.DMin));
        Assert.Equal(x.Levels.Length, y.Levels.Length);
        for (var k = 0; k < x.Levels.Length; k++) Assert.Equal((x.Levels[k].Idx, x.Levels[k].Volume, x.Levels[k].Buy, x.Levels[k].Sell), (y.Levels[k].Idx, y.Levels[k].Volume, y.Levels[k].Buy, y.Levels[k].Sell));
    }

    [Theory]
    [InlineData("37V")] [InlineData("20T")]
    public void Range_Of_All_Candles_Equals_Sum_Of_All_Trades(string iv)
    {
        var (b, trades) = Build(iv, 3000, 5);
        using var feed = Feed();
        var r = feed.RangeTick(b, 0, b.Count - 1)!;
        var lv = new Dictionary<int, (int V, int B, int S)>(); int buy = 0, sell = 0, vol = 0, run = 0, dmax = int.MinValue, dmin = int.MaxValue;
        foreach (var (p, v, a) in trades)
        {
            var idx = (int)Math.Round(p / Nq.TickSize, MidpointRounding.AwayFromZero);
            lv.TryGetValue(idx, out var l); l.V += v; if (a == K) { l.B += v; buy += v; run += v; } else if (a == S) { l.S += v; sell += v; run -= v; }
            lv[idx] = l; vol += v; dmax = Math.Max(dmax, run); dmin = Math.Min(dmin, run);
        }
        Assert.Equal((vol, buy, sell), (r.Volume, r.Buy, r.Sell));
        Assert.Equal(lv.Count, r.Levels.Length);
        foreach (var l in r.Levels) Assert.Equal(lv[l.Idx], (l.Volume, l.Buy, l.Sell));
        if (iv.EndsWith('T')) Assert.Equal(trades.Count, r.Trades);
        // ekstrema delty narastającej liczone przez całą serię świec (nie tylko w jednej)
        Assert.Equal((dmax, dmin), (r.DMax, r.DMin));
    }

    [Fact]
    public void Incremental_Extension_And_Subranges_Equal_Fresh_Merge()
    {
        var (b, _) = Build("25V", 2500, 9);
        using var inc = Feed();
        var n = b.Count;
        foreach (var end in new[] { 10, 11, 40, n / 2, n - 2, n - 1 })   // rosnący koniec: przedłużanie wcześniej policzonego zakresu
            AssertSame(new FootprintFeed(Nq, new FootprintStore(Nq, [], _ => throw new InvalidOperationException())).RangeTick(b, 3, end)!, inc.RangeTick(b, 3, end)!);
        foreach (var (a, e) in new[] { (0, 5), (50, 90), (n - 30, n - 1), (7, 7) })
            AssertSame(Feed().RangeTick(b, a, e)!, inc.RangeTick(b, a, e)!);
        // powtórne pytanie o ten sam zakres zwraca ten sam obiekt z pamięci
        Assert.Same(inc.RangeTick(b, 3, n - 2), inc.RangeTick(b, 3, n - 2));
    }

    [Fact]
    public void Forming_Candle_Is_Included_Grows_And_Does_Not_Poison_The_Cache()
    {
        var b = new TickCandleBuilder(ChartInterval.Parse("10V"), SessionMode.Eth, Nq);
        using var feed = Feed();
        for (var i = 0; i < 25; i++) b.Add(T0 + i * 1000L, 20000 + (i % 4) * Nq.TickSize, 3, K);   // 7 świec zamkniętych po 10 + świeca w budowie
        Assert.True(b.HasOpen);
        var a = feed.RangeTick(b, 0, b.Count - 1)!;
        Assert.Equal(75, a.Volume);
        b.Add(T0 + 30_000L, 20010, 4, S);
        var c = feed.RangeTick(b, 0, b.Count - 1)!;
        Assert.Equal(79, c.Volume); Assert.Equal(75, c.Buy);
        Assert.Equal(4, c.Sell);
        Assert.Null(feed.RangeTick(b, 5, 2));
    }

    [Fact]
    public void Vwap_On_Tick_Candles_Restarts_At_The_Trading_Day_Boundary()
    {
        var b = new TickCandleBuilder(ChartInterval.Parse("10V"), SessionMode.Eth, Nq);
        for (var i = 0; i < 6; i++) b.Add(Syn.NyUs(2026, 5, 12, 17, 50 + i), 100 + i, 5, K);
        for (var i = 0; i < 6; i++) b.Add(Syn.NyUs(2026, 5, 12, 18, 1 + i), 200 + i, 5, K);
        var s = new VwapSettings { Unit = VaUnit.Days, Value = 1 };
        var r = VaVwap.Compute(b.Items, 0, b.Count - 1, s);
        var dayStart = Syn.NyUs(2026, 5, 12, 18, 0) / 1_000_000L; var cut = 0; while (b.Items[cut].Time < dayStart) cut++;
        Assert.NotEqual(r.Segment[0], r.Segment[b.Count - 1]);
        Assert.InRange(r.Vwap[0], 99, 106);                      // dzień przed 18:00 NY
        Assert.InRange(r.Vwap[b.Count - 1], 199, 206);           // nowy dzień liczy od zera, bez poprzedniego
        Assert.Equal(r.Vwap[cut], VaVwap.PriceOf(b.Items[cut], s.Price), 6);   // pierwsza świeca dnia = jej własna cena
    }
}
