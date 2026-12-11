using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class ReplayClockTests
{
    private sealed class Sym
    {
        public Instrument Inst = null!; public MemoryTicks Prov = null!; public TickDay Day = null!; public M1Bar[] M1 = null!; public long TickStart;
        public ReplayEngine Engine(ChartInterval iv, SessionMode m = SessionMode.Eth) => new(Inst, M1, Prov, TickStart, iv, m);
        public Candle[] Reference(long t, ChartInterval iv, SessionMode m) =>
            Aggregator.Aggregate(M1Builder.FromTicks(Syn.Slice(Day, t)).ToArray(), iv, m, Inst);
    }

    private static Sym Make(Instrument inst, int seed, double px, long fromUs, long toUs, int maxGapMs = 8000)
    {
        var d = Syn.Ticks(fromUs, toUs, seed, px, maxGapMs);
        var p = new MemoryTicks();
        p.Add(ReplayEngine.UtcDay(fromUs), d);
        var m1 = Syn.M1(d);
        return new Sym { Inst = inst, Prov = p, Day = d, M1 = m1, TickStart = m1[0].Time };
    }

    private static ClockResult Sync(Func<ClockResult> op)
    {
        for (var i = 0; i < 100; i++)
        {
            var r = op();
            if (r.Status != AdvanceStatus.Waiting) return r;
            r.LoadPending();
        }
        throw new InvalidOperationException("za dużo oczekiwań");
    }

    private static readonly long From = Syn.Us(2026, 5, 12, 12, 0);
    private static readonly long To = Syn.Us(2026, 5, 12, 16, 0);

    [Fact]
    public void Two_Symbols_Share_One_Time_And_Never_See_Beyond_It()
    {
        var nq = Make(Instrument.Nq, 11, 20000, From, To);
        var es = Make(Instrument.Es, 22, 5200, From, To, maxGapMs: 15000);
        var e1 = nq.Engine(ChartInterval.M1); var e2 = es.Engine(ChartInterval.M5);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 12, 30));
        clock.Add(e1); clock.Add(e2);
        Sync(() => clock.Seek(clock.TimeUs));
        for (var step = 0; step < 400; step++)
        {
            Assert.Equal(AdvanceStatus.Done, Sync(clock.StepTick).Status);
            var t = clock.TimeUs;
            Assert.Equal(t, e1.CursorUs); Assert.Equal(t, e2.CursorUs);
            if (step % 25 != 0) continue;
            Syn.AssertSame(nq.Reference(t, ChartInterval.M1, SessionMode.Eth), e1, $"NQ T={t}");
            Syn.AssertSame(es.Reference(t, ChartInterval.M5, SessionMode.Eth), e2, $"ES T={t}");
            for (var i = 0; i < e1.Count; i++) Assert.True(e1.Items[i].Time * 1_000_000L <= t);
            for (var i = 0; i < e2.Count; i++) Assert.True(e2.Items[i].Time * 1_000_000L <= t);
        }
    }

    [Fact]
    public void StepTick_Walks_The_Merged_Tick_Stream_Of_All_Symbols()
    {
        var nq = Make(Instrument.Nq, 3, 20000, From, To);
        var es = Make(Instrument.Es, 4, 5200, From, To, maxGapMs: 12000);
        var e1 = nq.Engine(ChartInterval.M1); var e2 = es.Engine(ChartInterval.M1);
        var start = Syn.Us(2026, 5, 12, 13, 0);
        var clock = new ReplayClock(start);
        clock.Add(e1); clock.Add(e2);
        Sync(() => clock.Seek(start));
        var expected = nq.Day.TimeUs.Take(nq.Day.Count).Concat(es.Day.TimeUs.Take(es.Day.Count)).Where(x => x > start).Distinct().OrderBy(x => x).Take(300).ToArray();
        foreach (var want in expected)
        {
            Sync(clock.StepTick);
            Assert.Equal(want, clock.TimeUs);
        }
    }

    [Fact]
    public void Step_Candle_Follows_Active_Chart_And_Brings_Others_To_The_Same_Time()
    {
        var nq = Make(Instrument.Nq, 5, 20000, From, To);
        var es = Make(Instrument.Es, 6, 5200, From, To);
        var e1 = nq.Engine(ChartInterval.M5); var e2 = es.Engine(ChartInterval.M1);
        var start = Syn.Us(2026, 5, 12, 13, 2, 10);
        var clock = new ReplayClock(start);
        clock.Add(e1); clock.Add(e2);
        Sync(() => clock.Seek(start));
        var n = e1.Count;
        Sync(() => clock.StepCandle(e1));
        Assert.Equal(n + 1, e1.Count);
        Assert.Equal(clock.TimeUs, e1.CursorUs); Assert.Equal(clock.TimeUs, e2.CursorUs);
        Assert.True(clock.TimeUs >= Syn.Us(2026, 5, 12, 13, 5));
        Syn.AssertSame(es.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), e2, "ES po kroku świecy NQ");
    }

    [Fact]
    public void Play_And_Jump_Give_Same_State_As_Fresh_Seek()
    {
        var nq = Make(Instrument.Nq, 8, 20000, From, To);
        var es = Make(Instrument.Es, 9, 5200, From, To);
        var e1 = nq.Engine(ChartInterval.M1); var e2 = es.Engine(ChartInterval.M15);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 12, 10)) { RthSkip = false };
        clock.Add(e1); clock.Add(e2);
        Sync(() => clock.Seek(clock.TimeUs));
        for (var i = 0; i < 200; i++) Sync(() => clock.Play(5_000_000));
        Assert.Equal(Syn.Us(2026, 5, 12, 12, 10) + 1_000_000_000L, clock.TimeUs);
        Syn.AssertSame(nq.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), e1, "play NQ");
        Sync(() => clock.Seek(Syn.Us(2026, 5, 12, 14, 20)));
        Syn.AssertSame(nq.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), e1, "jump NQ");
        Syn.AssertSame(es.Reference(clock.TimeUs, ChartInterval.M15, SessionMode.Eth), e2, "jump ES");
        Assert.Equal(AdvanceStatus.Rejected, clock.Seek(Syn.Us(2026, 5, 12, 13, 0)).Status);
    }

    [Fact]
    public void Two_Charts_Of_The_Same_Symbol_Can_Share_One_Tick_Source()
    {
        var nq = Make(Instrument.Nq, 12, 20000, From, To);
        var a = nq.Engine(ChartInterval.M1); var b = nq.Engine(ChartInterval.H1);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 12, 40));
        clock.Add(a); clock.Add(b);
        Sync(() => clock.Seek(clock.TimeUs));
        for (var i = 0; i < 150; i++) Sync(clock.StepTick);
        Syn.AssertSame(nq.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), a, "1m");
        Syn.AssertSame(nq.Reference(clock.TimeUs, ChartInterval.H1, SessionMode.Eth), b, "1h");
    }

    [Fact]
    public void Symbol_With_Data_Starting_After_T_Waits_And_Does_Not_Block_The_Clock()
    {
        var nq = Make(Instrument.Nq, 13, 20000, From, To);
        var late = Make(Instrument.Mgc, 14, 2400, Syn.Us(2026, 5, 12, 14, 0), To);   // archiwum MGC zaczyna się 14:00
        var e1 = nq.Engine(ChartInterval.M1); var e2 = late.Engine(ChartInterval.M1);
        var start = Syn.Us(2026, 5, 12, 12, 30);
        var clock = new ReplayClock(start);
        clock.Add(e1); clock.Add(e2);
        Assert.Equal(AdvanceStatus.Done, Sync(() => clock.Seek(start)).Status);
        Assert.Equal(0, e2.Count);
        for (var i = 0; i < 100; i++) Assert.Equal(AdvanceStatus.Done, Sync(clock.StepTick).Status);
        Assert.Equal(0, e2.Count);                                  // MGC jeszcze nie ruszył
        Sync(() => clock.AdvanceTo(Syn.Us(2026, 5, 12, 15, 0)));
        Assert.True(e2.Count > 0);
        Syn.AssertSame(late.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), e2, "MGC po dogonieniu");
    }

    [Fact]
    public void Adding_An_Engine_Mid_Session_Starts_It_At_T()
    {
        var nq = Make(Instrument.Nq, 15, 20000, From, To);
        var es = Make(Instrument.Es, 16, 5200, From, To);
        var e1 = nq.Engine(ChartInterval.M5);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 12, 30));
        clock.Add(e1);
        Sync(() => clock.Seek(clock.TimeUs));
        Sync(() => clock.AdvanceTo(Syn.Us(2026, 5, 12, 13, 17, 3)));
        var e2 = es.Engine(ChartInterval.M1);
        clock.Add(e2);
        Sync(() => clock.Seek(clock.TimeUs));
        Assert.Equal(clock.TimeUs, e2.CursorUs);
        Syn.AssertSame(es.Reference(clock.TimeUs, ChartInterval.M1, SessionMode.Eth), e2, "nowy wykres ES");
        Syn.AssertSame(nq.Reference(clock.TimeUs, ChartInterval.M5, SessionMode.Eth), e1, "NQ bez zmian");
    }
}
