using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

/// <summary>Koniec bieżącej świecy z granic CandleLocator (ETH/RTH, DST, nD) i format odliczania mm:ss / hh:mm:ss.</summary>
public class CandleCountdownTests
{
    private static long Ny(int y, int mo, int d, int h, int mi = 0, int s = 0) => MarketTime.FromZone(new DateTime(y, mo, d, h, mi, s), MarketTime.NewYork);

    private static string Left(ChartInterval iv, SessionMode m, long now)
    {
        var loc = new CandleLocator(iv, m, Instrument.Nq);
        return CandleCountdown.Remaining(loc, now) is { } r ? CandleCountdown.Format(r, iv) : "-";
    }

    [Fact]
    public void Minute_Candle_Counts_Down_Within_The_Bucket_Using_Seconds()
    {
        Assert.Equal("02:30", Left(ChartInterval.M5, SessionMode.Eth, Ny(2026, 3, 4, 10, 12, 30)));
        Assert.Equal("04:59", Left(ChartInterval.M5, SessionMode.Eth, Ny(2026, 3, 4, 10, 15, 1)));
        Assert.Equal("00:01", Left(ChartInterval.M1, SessionMode.Eth, Ny(2026, 3, 4, 10, 12, 59)));
    }

    [Fact]
    public void Hour_And_Day_Use_Hours()
    {
        Assert.Equal("00:47:30", Left(ChartInterval.H1, SessionMode.Eth, Ny(2026, 3, 4, 10, 12, 30)));
        Assert.Equal("07:00:00", Left(ChartInterval.D1, SessionMode.Eth, Ny(2026, 3, 4, 10, 0, 0)));
    }

    [Fact]
    public void Eth_Day_Ends_At_17_Ny_So_The_Last_H4_Candle_Is_Short_And_The_Break_Has_No_Countdown()
    {
        Assert.Equal("02:00:00", Left(ChartInterval.H4, SessionMode.Eth, Ny(2026, 3, 4, 15, 0, 0)));
        Assert.Equal("-", Left(ChartInterval.H4, SessionMode.Eth, Ny(2026, 3, 4, 17, 30, 0)));
        Assert.Equal("-", Left(ChartInterval.D1, SessionMode.Eth, Ny(2026, 3, 4, 17, 30, 0)));
        Assert.Equal("04:00:00", Left(ChartInterval.H4, SessionMode.Eth, Ny(2026, 3, 4, 18, 0, 0)));
    }

    [Fact]
    public void Rth_Ends_At_The_Instrument_Close_And_Nothing_Outside()
    {
        Assert.Equal("15:00", Left(ChartInterval.M30, SessionMode.Rth, Ny(2026, 3, 4, 9, 45, 0)));
        Assert.Equal("04:00:00", Left(ChartInterval.D1, SessionMode.Rth, Ny(2026, 3, 4, 12, 0, 0)));
        Assert.Equal("-", Left(ChartInterval.M30, SessionMode.Rth, Ny(2026, 3, 4, 16, 0, 0)));
        Assert.Equal("-", Left(ChartInterval.M30, SessionMode.Rth, Ny(2026, 3, 4, 8, 0, 0)));
    }

    [Fact]
    public void Summer_Time_Does_Not_Shift_The_Candle_End()
    {
        Assert.Equal("00:30:00", Left(ChartInterval.H1, SessionMode.Eth, Ny(2026, 3, 9, 10, 30, 0)));
        Assert.Equal(Ny(2026, 3, 9, 11, 0, 0), End(ChartInterval.H1, SessionMode.Eth, Ny(2026, 3, 9, 10, 30, 0)));
    }

    private static long End(ChartInterval iv, SessionMode m, long now) { Assert.True(new CandleLocator(iv, m, Instrument.Nq).TryEnd(now, out var e)); return e; }

    [Fact]
    public void Multi_Day_Candle_Ends_With_The_Last_Day_Of_Its_Group_Skipping_The_Weekend()
    {
        var iv = ChartInterval.Parse("2D");
        var ends = new List<long>();
        foreach (var d in new[] { 2, 3, 4, 5, 6, 9, 10, 11, 12, 13 })   // pon-pt, dwa tygodnie (marzec 2026)
        {
            var now = Ny(2026, 3, d, 12);
            var e = End(iv, SessionMode.Eth, now);
            Assert.True(e > now);
            var ny = MarketTime.ToNewYork(e);
            Assert.Equal(17, ny.Hour); Assert.NotEqual(DayOfWeek.Saturday, ny.DayOfWeek); Assert.NotEqual(DayOfWeek.Sunday, ny.DayOfWeek);
            ends.Add(e);
        }
        Assert.InRange(ends.Distinct().Count(), 5, 6);   // 10 dni handlowych w parach: 5 świec albo 6, gdy granica pary wypada w środku okna
        for (var i = 0; i < 9; i++) Assert.True(ends[i] <= ends[i + 1]);
    }

    [Fact]
    public void Format_Rounds_Layout_By_Interval_And_Never_Goes_Negative()
    {
        Assert.Equal("59:59", CandleCountdown.Format(3599, ChartInterval.M30));
        Assert.Equal("00:00", CandleCountdown.Format(-5, ChartInterval.M5));
        Assert.Equal("01:00:00", CandleCountdown.Format(3600, ChartInterval.H1));
        Assert.Equal("47:59:59", CandleCountdown.Format(48 * 3600 - 1, ChartInterval.Parse("2D")));
    }
}
