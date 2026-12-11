using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

public class FootprintAnalysisTests
{
    /// <summary>Świeca z poziomów (idx, buy, sell); Volume = buy + sell.</summary>
    private static FootprintBar Bar(params (int idx, int buy, int sell)[] lv) => new()
    {
        Time = 0, Step = 1,
        Levels = lv.Select(l => new FpLevel { Idx = l.idx, Buy = l.buy, Sell = l.sell, Volume = l.buy + l.sell, Trades = 1 }).ToArray(),
        Volume = lv.Sum(l => l.buy + l.sell), Buy = lv.Sum(l => l.buy), Sell = lv.Sum(l => l.sell),
    };

    private static FootprintSettings Tiers(bool t1 = true, bool t2 = false, bool t3 = false) =>
        new() { Imb1On = t1, Imb2On = t2, Imb3On = t3 };

    // ───────────────────────── POC ─────────────────────────
    [Fact]
    public void Poc_Is_Max_Volume_And_A_Tie_Goes_To_The_Lower_Level()
    {
        var f = Bar((10, 5, 5), (11, 9, 1), (12, 3, 7), (13, 2, 2));   // 10, 10, 10, 4  => remis między 10/11/12
        Assert.Equal(0, FootprintAnalysis.Poc(f));
        var g = Bar((10, 1, 1), (11, 6, 4), (12, 2, 3));
        Assert.Equal(1, FootprintAnalysis.Poc(g));
        Assert.Equal(-1, FootprintAnalysis.Poc(Bar()));
    }

    // ───────────────────────── Value Area ─────────────────────────
    [Fact]
    public void ValueArea_Grows_One_Level_At_A_Time_From_Poc_And_A_Tie_Takes_The_Lower_Level()
    {
        // wolumeny po poziomach (rosnąco): 4, 10, 30, 8, 8, 20   suma 80; 70% = 56
        var f = Bar((1, 2, 2), (2, 5, 5), (3, 15, 15), (4, 4, 4), (5, 4, 4), (6, 10, 10));
        var poc = FootprintAnalysis.Poc(f);
        Assert.Equal(2, poc);
        var (lo, hi) = FootprintAnalysis.ValueArea(f, poc, 70);
        // 30 → obok: 10 (dół) vs 8 (góra) → dół (40) → 4 vs 8 → góra (48) → 4 vs 8 → góra (56) => osiągnięto 56 = 70%
        Assert.Equal((1, 4), (lo, hi) switch { var (a, b) => (a, b) });
        // remis: poziomy 8 vs 8 pod/nad pocem => dolny
        var g = Bar((1, 4, 4), (2, 15, 15), (3, 4, 4));   // 8, 30, 8  suma 46; 70% = 32.2
        var (l2, h2) = FootprintAnalysis.ValueArea(g, 1, 70);
        Assert.Equal((0, 1), (l2, h2));   // 30 < 32.2 → dołącza dolny (remis), 38 >= 32.2 stop
    }

    [Fact]
    public void ValueArea_100_Percent_Is_Whole_Profile_And_1_Level_Profile_Is_That_Level()
    {
        var f = Bar((1, 1, 1), (2, 3, 3), (3, 1, 1));
        Assert.Equal((0, 2), FootprintAnalysis.ValueArea(f, 1, 100));
        var one = Bar((5, 4, 4));
        Assert.Equal((0, 0), FootprintAnalysis.ValueArea(one, 0, 70));
    }

    [Fact]
    public void ValueArea_Is_Not_The_Cme_Two_Levels_At_A_Time_Method()
    {
        // 30 (POC), pod nim 9 i 1, nad nim 1 i 1: wzorzec bierze po jednym poziomie (9, potem 1+...); CME porównałoby pary (9+1) vs (1+1)
        var f = Bar((1, 1, 0), (2, 9, 0), (3, 30, 0), (4, 1, 0), (5, 1, 0));   // suma 42, 70% = 29.4
        var (lo, hi) = FootprintAnalysis.ValueArea(f, 2, 70);
        Assert.Equal((2, 2), (lo, hi));   // sam POC (30) już ≥ 29.4
        var (l2, h2) = FootprintAnalysis.ValueArea(f, 2, 80);   // 80% = 33.6 → dołącza 9 (dół)
        Assert.Equal((1, 2), (l2, h2));
    }

    // ───────────────────────── imbalance po skosie ─────────────────────────
    [Fact]
    public void Imbalance_Compares_Sell_Of_Lower_Level_With_Buy_Of_Upper_Level()
    {
        // idx 10: sell 30; idx 11: buy 10  => sell/buy = 3  => sprzedażowy na niższym (10); idx 11 sell 2 / idx 12 buy 50 => kupnowy na 12 (50/2=25)
        var f = Bar((10, 0, 30), (11, 10, 2), (12, 50, 0));
        var (sell, buy) = FootprintAnalysis.Imbalance(f, Tiers());
        Assert.Equal(new byte[] { 1, 0, 0 }, sell);
        Assert.Equal(new byte[] { 0, 0, 1 }, buy);
    }

    [Fact]
    public void Imbalance_Below_Threshold_Is_Not_Flagged_And_Threshold_Is_Inclusive()
    {
        var f = Bar((10, 0, 29), (11, 10, 0));    // 2.9×
        Assert.All(FootprintAnalysis.Imbalance(f, Tiers()).Sell, t => Assert.Equal(0, t));
        var g = Bar((10, 0, 30), (11, 10, 0));    // dokładnie 3×
        Assert.Equal(1, FootprintAnalysis.Imbalance(g, Tiers()).Sell[0]);
    }

    [Theory]
    [InlineData(30, 1)]    // 3×  → próg 300
    [InlineData(59, 1)]    // 5.9×
    [InlineData(60, 2)]    // 6×  → próg 600 wygrywa z 300
    [InlineData(95, 3)]    // 9.5× → próg 900 wygrywa
    public void Highest_Matching_Enabled_Threshold_Wins(int sell, int expectedTier)
    {
        var f = Bar((10, 0, sell), (11, 10, 0));
        var (s, _) = FootprintAnalysis.Imbalance(f, Tiers(true, true, true));
        Assert.Equal(expectedTier, s[0]);
    }

    [Fact]
    public void Disabled_Higher_Threshold_Falls_Back_To_The_Next_Enabled_One()
    {
        var f = Bar((10, 0, 95), (11, 10, 0));
        Assert.Equal(1, FootprintAnalysis.Imbalance(f, Tiers(true, false, false)).Sell[0]);
        Assert.Equal(2, FootprintAnalysis.Imbalance(f, Tiers(true, true, false)).Sell[0]);
        Assert.Equal(0, FootprintAnalysis.Imbalance(f, Tiers(false, false, false)).Sell[0]);
    }

    [Fact]
    public void Imbalance_With_Zeros_On_The_Other_Side_Counts_As_Infinite_Ratio()
    {
        // sell(10)=5 vs buy(11)=0 → sprzedażowy; sell(11)=0 vs buy(12)=7 → kupnowy; sell 0 i buy 0 → nic
        var f = Bar((10, 0, 5), (11, 0, 0), (12, 7, 0), (13, 0, 0), (14, 0, 0));
        var (s, b) = FootprintAnalysis.Imbalance(f, Tiers());
        Assert.Equal(1, s[0]); Assert.Equal(1, b[2]);
        Assert.Equal(0, s[3]); Assert.Equal(0, b[4]);
        // wyższy próg też łapie nieskończony stosunek: wygrywa najwyższy
        Assert.Equal(3, FootprintAnalysis.Imbalance(f, Tiers(true, true, true)).Sell[0]);
    }

    [Fact]
    public void SkipZero_And_FilteredValue_Skip_Pairs()
    {
        var f = Bar((10, 0, 5), (11, 0, 0));
        var skip = new FootprintSettings { SkipZero = true };
        Assert.Equal(0, FootprintAnalysis.Imbalance(f, skip).Sell[0]);
        var filt = new FootprintSettings { FilteredValue = 10 };
        Assert.Equal(0, FootprintAnalysis.Imbalance(Bar((10, 0, 9), (11, 1, 0)), filt).Sell[0]);    // obie < 10 → pominięta
        Assert.Equal(1, FootprintAnalysis.Imbalance(Bar((10, 0, 12), (11, 1, 0)), filt).Sell[0]);   // jedna ≥ 10 → liczona
    }

    [Fact]
    public void Pair_Is_Skipped_When_Levels_Are_Not_Adjacent()
    {
        var f = Bar((10, 0, 30), (12, 10, 0));   // dziura (11 bez transakcji)
        Assert.All(FootprintAnalysis.Imbalance(f, Tiers()).Sell, t => Assert.Equal(0, t));
    }

    [Fact]
    public void Imbalance_Respects_Custom_Step_Adjacency()
    {
        var f = new FootprintBar { Step = 4, Levels = [new FpLevel { Idx = 400, Sell = 30, Volume = 30 }, new FpLevel { Idx = 404, Buy = 10, Volume = 10 }] };
        Assert.Equal(1, FootprintAnalysis.Imbalance(f, Tiers()).Sell[0]);
    }

    // ───────────────────────── stacked ─────────────────────────
    private static (Candle[] c, FootprintBar?[] fps, FpAnalysis?[] an) Series(FootprintSettings s, (double lo, double hi, FootprintBar f)[] bars)
    {
        var c = bars.Select((b, i) => new Candle { Time = i * 60, Open = b.lo, High = b.hi, Low = b.lo, Close = b.hi }).ToArray();
        var fps = bars.Select(b => (FootprintBar?)b.f).ToArray();
        return (c, fps, fps.Select(f => (FpAnalysis?)FootprintAnalysis.Analyze(f!, s)).ToArray());
    }

    [Fact]
    public void Stacked_Buy_Zone_Needs_Three_Consecutive_Levels_And_Lives_Until_A_Later_Candle_Crosses_It()
    {
        var s = new FootprintSettings();
        // świeca 0: poziomy 100..104; kupnowe imbalance na 102,103,104 (buy 40 vs sell niżej 2)
        var f0 = Bar((100, 5, 5), (101, 5, 2), (102, 40, 2), (103, 40, 2), (104, 40, 2));
        var f1 = Bar((105, 1, 1));   // świeca 1: nad strefą
        var f2 = Bar((106, 1, 1));   // nad strefą
        var f3 = Bar((103, 1, 1));   // zakres wchodzi w strefę → przecina
        var (c, fps, an) = Series(s, [(25.0, 26.25, f0), (26.5, 26.75, f1), (26.5, 26.75, f2), (25.75, 26.5, f3)]);
        var zones = FootprintAnalysis.StackedZones(c, 0, fps, an, s, 0.25);
        var z = Assert.Single(zones);
        Assert.True(z.Buy); Assert.Equal(0, z.Candle);
        Assert.Equal(25.5 - 0.125, z.PriceLow, 6); Assert.Equal(26.0 + 0.125, z.PriceHigh, 6);   // poziomy 102..104 → ceny 25.5..26.0, komórki ± pół ticka
        Assert.Equal(3, z.EndCandle);   // świeca 3 (Low 25.75 ≤ 26.125) przecina; świece 1 i 2 (Low 26.5) nie
    }

    [Fact]
    public void Stacked_Zone_Stays_Alive_When_Nothing_Crosses_It_And_Two_Levels_Are_Not_Enough()
    {
        var s = new FootprintSettings();
        var f0 = Bar((100, 5, 5), (101, 5, 2), (102, 40, 2), (103, 40, 2));      // tylko 2 kolejne poziomy (102,103) + 101? 101: buy 5 vs sell(100)=5 → brak
        var (c, fps, an) = Series(s, [(25.0, 25.75, f0), (27.0, 27.5, Bar((108, 1, 1)))]);
        Assert.Empty(FootprintAnalysis.StackedZones(c, 0, fps, an, s, 0.25));

        var f1 = Bar((100, 5, 5), (101, 40, 2), (102, 40, 2), (103, 40, 2));
        var (c2, fps2, an2) = Series(s, [(25.0, 25.75, f1), (27.0, 27.5, Bar((108, 1, 1)))]);
        var z = Assert.Single(FootprintAnalysis.StackedZones(c2, 0, fps2, an2, s, 0.25));
        Assert.True(z.Alive);
    }

    [Fact]
    public void Stacked_Count_Is_Configurable_And_Sell_Runs_Are_Found()
    {
        var s = new FootprintSettings { StackedCount = 2 };
        var f = Bar((100, 2, 40), (101, 2, 40), (102, 2, 5), (103, 3, 1));   // sprzedażowe na 100 i 101 (vs buy 2 wyżej)
        var (c, fps, an) = Series(s, [(25.0, 25.75, f)]);
        var z = Assert.Single(FootprintAnalysis.StackedZones(c, 0, fps, an, s, 0.25));
        Assert.False(z.Buy);
    }
}
