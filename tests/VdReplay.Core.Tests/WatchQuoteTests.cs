using VdReplay.Core.Charting;
using VdReplay.Core.Data;

namespace VdReplay.Core.Tests;

public class WatchQuoteTests
{
    private static long Utc(int y, int mo, int d, int h, int mi) => (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    private static M1Bar[] Bars(long from, params double[] closes) =>
        closes.Select((c, i) => new M1Bar { Time = from + i * 60, Open = c - 1, High = c + 1, Low = c - 2, Close = c }).ToArray();

    [Fact]
    public void OnlyClosedMinutes_NoFutureLeak()
    {
        var t0 = Utc(2026, 8, 20, 13, 30);
        var m1 = Bars(t0, 100, 101, 102, 103);
        Assert.Equal(101, WatchQuotes.At(m1, t0 + 120 + 59)!.Value.Last);   // minuta 13:32 jeszcze trwa
        Assert.Equal(102, WatchQuotes.At(m1, t0 + 180)!.Value.Last);
        Assert.Null(WatchQuotes.At(m1, t0 + 30));
    }

    [Fact]
    public void ChangeFromEthSessionOpen()
    {
        // 18:00 NY w sierpniu = 22:00 UTC
        var open = Utc(2026, 8, 19, 22, 0);
        Assert.Equal(open, WatchQuotes.SessionStart(Utc(2026, 8, 20, 13, 0)));
        Assert.Equal(open, WatchQuotes.SessionStart(open));
        var m1 = Bars(open - 120, 90, 95, 100, 104, 110);   // dwie minuty z poprzedniej sesji
        var q = WatchQuotes.At(m1, open + 180)!.Value;
        Assert.Equal(110, q.Last);
        Assert.Equal(110 - 99, q.Change);
    }

    [Fact]
    public void NoReplayTime_UsesLastBar()
    {
        var m1 = Bars(Utc(2026, 8, 20, 13, 30), 5, 6, 7);
        Assert.Equal(7, WatchQuotes.At(m1, null)!.Value.Last);
        Assert.Null(WatchQuotes.At([], null));
    }
}
