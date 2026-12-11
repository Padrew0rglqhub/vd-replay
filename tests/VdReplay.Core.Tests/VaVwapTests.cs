using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

public class VaVwapTests
{
    private static long Sec(int h, int mi) => (long)(new DateTime(2026, 5, 12, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    private static Candle[] Minutes(int fromH, int count, int seed = 5)
    {
        var rnd = new Random(seed); var px = 20000.0; var res = new Candle[count];
        for (var i = 0; i < count; i++)
        {
            var o = px; px += rnd.Next(-6, 7) * 0.25; var cl = px;
            res[i] = new Candle { Time = Sec(fromH, 0) + i * 60, Open = o, High = Math.Max(o, cl) + rnd.Next(0, 3) * 0.25, Low = Math.Min(o, cl) - rnd.Next(0, 3) * 0.25, Close = cl, Volume = rnd.Next(0, 40) };
        }
        return res;
    }

    [Fact]
    public void Cumulative_Hourly_Vwap_Matches_Brute_Force_And_Restarts_At_Every_Hour()
    {
        var c = Minutes(10, 150);
        var s = new VwapSettings();                         // 1 Hour, HLC/3, Cumulative
        var r = VaVwap.Compute(c, 0, c.Length - 1, s);
        for (var i = 0; i < c.Length; i++)
        {
            var hourStart = c[i].Time / 3600 * 3600;
            double a = 0, b = 0;
            foreach (var k in Enumerable.Range(0, i + 1).Where(k => c[k].Time >= hourStart)) { var sz = Math.Max(c[k].Volume, 1); a += sz; b += (c[k].High + c[k].Low + c[k].Close) / 3 * sz; }
            Assert.Equal(b / a, r.Vwap[i], 9);
            Assert.Equal(hourStart, r.Segment[i]);
        }
        Assert.NotEqual(r.Segment[59], r.Segment[60]);      // granica godziny
    }

    [Fact]
    public void Four_Hour_Period_Uses_Utc_Multiples_And_Price_Type_Close()
    {
        var c = Minutes(7, 120);                            // 07:00..08:59 — granica 08:00 UTC
        var r = VaVwap.Compute(c, 0, c.Length - 1, new VwapSettings { Value = 4, Price = VaPrice.Close });
        Assert.Equal(Sec(4, 0), r.Segment[0]); Assert.Equal(Sec(8, 0), r.Segment[60]);
        Assert.Equal(c[60].Close, r.Vwap[60], 9);           // pierwsza świeca nowego okresu: VWAP = jej cena
    }

    [Fact]
    public void Deviation_Variants_And_Mpd()
    {
        var c = new[]
        {
            new Candle { Time = Sec(10, 0), Open = 10, High = 12, Low = 8, Close = 10, Volume = 10 },
            new Candle { Time = Sec(10, 1), Open = 10, High = 16, Low = 10, Close = 14, Volume = 30 },
        };
        var s = new VwapSettings { Price = VaPrice.Close };
        var r = VaVwap.Compute(c, 0, 1, s);
        Assert.Equal((10 * 10 + 14 * 30) / 40.0, r.Vwap[1], 9);                           // 13
        Assert.Equal(Math.Sqrt((10 * 100 + 30 * 196) / 40.0 - 13 * 13), r.Dev[1], 9);     // VWAP Variance
        Assert.Equal(0, r.Dev[0], 9);
        s.StdType = VwapStdType.StandardDeviation;
        var r2 = VaVwap.Compute(c, 0, 1, s);
        Assert.Equal(0, r2.Dev[0], 9);                                                    // jedna wartość → 0
        Assert.Equal(Math.Abs(13 - 10) / Math.Sqrt(2), r2.Dev[1], 9);                     // próbkowe (n−1) z serii {10, 13}
        Assert.Equal(13 + 2 * (16 - 8) / 2.0, r.MpdHi[1], 9); Assert.Equal(13 - 2 * (16 - 8) / 2.0, r.MpdLo[1], 9);
        var bnd = r.Bands(1, 2); Assert.Equal(13 - 2 * r.Dev[1], bnd[0], 9); Assert.Equal(13 + 2 * r.Dev[1], bnd[1], 9);
    }

    [Fact]
    public void Rolling_Needs_A_Full_Window_And_Slides()
    {
        var c = Minutes(10, 40);
        var s = new VwapSettings { Rolling = true, RollingPeriod = 5, Price = VaPrice.Close };
        var r = VaVwap.Compute(c, 0, c.Length - 1, s);
        for (var i = 0; i < 4; i++) Assert.True(double.IsNaN(r.Vwap[i]));
        for (var i = 4; i < c.Length; i++)
        {
            double a = 0, b = 0;
            for (var k = i - 4; k <= i; k++) { var sz = Math.Max(c[k].Volume, 1); a += sz; b += c[k].Close * sz; }
            Assert.Equal(b / a, r.Vwap[i], 9);
        }
        Assert.Equal(16, VaVwap.StartIndex(c, c.Length, 20, s));
    }

    [Fact]
    public void Value_At_A_Candle_Never_Depends_On_Later_Candles_And_Start_Index_Gives_Same_Values()
    {
        var c = Minutes(10, 300);
        var s = new VwapSettings { Value = 4 };
        var full = VaVwap.Compute(c, 0, c.Length - 1, s);
        var cut = VaVwap.Compute(c.Take(137).ToArray(), 0, 136, s);                        // „replay” zatrzymany w świecy 136
        for (var i = 0; i < 137; i++) Assert.Equal(full.Vwap[i], cut.Vwap[i], 12);
        var from = 150; var st = VaVwap.StartIndex(c, c.Length, from, s);
        var part = VaVwap.Compute(c, st, c.Length - 1, s);
        for (var i = from; i < c.Length; i++) Assert.Equal(full.Vwap[i], part.At(i), 12);   // liczenie od początku okresu = liczenie od początku danych
    }

    [Fact]
    public void Anchored_Vwap_Is_One_Cumulative_Sum_From_The_Anchor_Across_Period_Borders()
    {
        var c = Minutes(10, 200);
        var s = new VwapSettings { Price = VaPrice.Close, Rolling = true };      // Rolling nie dotyczy kotwicy
        var r = VaVwap.Compute(c, 37, 199, s, anchored: true);
        double a = 0, b = 0;
        for (var i = 37; i < 200; i++)
        {
            var sz = Math.Max(c[i].Volume, 1); a += sz; b += c[i].Close * sz;
            Assert.Equal(b / a, r.Vwap[i - 37], 9);
            Assert.Equal(c[37].Time, r.Segment[i - 37]);                               // jeden segment mimo granic godzin
        }
    }

    [Fact]
    public void Custom_Vwap_Objects_Persist_And_Normalize()
    {
        var v = new VaSettings();
        Assert.Equal(1, v.NextVwapId());
        v.CustomVwaps.Add(new CustomVwap { Id = 1, LeftSec = 1000, Custom = true, RightSec = 500 });   // prawa granica przed lewą
        v.CustomVwaps.Add(new CustomVwap { Id = 2, LeftSec = 0 });                                       // bez kotwicy
        Assert.True(v.Any);
        var back = v.Clone(); back.Normalize();
        var cv = Assert.Single(back.CustomVwaps);
        Assert.True(cv.Custom); Assert.True(cv.RightSec > cv.LeftSec); Assert.Equal(VaPrice.HLC3, cv.Cfg.Price);
        Assert.Equal(2, back.NextVwapId());
    }
}
