using System.Text.Json;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;
using VdReplay.Core.Stats;
using VdReplay.Core.Trading;

namespace VdReplay.Core.Tests;

/// <summary>e7g: statystyki dashboardu i śledzenie aktywności — przykłady policzone ręcznie.</summary>
public class E7gStatsTests
{
    private static long Us(int y, int mo, int d, int h, int mi, int s = 0) => new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1000;

    private static int _n;
    /// <summary>Trade z wynikiem R (ryzyko 10 pkt, $ = R × 100), wejście w poniedziałek 6.07.2026 o 10:00 NY + <paramref name="k"/> godzin.</summary>
    private static StatTrade T(double? r, int side = 1, int k = 0, double? pnl = null, double? mfe = null, long? entry = null, long durSec = 600)
    {
        var e = entry ?? Us(2026, 7, 6, 14, 0) + k * 3_600_000_000L;
        return new StatTrade("t" + Interlocked.Increment(ref _n), "NQ", side, e, e + durSec * 1_000_000L, pnl ?? (r ?? 0) * 100, r, 100, 10, mfe);
    }

    [Fact]
    public void Breakeven_Threshold_Splits_Wins_Losses_And_Be()
    {
        var tr = new[] { T(1), T(0.05), T(0), T(-0.08), T(-1), T(null, pnl: 50), T(null, pnl: 0) };
        var s0 = TradeStats.Of(tr, 0);
        Assert.Equal((3, 2, 2), (s0.Wins, s0.Losses, s0.Breakeven));   // 1, 0.05, +50 $ / −0.08, −1 / 0 R, 0 $
        var s1 = TradeStats.Of(tr, 0.1);
        Assert.Equal((2, 1, 4), (s1.Wins, s1.Losses, s1.Breakeven));   // 1 R i +50 $ / −1 R / 0.05, 0, −0.08, 0 $
        Assert.Equal(2.0 / 7, s1.WinRate, 9);
    }

    [Fact]
    public void Win_Rate_By_Side_Net_Pf_And_Expectancy()
    {
        var s = TradeStats.Of([T(2), T(-1), T(1, side: -1), T(-1, side: -1), T(-1, side: -1)]);
        Assert.Equal(0.5, s.WinRateLong!.Value, 9);
        Assert.Equal(1.0 / 3, s.WinRateShort!.Value, 9);
        Assert.Equal(0, s.NetR, 9);
        Assert.Equal(0, s.NetUsd, 9);
        Assert.Equal(1.0, s.ProfitFactor!.Value, 9);           // 300 $ / 300 $
        Assert.Equal(0, s.ExpectancyR!.Value, 9);
        Assert.Equal(1.5, s.AvgWinR!.Value, 9);
        Assert.Equal(-1, s.AvgLossR!.Value, 9);
        Assert.Equal(2, s.BestR!.R);
        Assert.Equal(1.5, s.AvgRR!.Value, 9);
        Assert.Equal(2, s.MaxRR!.Value, 9);
        Assert.Null(TradeStats.Of([]).ProfitFactor);
        Assert.True(double.IsPositiveInfinity(TradeStats.Of([T(1)]).ProfitFactor!.Value));
    }

    [Fact]
    public void Streaks_Max_And_Average_Be_Breaks_A_Run()
    {
        // W W L W W W L L BE W → serie W: 2, 3, 1 (max 3, śr. 2); serie L: 1, 2 (max 2, śr. 1,5)
        double[] r = [1, 1, -1, 1, 1, 1, -1, -1, 0, 1];
        var s = TradeStats.Of(r.Select((x, i) => T(x, k: i)));
        Assert.Equal(3, s.MaxWinStreak);
        Assert.Equal(2, s.MaxLossStreak);
        Assert.Equal(2, s.AvgWinStreak!.Value, 9);
        Assert.Equal(1.5, s.AvgLossStreak!.Value, 9);
    }

    [Fact]
    public void Max_Drawdown_In_R_And_Dollars()
    {
        // narastająco: 1, 3, 2, 0, 1 → szczyt 3, dołek 0 → DD 3 R; $ = R × 100 poza ostatnim (−50 $ przy +1 R)
        var s = TradeStats.Of([T(1, k: 0), T(2, k: 1), T(-1, k: 2), T(-2, k: 3), T(1, k: 4, pnl: -50)]);
        Assert.Equal(3, s.MaxDrawdownR, 9);
        Assert.Equal(350, s.MaxDrawdownUsd, 9);   // 300 → −50
    }

    [Fact]
    public void Sharpe_And_Sortino_On_Known_Daily_Series()
    {
        // dni: +1, −1, +2 → średnia 2/3, odch. próbkowe √(42/18), odch. w dół √(1/3)
        var (sh, so) = TradeStats.SharpeSortino([1, -1, 2]);
        Assert.Equal(2.0 / 3 / Math.Sqrt(42.0 / 18), sh!.Value, 9);
        Assert.Equal(2.0 / 3 / Math.Sqrt(1.0 / 3), so!.Value, 9);
        Assert.Equal((null, null), TradeStats.SharpeSortino([1]));
        Assert.Null(TradeStats.SharpeSortino([1, 2]).Sortino);   // brak dni ujemnych

        // dzienne sumy z trade'ów: dwa trade'y w poniedziałek (+1, −2 = −1), wtorek +1 → [−1, +1]
        var mon = Us(2026, 7, 6, 14, 0); var tue = Us(2026, 7, 7, 14, 0);
        var s = TradeStats.Of([T(1, entry: mon), T(-2, entry: mon + 3_600_000_000L), T(1, entry: tue)]);
        Assert.Equal([-1.0, 1.0], s.DailyR);
        Assert.Equal(0, s.Sharpe!.Value, 9);
    }

    [Fact]
    public void Mfe_From_Synthetic_Ticks_Long_And_Short()
    {
        long t0 = Us(2026, 7, 6, 14, 0);
        long S(int s) => t0 + s * 1_000_000L;
        var td = new TickDay([S(-5), S(0), S(10), S(20), S(30), S(40)], [130, 99, 101.5, 100.5, 97, 105], [1, 1, 1, 1, 1, 1], [0, 0, 0, 0, 0, 0], 6);
        Assert.Equal(1.5, MfeCalc.Points(td, S(0), S(30), 1, 100)!.Value, 9);    // tick sprzed wejścia (130) i po wyjściu (105) się nie liczą
        Assert.Equal(3, MfeCalc.Points(td, S(0), S(30), -1, 100)!.Value, 9);     // short: najniżej 97
        Assert.Equal(0, MfeCalc.Points(td, S(0), S(0), 1, 100)!.Value, 9);       // tylko 99 — nigdy na plusie
        Assert.Null(MfeCalc.Points(td, S(50), S(60), 1, 100));
        Assert.Equal(3, MfeCalc.CountTicks(td, S(0), S(30)));
        var viaDays = MfeCalc.Points(d => d == "2026-07-06" ? td : null, S(0), S(30), 1, 100);
        Assert.Equal(1.5, viaDays!.Value, 9);

        // MFE w R (ryzyko 10 pkt) i „could have been”: strata z MFE 6 pkt (0,6 R) i strata z MFE 12 pkt (1,2 R)
        var s = TradeStats.Of([T(-1, mfe: 6), T(-1, mfe: 12), T(2, mfe: 25), T(-1, mfe: 2)]);
        Assert.Equal(2, s.CouldHaveBeen);
        Assert.Equal(1, s.LostAfter1R);
        Assert.Equal((0.6 + 1.2 + 2.5 + 0.2) / 4, s.IdealAvgRR!.Value, 9);
        Assert.Equal(2.5, s.IdealMaxRR!.Value, 9);
    }

    [Fact]
    public void Mfe_File_Round_Trip_And_Fill()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-e7g-mfe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            long t0 = Us(2026, 7, 6, 14, 0);
            var td = new TickDay([t0, t0 + 1_000_000L], [100, 104], [1, 1], [0, 0], 2);
            var tr = new List<StatTrade> { new("a", "NQ", 1, t0, t0 + 2_000_000L, 0, 0, 100, 10), new("b", "ES", 1, t0, t0 + 1, 0, 0, 100, 10) };
            var calls = 0;
            Assert.Equal(1, MfeCalc.Fill(dir, tr, (sym, day) => { calls++; return sym == "NQ" ? td : null; }));
            Assert.Equal(4, MfeCalc.Load(dir)["a"], 9);
            Assert.Equal(0, MfeCalc.Fill(dir, tr.Take(1).ToList(), (_, _) => throw new InvalidOperationException("liczone raz")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Hour_Buckets_Follow_New_York_Dst()
    {
        // 9 marca 2026 (po zmianie czasu w USA 8.03): 13:30 UTC = 9:30 EDT; 6 marca (przed): 14:29 UTC = 9:29 EST, 14:30 UTC = 9:30 EST
        Assert.Equal("9:30", TradeStats.HourName(Us(2026, 3, 9, 13, 30)));
        Assert.Equal(TradeStats.OtherHours, TradeStats.HourName(Us(2026, 3, 6, 14, 29)));
        Assert.Equal("9:30", TradeStats.HourName(Us(2026, 3, 6, 14, 30)));
        Assert.Equal("15:30", TradeStats.HourName(Us(2026, 3, 6, 20, 59)));
        Assert.Equal(TradeStats.OtherHours, TradeStats.HourName(Us(2026, 3, 6, 21, 0)));   // 16:00 EST
        Assert.Equal(13, TradeStats.HourNames.Length);
    }

    [Fact]
    public void Market_Session_And_Weekday_And_Month_Buckets()
    {
        var def = VdReplay.Core.Charting.ChartOptions.DefaultSessions();
        Assert.Equal("Asia", TradeStats.SessionOf(Us(2026, 7, 6, 3, 0), def));        // 05:00 PL
        Assert.Equal("London", TradeStats.SessionOf(Us(2026, 7, 6, 7, 0), def));      // 09:00 PL
        Assert.Equal("New York", TradeStats.SessionOf(Us(2026, 7, 6, 14, 0), def));   // 10:00 NY
        Assert.Equal("Off-session", TradeStats.SessionOf(Us(2026, 7, 6, 20, 30), def)); // 16:30 NY
        var s = TradeStats.Of([T(1, entry: Us(2026, 7, 6, 14, 0)), T(-1, entry: Us(2026, 7, 7, 14, 0)), T(1, entry: Us(2026, 7, 5, 23, 0))]);   // niedziela 19:00 NY = poniedziałek CME
        Assert.Equal(2, s.ByWeekday[0].Trades);
        Assert.Equal(1, s.ByWeekday[1].Trades);
        Assert.Equal(3, s.ByMonth[6].Trades);
        Assert.Equal(1, s.BySession.Single(b => b.Name == "Asia").Trades);
        Assert.Equal(2, s.BySide[0].Wins);
    }

    [Fact]
    public void Calendar_And_Equity_Aggregation()
    {
        var mon = Us(2026, 7, 6, 14, 0); var tue = Us(2026, 7, 7, 14, 0);
        var s = TradeStats.Of([T(1, entry: mon), T(-2, entry: mon + 1_800_000_000L), T(3, entry: tue)]);
        var c = s.Calendar[new DateOnly(2026, 7, 6)];
        Assert.Equal((-1.0, -100.0, 2, 1), (c.R, c.Usd, c.Trades, c.Wins));
        Assert.Equal(4, s.Equity(EquityStep.All).Count);           // start + 3 trade'y
        var day = s.Equity(EquityStep.Day);
        Assert.Equal(3, day.Count);                                 // start + pon + wt
        Assert.Equal(-1, day[1].R, 9);
        Assert.Equal(2, day[2].R, 9);
        Assert.Equal(3, s.Equity(EquityStep.Hour).Count);          // wyjścia 14:10 i 14:40 UTC w tej samej pełnej godzinie
        Assert.Equal(4, s.Equity(EquityStep.Min15).Count);         // … ale w różnych kwadransach
        Assert.Equal(-1, s.Equity(EquityStep.Hour)[1].R, 9);
        Assert.Single(s.TradesOn(new DateOnly(2026, 7, 7)));
    }

    [Fact]
    public void Partial_Closes_Are_One_Trade()
    {
        var e = new TradesExport
        {
            Format = SimStore.TradesFormat,
            Trades =
            [
                new TradeRow { Id = "c1", TradeId = "t1", Symbol = "MNQ", Underlying = "NQ", Side = "long", Entry = 100, InitialSl = 90, Pnl = 50, R = 0.5, EntryUs = 10, ExitUs = 20 },
                new TradeRow { Id = "c2", TradeId = "t1", Symbol = "MNQ", Underlying = "NQ", Side = "long", Entry = 100, InitialSl = 90, Pnl = 100, R = 1, EntryUs = 10, ExitUs = 40 },
                new TradeRow { Id = "c3", TradeId = "t2", Symbol = "ES", Underlying = "", Side = "short", Entry = 50, Pnl = -20, R = null, EntryUs = 30, ExitUs = 35 },
            ],
        };
        var l = StatTrade.FromExport(e, new Dictionary<string, double> { ["t1"] = 15 });
        Assert.Equal(2, l.Count);
        var t1 = l.Single(t => t.Id == "t1");
        Assert.Equal((150.0, 1.5, 40L, 10.0, 1.5), (t1.Pnl, t1.R!.Value, t1.ExitUs, t1.Risk!.Value, t1.MfeR!.Value));
        var t2 = l.Single(t => t.Id == "t2");
        Assert.Equal(("ES", -1), (t2.Symbol, t2.Side));
        Assert.Null(t2.Risk);
        Assert.Equal("t2", l[0].Id);   // po czasie wyjścia
    }

    [Fact]
    public void Market_Hours_Count_Open_Time_Only()
    {
        // piątek 3.07.2026 16:00 NY (20:00 UTC) → niedziela 5.07 19:00 NY (23:00 UTC): 1 h w piątek + 1 h w niedzielę
        Assert.Equal(7200, MarketHours.OpenSeconds(Us(2026, 7, 3, 20, 0), Us(2026, 7, 5, 23, 0)), 6);
        // poniedziałek 16:30 → 18:30 NY: przerwa 17–18 → 1 h
        Assert.Equal(3600, MarketHours.OpenSeconds(Us(2026, 7, 6, 20, 30), Us(2026, 7, 6, 22, 30)), 6);
        var days = new HashSet<long>();
        MarketHours.AddOpenDays(Us(2026, 7, 3, 20, 0), Us(2026, 7, 5, 23, 0), days);
        Assert.Equal([new DateOnly(2026, 7, 3), new DateOnly(2026, 7, 6)], days.Order().Select(MarketHours.DateOf));
    }

    [Fact]
    public void Covered_Range_Counts_Rewound_Market_Once()
    {
        var a = new SessionActivity();
        var h = 3_600_000_000L; var t0 = Us(2026, 7, 6, 14, 0);
        Assert.Equal([(t0, t0 + 2 * h)], a.AddCovered(t0, t0 + 2 * h));
        Assert.Empty(a.AddCovered(t0 + h, t0 + 2 * h));                         // cofnięcie i ponowne przejście
        Assert.Equal([(t0 + 2 * h, t0 + 3 * h)], a.AddCovered(t0 + h, t0 + 3 * h));
        Assert.Equal([(t0 + 4 * h, t0 + 5 * h)], a.AddCovered(t0 + 4 * h, t0 + 5 * h));
        Assert.Equal([(t0 + 3 * h, t0 + 4 * h), (t0 + 5 * h, t0 + 6 * h)], a.AddCovered(t0, t0 + 6 * h));
        Assert.Single(a.Covered);
        Assert.Equal(6 * 3600, a.MarketSec, 6);   // 10:00–16:00 NY, całość w godzinach otwarcia
    }

    [Fact]
    public void Active_Time_Skips_Breaks_Longer_Than_Five_Minutes()
    {
        var c = new ActiveTimeCounter();
        double total = 0;
        foreach (var t in new double[] { 0, 100, 500, 600, 900 }) total += c.Event(t);   // 100 + 0 (przerwa 400 s) + 100 + 300
        Assert.Equal(500, total, 9);
        c.Break();
        Assert.Equal(0, c.Event(950));
        Assert.Equal(10, c.Event(960));
        var a = new SessionActivity();
        a.AddActive(new DateTime(2026, 12, 9, 23, 59, 0), 30);
        a.AddActive(new DateTime(2026, 12, 10, 0, 1, 0), 60);
        Assert.Equal(90, a.ActiveSec, 9);
        Assert.Equal(2, a.Days.Count);
    }

    [Fact]
    public void Streak_Counts_Consecutive_Calendar_Days()
    {
        var today = new DateOnly(2026, 12, 10);
        Assert.Equal(3, Streak.Of([today, today.AddDays(-1), today.AddDays(-2), today.AddDays(-4)], today));
        Assert.Equal(2, Streak.Of([today.AddDays(-1), today.AddDays(-2)], today));   // dziś jeszcze nic — passa od wczoraj
        Assert.Equal(0, Streak.Of([today.AddDays(-2)], today));
    }

    [Fact]
    public void Frequency_Per_Day_Week_Hour_And_Days_Without_Trade()
    {
        var s = TradeStats.Of([T(1, entry: Us(2026, 7, 6, 14, 0)), T(1, entry: Us(2026, 7, 6, 15, 0)), T(1, entry: Us(2026, 7, 7, 14, 0))]);
        var f = s.FrequencyOf(4, 2);
        Assert.Equal(0.75, f.PerMarketDay!.Value, 9);
        Assert.Equal(3.75, f.PerWeek!.Value, 9);
        Assert.Equal(1.5, f.PerBacktestHour!.Value, 9);
        Assert.Equal(0.5, f.DaysWithoutTrade!.Value, 9);
        Assert.Null(s.FrequencyOf(0, null).PerMarketDay);
    }

    [Fact]
    public void Old_Session_Without_Activity_Loads_And_Is_Estimated()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vdr-e7g-sess-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new SessionStore(dir);
            var s = store.Create("old", "NQ", Us(2026, 7, 6, 13, 30), VdReplay.Core.Charting.ChartInterval.M5, VdReplay.Core.Charting.SessionMode.Eth);
            s.CursorUs = Us(2026, 7, 6, 15, 30); store.Save(s);
            var json = File.ReadAllText(Path.Combine(store.Root, s.Id, "session.json"));
            Assert.Contains("\"Activity\": null", json);
            var old = store.Load(s.Id)!;
            var v = ActivityView.Of(old);
            Assert.True(v.Estimated);
            Assert.Null(v.BacktestSec);
            Assert.Equal(7200, v.MarketSec, 6);
            Assert.Equal(1, v.MarketDays);

            old.Activity = new SessionActivity();
            old.Activity.AddCovered(Us(2026, 7, 6, 13, 30), Us(2026, 7, 6, 14, 30));
            old.Activity.AddTicks("NQ", 1234);
            old.Activity.AddActive(DateTime.Now, 60);
            store.Save(old);
            var back = store.Load(s.Id)!;
            var v2 = ActivityView.Of(back);
            Assert.False(v2.Estimated);
            Assert.Equal((60.0, 3600.0, 1234L), (v2.BacktestSec!.Value, v2.MarketSec, back.Activity!.TotalTicks));

            var lib = new SessionLibrary(dir);
            var all = lib.Load();
            Assert.Single(all);
            Assert.Same(all[0], lib.Load()[0]);   // cache: bez zmian plików ten sam obiekt
            var p = ProfileStats.Of(all, DateTime.Now);
            Assert.Equal(1, p.Streak);
            Assert.Equal(60, p.BacktestSec!.Value, 6);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Old_Session_Opened_After_E7g_Is_Seeded_As_Estimate()
    {
        var a = SessionActivity.SeedFrom(Us(2026, 7, 6, 13, 30), Us(2026, 7, 6, 15, 30));
        var v = ActivityView.Of(new SessionInfo { Id = "x", StartUs = Us(2026, 7, 6, 13, 30), CursorUs = Us(2026, 7, 6, 16, 30), Activity = a });
        Assert.True(v.Estimated);
        Assert.Equal(7200, v.MarketSec, 6);   // zasiew do kursora z chwili otwarcia, dalej już śledzone
        Assert.Equal(0, v.BacktestSec!.Value, 9);
    }

    [Fact]
    public void Session_Json_Stays_Readable_With_New_Fields()
    {
        var j = JsonSerializer.Serialize(new SessionInfo { Id = "x", Tags = ["ib", "nq"], Activity = new SessionActivity() });
        var s = JsonSerializer.Deserialize<SessionInfo>(j)!;
        Assert.Equal(["ib", "nq"], s.Tags);
        Assert.NotNull(s.Activity);
    }
}

public class E7gCsvTests
{
    [Fact]
    public void Csv_Has_Header_And_Quotes_Notes()
    {
        var e = new TradesExport { Trades = [new TradeRow { Id = "c1", TradeId = "t1", Symbol = "MNQ", Side = "long", Qty = 2, Entry = 100.25, Exit = 101, Pnl = 3, R = 0.5, Note = "ok, \"good\"" }] };
        var lines = TradesCsv.Of(e).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("id,tradeId,symbol", lines[0]);
        Assert.StartsWith("c1,t1,MNQ,,long,2,100.25,101,,,,", lines[1]);
        Assert.EndsWith(",\"ok, \"\"good\"\"\"", lines[1]);
    }
}
