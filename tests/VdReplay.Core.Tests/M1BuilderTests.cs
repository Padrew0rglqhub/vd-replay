using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public class M1BuilderTests
{
    private const long T0 = 1_700_000_040L; // wielokrotność 60 s

    private static long Us(long sec, double frac = 0) => (long)((sec + frac) * 1_000_000);

    private static TickDay Ticks(params (long us, double price, long vol, byte aggr)[] t) =>
        new(t.Select(x => x.us).ToArray(), t.Select(x => x.price).ToArray(), t.Select(x => x.vol).ToArray(),
            t.Select(x => x.aggr).ToArray(), t.Length);

    [Fact]
    public void Builds_Ohlcv_Buy_Sell_And_Delta_Extremes_Starting_From_First_Tick()
    {
        // delta narastająca: +5, +2, -2, -1  => dmax 5, dmin -2 (start od pierwszego ticka, nie od zera)
        var d = Ticks(
            (Us(T0, 1), 100, 5, TickDay.AggrBuy),
            (Us(T0 + 10), 103, 3, TickDay.AggrSell),
            (Us(T0 + 20), 99, 4, TickDay.AggrSell),
            (Us(T0 + 59), 101, 1, TickDay.AggrBuy));
        var bars = M1Builder.FromTicks(d);
        var b = Assert.Single(bars);
        Assert.Equal(T0, b.Time);
        Assert.Equal(100, b.Open); Assert.Equal(103, b.High); Assert.Equal(99, b.Low); Assert.Equal(101, b.Close);
        Assert.Equal(13, b.Volume); Assert.Equal(6, b.Buy); Assert.Equal(7, b.Sell);
        Assert.Equal(5, b.DMax); Assert.Equal(-2, b.DMin);
    }

    [Fact]
    public void DeltaExtremes_AreNotClampedToZero_WhenMinuteStartsWithSell()
    {
        var d = Ticks((Us(T0), 10, 4, TickDay.AggrSell), (Us(T0 + 1), 10, 1, TickDay.AggrBuy));
        var b = Assert.Single(M1Builder.FromTicks(d));
        Assert.Equal(-3, b.DMax);   // max z (-4, -3), a nie 0
        Assert.Equal(-4, b.DMin);
    }

    [Fact]
    public void Minute_Is_HalfOpen_And_Labeled_Left()
    {
        var d = Ticks((Us(T0 + 59, 0.999999), 1, 1, 0), (Us(T0 + 60), 2, 1, 0), (Us(T0 + 119), 3, 1, 0), (Us(T0 + 180), 4, 1, 0));
        var bars = M1Builder.FromTicks(d);
        Assert.Equal([T0, T0 + 60, T0 + 180], bars.Select(b => b.Time).ToArray());
        Assert.Equal(2, bars[1].Open); Assert.Equal(3, bars[1].Close); Assert.Equal(2, bars[1].Volume);
    }

    [Fact]
    public void UnknownAggressor_CountsVolume_ButNotBuySellOrDelta()
    {
        var d = Ticks((Us(T0), 1, 7, 0), (Us(T0 + 1), 1, 2, TickDay.AggrBuy));
        var b = Assert.Single(M1Builder.FromTicks(d));
        Assert.Equal(9, b.Volume); Assert.Equal(2, b.Buy); Assert.Equal(0, b.Sell);
        Assert.Equal(0, b.DMin); Assert.Equal(2, b.DMax);
    }

    [Fact]
    public void UnsortedTicks_AreSortedStably()
    {
        var d = Ticks((Us(T0 + 30), 5, 1, 0), (Us(T0 + 1), 1, 1, 0), (Us(T0 + 1), 2, 1, 0));
        var b = Assert.Single(M1Builder.FromTicks(d));
        Assert.Equal(1, b.Open); Assert.Equal(5, b.Close);
    }

    [Fact]
    public void RecordSize_Is60()
    {
        Assert.Equal(60, System.Runtime.InteropServices.Marshal.SizeOf<M1Bar>());
    }
}
