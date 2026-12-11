using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class VolumeProfileTests
{
    private static FootprintBar Bar(params (int idx, int buy, int sell)[] lv) => new()
    {
        Levels = lv.Select(l => new FpLevel { Idx = l.idx, Buy = l.buy, Sell = l.sell, Volume = l.buy + l.sell, Trades = 1 }).ToArray(),
    };

    [Fact]
    public void Poc_Tie_Goes_To_Lower_Level_And_ValueArea_Adds_Larger_Neighbour_One_At_A_Time()
    {
        var pd = VolumeProfile.Build(Bar((100, 3, 2), (101, 5, 5), (102, 4, 6), (103, 2, 1), (104, 1, 0)), VaField.Volume, 1, 70);
        Assert.Equal(1, pd.Poc);                       // 10 i 10 — remis → niższy
        Assert.Equal((0, 2), (pd.Val, pd.Vah));        // 10 → +10 (góra) → +5 (dół) = 25 ≥ 20,3
    }

    [Fact]
    public void Delta_Profile_Uses_Absolute_Value_For_Poc_And_Area_Base()
    {
        var pd = VolumeProfile.Build(Bar((100, 1, 9), (101, 5, 4), (102, 7, 0)), VaField.Delta, 1, 70);
        Assert.Equal(0, pd.Poc);                       // |−8| największe
        Assert.Equal(-8, pd.Value[0]); Assert.Equal(1, pd.Value[1]); Assert.Equal(7, pd.Value[2]);
        Assert.Equal(0, pd.Val); Assert.Equal(2, pd.Vah);   // cel 0,7·16 = 11,2: 8, brak dołu → +1 (9) → +7 (16)
    }

    [Fact]
    public void Full_Percent_Covers_Whole_Profile_And_Step_Groups_Levels()
    {
        var b = Bar((400, 1, 1), (401, 1, 1), (402, 1, 1), (403, 1, 1), (404, 5, 5));
        var pd = VolumeProfile.Build(b, VaField.Volume, 4, 100);
        Assert.Equal(2, pd.Count); Assert.Equal(4, pd.Step);
        Assert.Equal((0, 1), (pd.Val, pd.Vah));
        Assert.Equal(1, pd.Poc);
        Assert.Equal(b.Levels.Sum(l => l.Volume), (int)pd.Value.Sum());
    }
}

public class VaPeriodsTests
{
    private static long Sec(int y, int mo, int d, int h, int mi = 0) => (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    [Fact]
    public void Hours_Use_Epoch_Multiples_In_Utc()
    {
        Assert.Equal(Sec(2026, 5, 12, 8), VaPeriods.Start(Sec(2026, 5, 12, 11, 59), VaUnit.Hours, 4));
        Assert.Equal(Sec(2026, 5, 12, 12), VaPeriods.Next(VaPeriods.Start(Sec(2026, 5, 12, 11, 59), VaUnit.Hours, 4), VaUnit.Hours, 4));
        Assert.Equal(Sec(2026, 5, 12, 11, 15), VaPeriods.Start(Sec(2026, 5, 12, 11, 29), VaUnit.Minutes, 15));
    }

    [Fact]
    public void Trading_Day_Starts_At_1800_New_York_And_Week_On_Sunday_Evening()
    {
        // maj = czas letni (UTC−4): 18:00 NY = 22:00 UTC
        Assert.Equal(Sec(2026, 5, 11, 22), VaPeriods.Start(Sec(2026, 5, 12, 15), VaUnit.Days, 1));
        Assert.Equal(Sec(2026, 5, 12, 22), VaPeriods.Next(Sec(2026, 5, 11, 22), VaUnit.Days, 1));
        Assert.Equal(Sec(2026, 5, 10, 22), VaPeriods.Start(Sec(2026, 5, 12, 15), VaUnit.Weeks, 1));
        Assert.Equal(Sec(2026, 5, 17, 22), VaPeriods.Next(Sec(2026, 5, 10, 22), VaUnit.Weeks, 1));
        Assert.Equal(Sec(2026, 4, 30, 22), VaPeriods.Start(Sec(2026, 5, 12, 15), VaUnit.Months, 1));
    }

    [Fact]
    public void Winter_Offset_Is_Respected()
    {
        // styczeń: UTC−5, 18:00 NY = 23:00 UTC
        Assert.Equal(Sec(2026, 1, 13, 23), VaPeriods.Start(Sec(2026, 1, 14, 15), VaUnit.Days, 1));
    }

    [Fact]
    public void Side_Profile_Ranges_Follow_The_List()
    {
        var r = Sec(2026, 5, 12, 15);
        Assert.Equal((r - 900, r), VaPeriods.Range(VaPeriod.Min15, r, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 11, 22), r), VaPeriods.Range(VaPeriod.Today, r, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 10, 22), r), VaPeriods.Range(VaPeriod.CurrentWeek, r, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 3, 22), Sec(2026, 5, 10, 22)), VaPeriods.Range(VaPeriod.PreviousWeek, r, 0, 0, 0));
        Assert.Equal((100, 200), VaPeriods.Range(VaPeriod.VisibleRange, r, 5, 100, 200));
    }

    [Fact]
    public void Yesterday_On_Monday_Is_Friday()
    {
        var mon = Sec(2026, 5, 11, 15);          // poniedziałek 11:00 NY
        var (f, t) = VaPeriods.Range(VaPeriod.Yesterday, mon, 0, 0, 0);
        Assert.Equal(Sec(2026, 5, 7, 22), f);    // piątkowy dzień handlowy zaczyna się w czwartek 18:00 NY
        Assert.Equal(Sec(2026, 5, 8, 22), t);
    }
}

public class SideProfileReferenceTests
{
    private static long Sec(int y, int mo, int d, int h, int mi = 0) => (long)(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc) - MarketTime.Epoch).TotalSeconds;

    [Fact]
    public void Scrolling_Or_Zooming_Does_Not_Change_Any_Period_Except_Visible_Range()
    {
        var last = Sec(2026, 5, 12, 15, 5);
        long start = Sec(2026, 4, 1, 0);
        var views = new[] { (Sec(2026, 5, 12, 14), last), (Sec(2026, 5, 12, 9), Sec(2026, 5, 12, 12)), (Sec(2026, 5, 5, 3), Sec(2026, 5, 6, 3)) };
        foreach (var p in Enum.GetValues<VaPeriod>().Where(x => x != VaPeriod.VisibleRange))
        {
            var r0 = VaPeriods.Range(p, VaPeriods.Reference(last, null), start, views[0].Item1, views[0].Item2);
            foreach (var (vf, vt) in views) Assert.Equal(r0, VaPeriods.Range(p, VaPeriods.Reference(last, null), start, vf, vt));
        }
        Assert.NotEqual(VaPeriods.Range(VaPeriod.VisibleRange, last, start, views[0].Item1, views[0].Item2), VaPeriods.Range(VaPeriod.VisibleRange, last, start, views[1].Item1, views[1].Item2));
        Assert.Equal((views[1].Item1, views[1].Item2), VaPeriods.Range(VaPeriod.VisibleRange, last, start, views[1].Item1, views[1].Item2));
    }

    [Fact]
    public void Reference_Is_Last_Candle_End_And_In_Replay_Never_Past_Cursor_Minute()
    {
        var lastEnd = Sec(2026, 5, 12, 15, 5);                                   // świeca 5m kończąca się 15:05
        Assert.Equal(lastEnd, VaPeriods.Reference(lastEnd, null));
        Assert.Equal(Sec(2026, 5, 12, 15, 2), VaPeriods.Reference(lastEnd, Sec(2026, 5, 12, 15, 1)));   // kursor w minucie 15:01 → koniec 15:02
        Assert.Equal(lastEnd, VaPeriods.Reference(lastEnd, Sec(2026, 5, 12, 15, 4)));
        // 15 minutes w replayu = 15 min przed końcem minuty kursora, nie przed końcem wolnej świecy
        var r = VaPeriods.Reference(lastEnd, Sec(2026, 5, 12, 15, 1));
        Assert.Equal((r - 900, r), VaPeriods.Range(VaPeriod.Min15, r, 0, 0, 0));
    }

    [Fact]
    public void Today_And_Yesterday_Follow_The_1800_New_York_Trading_Day_Around_The_Boundary()
    {
        // maj: 18:00 NY = 22:00 UTC. Przed granicą (21:30 UTC wtorek) „Today” to dzień zaczęty pon 22:00 UTC; po granicy (22:30) — dzień zaczęty wt 22:00 UTC
        var before = Sec(2026, 5, 12, 21, 30); var after = Sec(2026, 5, 12, 22, 30);
        Assert.Equal((Sec(2026, 5, 11, 22), before), VaPeriods.Range(VaPeriod.Today, before, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 12, 22), after), VaPeriods.Range(VaPeriod.Today, after, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 10, 22), Sec(2026, 5, 11, 22)), VaPeriods.Range(VaPeriod.Yesterday, before, 0, 0, 0));
        Assert.Equal((Sec(2026, 5, 11, 22), Sec(2026, 5, 12, 22)), VaPeriods.Range(VaPeriod.Yesterday, after, 0, 0, 0));
        // koniec dnia dokładnie na granicy świecy 18:00 NY należy jeszcze do ostatniego dnia (refSec − 1)
        Assert.Equal((Sec(2026, 5, 11, 22), Sec(2026, 5, 12, 22)), VaPeriods.Range(VaPeriod.Today, Sec(2026, 5, 12, 22), 0, 0, 0));
    }

    [Fact]
    public void Full_Chart_Range_Runs_From_First_Candle_To_Reference()
    {
        var last = Sec(2026, 5, 12, 15, 5);
        Assert.Equal((Sec(2026, 4, 1, 0), last), VaPeriods.Range(VaPeriod.FullChartRange, last, Sec(2026, 4, 1, 0), Sec(2026, 5, 12, 14), last));
    }
}

public class FeedRangeTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static (FootprintStore store, TickDay d1, TickDay d2) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 11, maxGapMs: 4000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 10, 0), 12, d1.Price[d1.Count - 1], maxGapMs: 4000);
        var days = new Dictionary<string, TickDay> { ["2026-05-12"] = d1, ["2026-05-13"] = d2 };
        return (new FootprintStore(Nq, days.Keys, k => days[k]), d1, d2);
    }

    private static FootprintBar? Blocking(FootprintFeed f, long from, long to, ReplayEngine? e)
    {
        for (var i = 0; i < 400; i++) { var r = f.Range(from, to, e, out var p); if (!p) return r; Thread.Sleep(10); }
        throw new InvalidOperationException("dzień się nie policzył");
    }

    private static (long vol, long buy, long sell, int n) Brute(long fromSec, long toSec, long maxUs, params TickDay[] days)
    {
        long v = 0, b = 0, s = 0; var n = 0;
        foreach (var d in days)
            for (var i = 0; i < d.Count; i++)
            {
                var m = d.TimeUs[i] / 1_000_000L / 60 * 60;
                if (m < fromSec || m >= toSec || d.TimeUs[i] > maxUs) continue;
                v += d.Volume[i]; n++;
                if (d.Aggressor[i] == TickDay.AggrBuy) b += d.Volume[i]; else if (d.Aggressor[i] == TickDay.AggrSell) s += d.Volume[i];
            }
        return (v, b, s, n);
    }

    [Fact]
    public void Range_Without_Engine_Equals_Brute_Force_Over_Midnight()
    {
        var (store, d1, d2) = Setup();
        using var feed = new FootprintFeed(Nq, store);
        long from = Syn.Us(2026, 5, 12, 22, 30) / 1_000_000, to = Syn.Us(2026, 5, 13, 1, 15) / 1_000_000;
        var bar = Blocking(feed, from, to, null)!;
        var (v, b, s, n) = Brute(from, to, long.MaxValue, d1, d2);
        Assert.Equal((v, b, s, n), (bar.Volume, bar.Buy, bar.Sell, bar.Trades));
        Assert.Equal(bar.Volume, bar.Levels.Sum(l => l.Volume));
        Assert.Null(Blocking(feed, Syn.Us(2026, 5, 15, 1, 0) / 1_000_000, Syn.Us(2026, 5, 15, 2, 0) / 1_000_000, null));   // brak dnia
    }

    [Fact]
    public void Replay_Range_Never_Sees_Ticks_After_T_Even_When_Window_Extends_Past_It()
    {
        var (store, d1, d2) = Setup();
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        using var feed = new FootprintFeed(Nq, store);
        foreach (var t in new[] { Syn.Us(2026, 5, 12, 14, 3, 17, 250), Syn.Us(2026, 5, 12, 23, 58, 31), Syn.Us(2026, 5, 13, 0, 2, 44), Syn.Us(2026, 5, 13, 6, 41, 3) })
        {
            Syn.Sync(prov, () => e.Seek(t));
            long from = Syn.Us(2026, 5, 12, 13, 0) / 1_000_000, to = Syn.Us(2026, 5, 13, 9, 0) / 1_000_000;    // okno sięga daleko za T
            var bar = Blocking(feed, from, to, e);
            var (v, b, s, n) = Brute(from, to, t, d1, d2);
            Assert.Equal((v, b, s, n), bar is null ? (0, 0, 0, 0) : (bar.Volume, bar.Buy, bar.Sell, bar.Trades));
        }
        // tick po ticku: profil minuty w budowie rośnie z kursorem
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 15, 0, 0)));
        long f2 = Syn.Us(2026, 5, 12, 14, 45) / 1_000_000, t2 = Syn.Us(2026, 5, 12, 16, 0) / 1_000_000;
        for (var k = 0; k < 60; k++)
        {
            Syn.Sync(prov, () => e.StepTick());
            var bar = Blocking(feed, f2, t2, e)!;
            Assert.Equal(Brute(f2, t2, e.CursorUs, d1, d2).vol, bar.Volume);
        }
    }

    [Fact]
    public void Session_Profile_In_Replay_Uses_Only_Ticks_Up_To_T()
    {
        var (store, d1, d2) = Setup();
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        using var feed = new FootprintFeed(Nq, store);
        long visFrom = Syn.Us(2026, 5, 12, 12, 0) / 1_000_000, visTo = Syn.Us(2026, 5, 13, 6, 0) / 1_000_000;
        var rth = Assert.Single(VaSessions.Windows(StepSession.Rth, Nq, 0, 0, visFrom, visTo), w => w.From == Syn.Us(2026, 5, 12, 13, 30) / 1_000_000);
        Assert.Equal(Syn.Us(2026, 5, 12, 20, 0) / 1_000_000, rth.To);   // 09:30-16:00 EDT = 13:30-20:00 UTC
        foreach (var t in new[] { Syn.Us(2026, 5, 12, 15, 0, 0), Syn.Us(2026, 5, 12, 17, 41, 3, 500) })
        {
            Syn.Sync(prov, () => e.Seek(t));
            var bar = Blocking(feed, rth.From, rth.To, e);
            var (v, b, s, n) = Brute(rth.From, rth.To, t, d1, d2);
            Assert.Equal((v, b, s, n), bar is null ? (0, 0, 0, 0) : (bar.Volume, bar.Buy, bar.Sell, bar.Trades));
            Assert.True(v > 0);
        }
    }

    [Fact]
    public void Replay_Side_Profile_Today_Is_Computed_From_Reference_At_T_Not_From_The_View()
    {
        var (store, d1, d2) = Setup();
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        using var feed = new FootprintFeed(Nq, store);
        var t = Syn.Us(2026, 5, 12, 17, 41, 3, 500);
        Syn.Sync(prov, () => e.Seek(t));
        var lastEnd = Syn.Us(2026, 5, 12, 17, 45) / 1_000_000;                    // świeca 5m w budowie kończy się za T
        var r = VaPeriods.Reference(lastEnd, e.OpenMinuteSec);
        var (f, to) = VaPeriods.Range(VaPeriod.Today, r, 0, 0, 0);
        var bar = Blocking(feed, f, to, e);
        var (v, b, s, n) = Brute(f, to, t, d1, d2);
        Assert.True(v > 0);
        Assert.Equal((v, b, s, n), (bar!.Volume, bar.Buy, bar.Sell, bar.Trades));
    }
}

public class TapeReaderTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    private static (FootprintStore store, TickDay d1, TickDay d2) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 21, maxGapMs: 4000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 10, 0), 22, d1.Price[d1.Count - 1], maxGapMs: 4000);
        var days = new Dictionary<string, TickDay> { ["2026-05-12"] = d1, ["2026-05-13"] = d2 };
        return (new FootprintStore(Nq, days.Keys, k => days[k]), d1, d2);
    }

    private static TapeResult? Blocking(TapeReader r, long s, long e, ReplayEngine? en)
    {
        for (var i = 0; i < 400; i++) { var x = r.Get(s, e, en, out var p); if (!p) return x; Thread.Sleep(10); }
        throw new InvalidOperationException("ticki się nie wczytały");
    }

    [Fact]
    public void Tape_Size_Sum_Equals_Candle_Volume_For_Every_Candle_And_Count_Is_Below_Ticks()
    {
        var (store, d1, d2) = Setup();
        var m1 = Syn.M1(d1, d2);
        var iv = ChartInterval.Parse("5m");
        var candles = Aggregator.Aggregate(m1, iv, SessionMode.Eth, Nq);
        var reader = new TapeReader(store);
        var anyMerged = false;
        foreach (var c in candles.Skip(20).Take(60))
        {
            var t = Blocking(reader, c.Time, c.Time + 300, null)!;
            Assert.Equal(c.Volume, t.TotalSize);
            Assert.Equal(c.Volume, t.Rows.Sum(r => r.Size));                     // krótka świeca: nic nie ucięte
            Assert.Equal(t.Count, t.Rows.Length);
            Assert.True(t.Count <= t.TotalTicks);
            anyMerged |= t.Count < t.TotalTicks;
            Assert.True(t.Rows.Zip(t.Rows.Skip(1)).All(p => p.First.TimeUs <= p.Second.TimeUs));
        }
        Assert.True(anyMerged);                                                    // dane testowe mają pary ticków w tej samej µs
    }

    [Fact]
    public void Replay_Tape_Of_The_Open_Candle_Stops_At_T()
    {
        var (store, d1, d2) = Setup();
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var iv = ChartInterval.Parse("5m");
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        var reader = new TapeReader(store);
        foreach (var t in new[] { Syn.Us(2026, 5, 12, 14, 3, 17, 250), Syn.Us(2026, 5, 12, 23, 58, 31), Syn.Us(2026, 5, 13, 0, 2, 44) })
        {
            Syn.Sync(prov, () => e.Seek(t));
            var open = e.Items[e.Count - 1];
            var tape = Blocking(reader, open.Time, open.Time + 300, e)!;
            Assert.Equal(open.Volume, tape.TotalSize);                             // taśma = wolumen świecy w budowie
            Assert.True(tape.Rows.All(r => r.TimeUs <= t));                        // zero przyszłości
        }
    }
}
