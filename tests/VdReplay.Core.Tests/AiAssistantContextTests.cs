using VdReplay.Core.Ai;
using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

/// <summary>Kontekst darmowego asystenta (e6f B): tylko świece do czasu replaya, czas PL, ostatnia „forming”.</summary>
public class AiAssistantContextTests
{
    private static Candle C(long t, double c) => new() { Time = t, Open = c - 1, High = c + 2, Low = c - 2, Close = c, Volume = 100 };

    [Fact]
    public void No_future_candles_and_limit()
    {
        var t0 = 1_787_232_000L;   // 2026-08-20 13:20 UTC
        var candles = Enumerable.Range(0, 100).Select(i => C(t0 + i * 60, 1000 + i)).ToArray();
        var now = (t0 + 40 * 60 + 30) * 1_000_000L;   // w trakcie świecy nr 40
        var up = AssistantContext.UpTo(candles, now, 10);
        Assert.Equal(10, up.Count);
        Assert.Equal(t0 + 40 * 60, up[^1].Time);
        Assert.All(up, c => Assert.True(c.Time * 1_000_000L <= now));

        var text = AssistantContext.Build("NQ", ChartInterval.M1, now, candles, 10);
        Assert.Contains("Symbol: NQ", text);
        Assert.Contains("Interval: 1m", text);
        Assert.Contains("Replay time: 2026-08-20 14:00:30 UTC = 2026-08-20 16:00:30 Europe/Warsaw", text);   // CEST = UTC+2
        Assert.Contains("1040.00", text);
        Assert.DoesNotContain("1043.00", text);
        Assert.EndsWith("(forming)\n", text);
        Assert.Contains("08-20 16:00 1039.00 1042.00 1038.00 1040.00 100", text);
    }

    [Fact]
    public void Empty_and_question()
    {
        var text = AssistantContext.Build("MGC", ChartInterval.M5, 1_000_000L, [], priceDecimals: 1);
        Assert.Contains("No candles loaded yet.", text);
        var q = AssistantContext.Question(text, "  trend?  ");
        Assert.StartsWith("CHART CONTEXT", q);
        Assert.EndsWith("QUESTION\ntrend?", q);
    }
}
