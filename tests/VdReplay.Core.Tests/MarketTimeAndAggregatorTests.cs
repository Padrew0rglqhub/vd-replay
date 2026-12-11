using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public class AggregatorTests
{
    private static long NyToUtc(int y, int mo, int d, int h, int mi)
    {
        var local = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.NewYork), TimeSpan.Zero).ToUnixTimeSeconds();
    }

    private static M1Bar Bar(long t, double o, double h, double l, double c, int v = 1) =>
        new() { Time = t, Open = o, High = h, Low = l, Close = c, Volume = v };

    /// <summary>Minuty co 60 s od (start) przez <paramref name="minutes"/>, cena = indeks minuty.</summary>
    private static M1Bar[] Run(long start, int minutes) =>
        Enumerable.Range(0, minutes).Select(i => Bar(start + i * 60L, i, i + 0.5, i - 0.5, i + 0.25)).ToArray();

    [Fact]
    public void M5_Buckets_Aggregate_Ohlcv()
    {
        var start = NyToUtc(2026, 5, 12, 10, 0);
        var c = Aggregator.Aggregate(Run(start, 12), ChartInterval.M5, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(3, c.Length);
        Assert.Equal(start, c[0].Time);
        Assert.Equal(0, c[0].Open); Assert.Equal(4.5, c[0].High); Assert.Equal(-0.5, c[0].Low); Assert.Equal(4.25, c[0].Close); Assert.Equal(5, c[0].Volume);
        Assert.Equal(start + 600, c[2].Time);
        Assert.Equal(2, c[2].Volume);
    }

    [Fact]
    public void M1_PassThrough_Eth()
    {
        var m1 = Run(NyToUtc(2026, 5, 12, 10, 0), 7);
        var c = Aggregator.Aggregate(m1, ChartInterval.M1, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(7, c.Length);
        Assert.Equal(m1[3].Time, c[3].Time);
    }

    [Fact]
    public void H1_And_M30_Boundaries_AreClockAligned()
    {
        var start = NyToUtc(2026, 5, 12, 9, 50);
        var h = Aggregator.Aggregate(Run(start, 30), ChartInterval.H1, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(2, h.Length);
        Assert.Equal(NyToUtc(2026, 5, 12, 9, 0), h[0].Time);
        Assert.Equal(10, h[0].Volume);
        Assert.Equal(NyToUtc(2026, 5, 12, 10, 0), h[1].Time);
        var m = Aggregator.Aggregate(Run(start, 30), ChartInterval.M30, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(2, m.Length);
    }

    [Fact]
    public void H4_Eth_IsAnchoredAt1800NewYork()
    {
        // 17:59 (koniec poprzedniego dnia), 18:00 i 21:59 -> jedna świeca od 18:00; 22:00 -> następna
        var t = new[] { NyToUtc(2026, 5, 11, 16, 59), NyToUtc(2026, 5, 11, 18, 0), NyToUtc(2026, 5, 11, 21, 59), NyToUtc(2026, 5, 11, 22, 0), NyToUtc(2026, 5, 12, 1, 59), NyToUtc(2026, 5, 12, 2, 0) };
        var m1 = t.Select(x => Bar(x, 1, 1, 1, 1)).ToArray();
        var c = Aggregator.Aggregate(m1, ChartInterval.H4, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(4, c.Length);
        Assert.Equal(NyToUtc(2026, 5, 11, 14, 0), c[0].Time);
        Assert.Equal(NyToUtc(2026, 5, 11, 18, 0), c[1].Time); Assert.Equal(2, c[1].Volume);
        Assert.Equal(NyToUtc(2026, 5, 11, 22, 0), c[2].Time); Assert.Equal(2, c[2].Volume);
        Assert.Equal(NyToUtc(2026, 5, 12, 2, 0), c[3].Time);
    }

    [Fact]
    public void D1_Eth_TradingDay_CrossesMidnight()
    {
        // pon 11.05: sesja od niedzieli 18:00 NY; wtorek 12.05 zaczyna się o 18:00 w poniedziałek
        var sunEve = NyToUtc(2026, 5, 10, 18, 0);
        var monAft = NyToUtc(2026, 5, 11, 15, 0);
        var mon1659 = NyToUtc(2026, 5, 11, 16, 59);
        var monEve = NyToUtc(2026, 5, 11, 18, 0);
        var tueMorn = NyToUtc(2026, 5, 12, 3, 0);
        var m1 = new[] { sunEve, monAft, mon1659, monEve, tueMorn }.Select(x => Bar(x, 1, 2, 0, 1, 10)).ToArray();
        var d = Aggregator.Aggregate(m1, ChartInterval.D1, SessionMode.Eth, Instrument.Nq);
        Assert.Equal(2, d.Length);
        Assert.Equal(30, d[0].Volume);
        Assert.Equal(sunEve, d[0].Time);
        Assert.Equal(20, d[1].Volume);
        Assert.Equal(new DateTime(2026, 5, 11), Aggregator.TradingDate(d[0].Time, SessionMode.Eth));
        Assert.Equal(new DateTime(2026, 5, 12), Aggregator.TradingDate(d[1].Time, SessionMode.Eth));
    }

    [Theory]
    [InlineData(2026, 1, 14)]   // zima: 09:30 NY = 14:30 UTC
    [InlineData(2026, 7, 14)]   // lato: 09:30 NY = 13:30 UTC
    [InlineData(2026, 3, 10)]   // tydzień po zmianie w USA (08.03), przed zmianą w Europie (29.03)
    [InlineData(2026, 10, 28)]  // po zmianie w Europie (25.10), przed zmianą w USA (01.11)
    [InlineData(2026, 11, 3)]   // po obu zmianach
    public void Rth_Mnq_Keeps_0930_to_1600_NewYork_Regardless_Of_Dst(int y, int mo, int d)
    {
        // pełna doba minut: 00:00..23:59 NY
        var start = NyToUtc(y, mo, d, 0, 0);
        var m1 = Run(start, 24 * 60);
        var c = Aggregator.Aggregate(m1, ChartInterval.M1, SessionMode.Rth, Instrument.Nq);
        Assert.Equal(390, c.Length);
        Assert.Equal(NyToUtc(y, mo, d, 9, 30), c[0].Time);
        Assert.Equal(NyToUtc(y, mo, d, 15, 59), c[^1].Time);
    }

    [Fact]
    public void Rth_Mgc_Is_0820_to_1330()
    {
        var m1 = Run(NyToUtc(2026, 7, 14, 0, 0), 24 * 60);
        var c = Aggregator.Aggregate(m1, ChartInterval.M1, SessionMode.Rth, Instrument.Mgc);
        Assert.Equal(310, c.Length);
        Assert.Equal(NyToUtc(2026, 7, 14, 8, 20), c[0].Time);
        Assert.Equal(NyToUtc(2026, 7, 14, 13, 29), c[^1].Time);
    }

    [Fact]
    public void Rth_HigherIntervals_Aggregate_OnlyRthMinutes_AnchoredAtOpen()
    {
        var m1 = Run(NyToUtc(2026, 7, 14, 0, 0), 24 * 60);
        var h4 = Aggregator.Aggregate(m1, ChartInterval.H4, SessionMode.Rth, Instrument.Nq);
        Assert.Equal(2, h4.Length); // 09:30-13:30 i 13:30-16:00
        Assert.Equal(240, h4[0].Volume); Assert.Equal(150, h4[1].Volume);
        var h1 = Aggregator.Aggregate(m1, ChartInterval.H1, SessionMode.Rth, Instrument.Nq);
        Assert.Equal(7, h1.Length);
        Assert.Equal(NyToUtc(2026, 7, 14, 9, 30), h1[0].Time);
        Assert.Equal(30, h1[^1].Volume);
        var d1 = Aggregator.Aggregate(m1, ChartInterval.D1, SessionMode.Rth, Instrument.Nq);
        Assert.Single(d1);
        Assert.Equal(390, d1[0].Volume);
    }

    [Fact]
    public void Eth_Day_On_DstSpringForward_Weekend_Stays_Consistent()
    {
        // niedziela 08.03.2026 (USA przechodzą na lato o 02:00): sesja od 18:00 NY nadal startuje świecę dnia o 18:00 czasu lokalnego
        var open = NyToUtc(2026, 3, 8, 18, 0);
        var m1 = Run(open, 60);
        var d = Aggregator.Aggregate(m1, ChartInterval.D1, SessionMode.Eth, Instrument.Nq);
        Assert.Single(d);
        Assert.Equal(open, d[0].Time);
    }
}

public class MarketTimeTests
{
    private static long Utc(int y, int mo, int d, int h, int mi) =>
        new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    [Theory]
    [InlineData(2026, 1, 14, 14, 30, 15, 30)]  // zima: PL = UTC+1
    [InlineData(2026, 7, 14, 13, 30, 15, 30)]  // lato: PL = UTC+2
    [InlineData(2026, 3, 10, 13, 30, 14, 30)]  // marzec: USA już po zmianie, PL jeszcze zimą => 09:30 NY = 14:30 PL
    [InlineData(2026, 10, 28, 13, 30, 14, 30)] // PL już zimą, USA jeszcze latem
    public void Warsaw_Time_Follows_Dst(int y, int mo, int d, int uh, int um, int ph, int pm)
    {
        var w = MarketTime.ToWarsaw(Utc(y, mo, d, uh, um));
        Assert.Equal(new DateTime(y, mo, d, ph, pm, 0), w);
    }

    [Fact]
    public void NewYork_Time_Follows_Dst()
    {
        Assert.Equal(new DateTime(2026, 3, 10, 9, 30, 0), MarketTime.ToNewYork(Utc(2026, 3, 10, 13, 30)));
        Assert.Equal(new DateTime(2026, 1, 14, 9, 30, 0), MarketTime.ToNewYork(Utc(2026, 1, 14, 14, 30)));
    }
}
