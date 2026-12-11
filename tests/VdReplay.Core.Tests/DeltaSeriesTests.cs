using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class DeltaSeriesTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    [Theory]
    [InlineData("1m")]
    [InlineData("5m")]
    [InlineData("90m")]
    public void Delta_Bars_Equal_Footprint_Delta_And_Extremes_Per_Candle(string ivs)
    {
        var iv = ChartInterval.Parse(ivs);
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 21, maxGapMs: 3000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 8, 0), 22, d1.Price[d1.Count - 1], maxGapMs: 3000);
        var days = new Dictionary<string, TickDay> { ["2026-05-12"] = d1, ["2026-05-13"] = d2 };
        var m1 = Syn.M1(d1, d2);
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var store = new FootprintStore(Nq, days.Keys, k => days[k]);
        using var feed = new FootprintFeed(Nq, store);
        FootprintBar?[] fps;
        while (true) { fps = feed.Get(candles, candles.Length, 0, candles.Length - 1, iv, SessionMode.Eth, 1, null, out var pend); if (!pend) break; Thread.Sleep(10); }

        var (delta, cvd) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, null);
        for (var i = 0; i < candles.Length; i++)
        {
            var f = fps[i];
            if (f is null) { Assert.False(delta[i].Has); continue; }
            Assert.True(delta[i].Has);
            Assert.Equal(f.Delta, delta[i].Delta);
            Assert.Equal(f.DMax, delta[i].High); Assert.Equal(f.DMin, delta[i].Low);
            Assert.Equal(cvd[i].Close - cvd[i].Open, delta[i].Delta);
            Assert.True(cvd[i].High >= Math.Max(cvd[i].Open, cvd[i].Close) && cvd[i].Low <= Math.Min(cvd[i].Open, cvd[i].Close));
        }
    }

    private static M1Bar[] Synthetic(DateTime fromUtc, DateTime toUtc)
    {
        var l = new List<M1Bar>();
        for (var t = fromUtc; t < toUtc; t = t.AddMinutes(1))
            l.Add(new M1Bar { Time = (long)(t - MarketTime.Epoch).TotalSeconds, Open = 100, High = 101, Low = 99, Close = 100, Volume = 3, Buy = 2, Sell = 1, DMax = 1, DMin = 0 });
        return l.ToArray();
    }

    [Fact]
    public void Cvd_Resets_At_1800_New_York_Before_And_After_The_Dst_Change()
    {
        // pt 6.03.2026 12:00 UTC .. wt 10.03.2026 12:00 UTC; DST USA zaczyna się w niedzielę 8.03 o 2:00 NY (18:00 NY = 23:00 UTC przed, 22:00 UTC po)
        var m1 = Synthetic(new DateTime(2026, 3, 6, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        var iv = ChartInterval.M1;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var (_, cvd) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, null);

        var resets = Enumerable.Range(0, candles.Length).Where(i => cvd[i].Open == 0).Select(i => MarketTime.ToUtc(candles[i].Time)).ToList();
        Assert.Contains(new DateTime(2026, 3, 6, 23, 0, 0, DateTimeKind.Utc), resets);   // pt 18:00 EST
        Assert.Contains(new DateTime(2026, 3, 7, 23, 0, 0, DateTimeKind.Utc), resets);   // sob 18:00 EST
        Assert.Contains(new DateTime(2026, 3, 8, 22, 0, 0, DateTimeKind.Utc), resets);   // nd 18:00 EDT (po zmianie czasu)
        Assert.Contains(new DateTime(2026, 3, 9, 22, 0, 0, DateTimeKind.Utc), resets);   // pn 18:00 EDT
        Assert.DoesNotContain(new DateTime(2026, 3, 8, 23, 0, 0, DateTimeKind.Utc), resets);   // stara godzina resetu już nie obowiązuje

        // w obrębie dnia handlowego CVD rośnie o delta (=+1/min) i jest ciągłe: close[k] == open[k+1]
        for (var i = 0; i + 1 < candles.Length; i++)
        {
            Assert.Equal(1, cvd[i].Close - cvd[i].Open);
            if (cvd[i + 1].Open != 0) Assert.Equal(cvd[i].Close, cvd[i + 1].Open);
        }
        // minuta tuż przed resetem po DST ma pełne 1260 minut sesji w CVD (dzień z 23 h: 18:00 → 17:00 NY po przejściu) — tu: 22:00 UTC 8.03 do 21:59 UTC 9.03 = 1440 min
        var before = Array.FindIndex(candles, k => MarketTime.ToUtc(k.Time) == new DateTime(2026, 3, 9, 21, 59, 0, DateTimeKind.Utc));
        Assert.Equal(1440, cvd[before].Close);
    }

    [Fact]
    public void Cvd_Can_Reset_At_Rth_Open_Instead()
    {
        var m1 = Synthetic(new DateTime(2026, 7, 6, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 7, 8, 12, 0, 0, DateTimeKind.Utc));
        var iv = ChartInterval.M1;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var (_, cvd) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.RthOpen, null);
        var resets = Enumerable.Range(0, candles.Length).Where(i => cvd[i].Open == 0).Select(i => MarketTime.ToUtc(candles[i].Time)).ToList();
        Assert.Contains(new DateTime(2026, 7, 7, 13, 30, 0, DateTimeKind.Utc), resets);   // 9:30 EDT
        Assert.DoesNotContain(new DateTime(2026, 7, 7, 22, 0, 0, DateTimeKind.Utc), resets);   // 18:00 NY nie resetuje w tym trybie
    }

    [Fact]
    public void Cvd_None_Never_Resets_And_A_Window_Matches_The_Full_Run()
    {
        var m1 = Synthetic(new DateTime(2026, 7, 6, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 7, 8, 12, 0, 0, DateTimeKind.Utc));
        var iv = ChartInterval.M5;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var (_, full) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.None, null);
        for (var i = 1; i < full.Length; i++) if (full[i].Has && full[i - 1].Has) Assert.Equal(full[i - 1].Close, full[i].Open);   // bez zerowania
        var (_, part) = DeltaSeries.Compute(candles, 300, 340, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.None, null, candles[0].Time);
        for (var k = 0; k < part.Length; k++) Assert.Equal(full[300 + k], part[k]);
    }

    [Fact]
    public void Cvd_Window_Starting_Mid_Session_Has_The_Same_Values_As_The_Full_Run()
    {
        var m1 = Synthetic(new DateTime(2026, 3, 9, 22, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        var iv = ChartInterval.M5;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var (_, full) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, null);
        var (_, part) = DeltaSeries.Compute(candles, 100, 140, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, null);
        for (var k = 0; k < part.Length; k++) Assert.Equal(full[100 + k], part[k]);
    }

    [Fact]
    public void Minutes_Before_The_First_Tick_Have_No_Delta()
    {
        var m1 = Synthetic(new DateTime(2026, 3, 9, 22, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 9, 23, 0, 0, DateTimeKind.Utc));
        var iv = ChartInterval.M5;
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var firstTick = m1[30].Time;
        var (delta, _) = DeltaSeries.Compute(candles, 0, candles.Length - 1, m1, firstTick, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, null);
        Assert.False(delta[0].Has); Assert.False(delta[5].Has); Assert.True(delta[6].Has);
    }

    [Fact]
    public void Replay_Delta_At_T_Equals_Ticks_Up_To_T_Without_The_Future()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 31, maxGapMs: 3000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 8, 0), 32, d1.Price[d1.Count - 1], maxGapMs: 3000);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var iv = ChartInterval.Parse("5m");
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        var loc = new CandleLocator(iv, SessionMode.Eth, Nq);

        foreach (var t in new[] { Syn.Us(2026, 5, 12, 14, 3, 17, 250), Syn.Us(2026, 5, 12, 20, 7, 59, 999), Syn.Us(2026, 5, 13, 0, 2, 44), Syn.Us(2026, 5, 13, 6, 41, 3) })
        {
            Syn.Sync(prov, () => e.Seek(t));
            var c = e.Items.Take(e.Count).ToArray();
            var from = Math.Max(0, c.Length - 12);
            var (delta, cvd) = DeltaSeries.Compute(c, from, c.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, e);
            // brute force z ticków <= T: delta ostatniej świecy
            long buy = 0, sell = 0, run = 0, dmax = long.MinValue, dmin = long.MaxValue;
            foreach (var d in new[] { d1, d2 })
                for (var q = 0; q < d.Count; q++)
                {
                    if (d.TimeUs[q] > t) continue;
                    if (!loc.TryStart(d.TimeUs[q] / 1_000_000L / 60 * 60, out var s) || s != c[^1].Time) continue;
                    if (d.Aggressor[q] == TickDay.AggrBuy) { buy += d.Volume[q]; run += d.Volume[q]; } else if (d.Aggressor[q] == TickDay.AggrSell) { sell += d.Volume[q]; run -= d.Volume[q]; }
                    dmax = Math.Max(dmax, run); dmin = Math.Min(dmin, run);
                }
            var last = delta[^1];
            Assert.True(last.Has);
            Assert.Equal(buy - sell, last.Delta); Assert.Equal(dmax, last.High); Assert.Equal(dmin, last.Low);
            Assert.Equal(cvd[^1].Close - cvd[^1].Open, last.Delta);
        }
    }
}
