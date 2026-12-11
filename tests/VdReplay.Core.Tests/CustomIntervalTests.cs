using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public class CustomIntervalParseTests
{
    [Theory]
    [InlineData("2m", "2m")] [InlineData("3m", "3m")] [InlineData("10m", "10m")] [InlineData("45m", "45m")] [InlineData("90m", "90m")]
    [InlineData("2h", "2h")] [InlineData("3h", "3h")] [InlineData("12h", "12h")] [InlineData("2D", "2D")]
    [InlineData(" 7m ", "7m")] [InlineData("2H", "2h")] [InlineData("3d", "3D")]
    [InlineData("120m", "2h")] [InlineData("60m", "1h")] [InlineData("1440m", "24h")]
    public void Parses_And_Canonicalises(string text, string label)
    {
        Assert.True(ChartInterval.TryParse(text, out var iv, out var err), err);
        Assert.Equal(label, iv.Label);
    }

    [Theory]
    [InlineData("")] [InlineData("m")] [InlineData("5")] [InlineData("0m")] [InlineData("1.5h")] [InlineData("-5m")] [InlineData("5x")]
    [InlineData("5 min")] [InlineData("99999999m")] [InlineData("61D")] [InlineData("200h")] [InlineData(null)]
    public void Rejects_Garbage(string? text)
    {
        Assert.False(ChartInterval.TryParse(text, out _, out var err));
        Assert.NotEmpty(err);
    }

    [Fact]
    public void Presets_Keep_Their_Labels_And_Equality()
    {
        Assert.Equal(["1m", "5m", "15m", "30m", "1h", "4h", "1D"], ChartInterval.Presets.Select(i => i.Label));
        Assert.True(ChartInterval.TryParse("60m", out var h1, out _));
        Assert.Equal(ChartInterval.H1, h1);
        Assert.True(h1.IsPreset);
        Assert.True(ChartInterval.TryParse("90m", out var c, out _));
        Assert.False(c.IsPreset);
        Assert.Equal(90, c.Minutes);
    }
}

public class CustomIntervalAggregationTests
{
    private static long Ny(int y, int mo, int d, int h, int mi)
    {
        var local = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.NewYork), TimeSpan.Zero).ToUnixTimeSeconds();
    }

    private static M1Bar Bar(long t, double v = 1) => new() { Time = t, Open = v, High = v + 1, Low = v - 1, Close = v, Volume = 1 };
    private static M1Bar[] Minutes(long start, int n) => Enumerable.Range(0, n).Select(i => Bar(start + i * 60L, i)).ToArray();
    private static ChartInterval Iv(string s) { Assert.True(ChartInterval.TryParse(s, out var iv, out _)); return iv; }

    [Fact]
    public void M90_Eth_Splits_At_1700_And_Restarts_At_1800()
    {
        // pon 11.05: 15:00..16:59 NY (120 min), przerwa 17–18, potem 18:00..18:59 (60 min)
        var m1 = Minutes(Ny(2026, 5, 11, 15, 0), 120).Concat(Minutes(Ny(2026, 5, 11, 18, 0), 60)).ToArray();
        var c = Aggregator.Aggregate(m1, Iv("90m"), SessionMode.Eth, Instrument.Nq);
        // kotwica 18:00 NY: kubełki co 90 min → 15:00, 16:30 (ostatni, skrócony do 17:00), 18:00
        Assert.Equal(3, c.Length);
        Assert.Equal(Ny(2026, 5, 11, 15, 0), c[0].Time); Assert.Equal(90, c[0].Volume);
        Assert.Equal(Ny(2026, 5, 11, 16, 30), c[1].Time); Assert.Equal(30, c[1].Volume);
        Assert.Equal(Ny(2026, 5, 11, 18, 0), c[2].Time); Assert.Equal(60, c[2].Volume);
    }

    [Fact]
    public void M90_Eth_Full_Trading_Day_Has_16_Buckets_Last_One_30_Minutes()
    {
        var start = Ny(2026, 5, 11, 18, 0);                    // pon 18:00 → wt 17:00 NY = 1380 min
        var c = Aggregator.Aggregate(Minutes(start, 1380), Iv("90m"), SessionMode.Eth, Instrument.Nq);
        Assert.Equal(16, c.Length);
        Assert.All(c.Take(15), k => Assert.Equal(90, k.Volume));
        Assert.Equal(30, c[15].Volume);
        for (var i = 0; i < 16; i++) Assert.Equal(start + i * 5400L, c[i].Time);
    }

    [Fact]
    public void M45_Rth_Anchors_At_Open_And_Last_Bucket_Is_Short()
    {
        var m1 = Minutes(Ny(2026, 5, 12, 9, 30), 390);
        var c = Aggregator.Aggregate(m1, Iv("45m"), SessionMode.Rth, Instrument.Nq);
        Assert.Equal(9, c.Length);
        Assert.Equal(Ny(2026, 5, 12, 9, 30), c[0].Time);
        Assert.Equal(Ny(2026, 5, 12, 10, 15), c[1].Time);
        Assert.Equal(Ny(2026, 5, 12, 15, 30), c[8].Time); Assert.Equal(30, c[8].Volume);
    }

    [Fact]
    public void M90_Rth_Mgc_Uses_Its_Own_Open()
    {
        var m1 = Minutes(Ny(2026, 5, 12, 8, 20), 310);          // 08:20–13:30
        var c = Aggregator.Aggregate(m1, Iv("90m"), SessionMode.Rth, Instrument.Mgc);
        Assert.Equal(4, c.Length);
        Assert.Equal(Ny(2026, 5, 12, 8, 20), c[0].Time);
        Assert.Equal(Ny(2026, 5, 12, 9, 50), c[1].Time);
        Assert.Equal(40, c[3].Volume);                           // 310 = 3 × 90 + 40
    }

    [Fact]
    public void H2_H3_H12_Eth_Buckets()
    {
        var m1 = Minutes(Ny(2026, 5, 11, 18, 0), 1380);
        var h2 = Aggregator.Aggregate(m1, Iv("2h"), SessionMode.Eth, Instrument.Nq);
        Assert.Equal(12, h2.Length);                             // 11 × 2h + 1 × 1h
        Assert.Equal(60, h2[^1].Volume);
        var h3 = Aggregator.Aggregate(m1, Iv("3h"), SessionMode.Eth, Instrument.Nq);
        Assert.Equal(8, h3.Length);                              // 7 × 3h + 2h
        Assert.Equal(Ny(2026, 5, 12, 15, 0), h3[^1].Time); Assert.Equal(120, h3[^1].Volume);
        var h12 = Aggregator.Aggregate(m1, Iv("12h"), SessionMode.Eth, Instrument.Nq);
        Assert.Equal(2, h12.Length);
        Assert.Equal(Ny(2026, 5, 11, 18, 0), h12[0].Time); Assert.Equal(720, h12[0].Volume);
        Assert.Equal(Ny(2026, 5, 12, 6, 0), h12[1].Time); Assert.Equal(660, h12[1].Volume);
    }

    [Fact]
    public void Custom_Minute_Interval_Aggregates_Ohlcv()
    {
        var start = Ny(2026, 5, 12, 10, 0);
        var c = Aggregator.Aggregate(Minutes(start, 10), Iv("3m"), SessionMode.Eth, Instrument.Nq);
        Assert.Equal(4, c.Length);
        Assert.Equal(0, c[0].Open); Assert.Equal(3, c[0].High); Assert.Equal(-1, c[0].Low); Assert.Equal(2, c[0].Close); Assert.Equal(3, c[0].Volume);
        Assert.Equal(1, c[3].Volume);
    }

    /// <summary>Niezależna referencja: numer dnia handlowego pon–pt liczony od poniedziałku 29.12.1969.</summary>
    private static long RefDayNumber(DateTime tradingDate)
    {
        var n = (long)(tradingDate - new DateTime(1969, 12, 29)).TotalDays;
        return n / 7 * 5 + Math.Min(n % 7, 4);
    }

    [Fact]
    public void D2_Eth_Groups_Two_Trading_Days_Weekends_Dont_Count()
    {
        // dwa pełne tygodnie handlowe: jedna minuta o 10:00 NY każdego dnia pon–pt (11–15.05 i 18–22.05)
        var days = new[] { 11, 12, 13, 14, 15, 18, 19, 20, 21, 22 };
        var m1 = days.Select(d => Bar(Ny(2026, 5, d, 10, 0))).ToArray();
        var c = Aggregator.Aggregate(m1, Iv("2D"), SessionMode.Eth, Instrument.Nq);
        var expected = days.GroupBy(d => RefDayNumber(new DateTime(2026, 5, d)) / 2).Select(g => g.Count()).ToArray();
        Assert.Equal(expected, c.Select(k => (int)k.Volume).ToArray());
        Assert.InRange(c.Length, 5, 6);
        // czas świecy = początek (18:00 NY dnia poprzedniego) pierwszego dnia grupy
        Assert.Equal(Ny(2026, 5, 10, 18, 0), c[0].Time);
    }

    [Fact]
    public void D3_Rth_Groups_By_Number_Of_Trading_Days()
    {
        var days = new[] { 11, 12, 13, 14, 15 };
        var m1 = days.Select(d => Bar(Ny(2026, 5, d, 10, 0))).ToArray();
        var c = Aggregator.Aggregate(m1, Iv("3D"), SessionMode.Rth, Instrument.Nq);
        var expected = days.GroupBy(d => RefDayNumber(new DateTime(2026, 5, d)) / 3).Select(g => g.Count()).ToArray();
        Assert.Equal(expected, c.Select(k => (int)k.Volume).ToArray());
    }

    [Fact]
    public void Existing_D1_Still_One_Candle_Per_Day()
    {
        var days = new[] { 11, 12, 13 };
        var m1 = days.SelectMany(d => new[] { Bar(Ny(2026, 5, d, 10, 0)), Bar(Ny(2026, 5, d, 11, 0)) }).ToArray();
        Assert.Equal(3, Aggregator.Aggregate(m1, ChartInterval.D1, SessionMode.Eth, Instrument.Nq).Length);
    }
}
