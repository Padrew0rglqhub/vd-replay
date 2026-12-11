using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Cofanie replaya: stan po cofnięciu = stan świeżego silnika ustawionego na to T (świece, minuta w budowie, narzędzia), nic z przyszłości.</summary>
public class RewindTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    // dwa dni UTC z przejściem przez północ UTC i przez granicę dnia handlowego (18:00 NY = 22:00 UTC)
    private static (MemoryTicks prov, TickDay d1, TickDay d2, M1Bar[] m1) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 1, maxGapMs: 8000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 16, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 8000);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        return (prov, d1, d2, Syn.M1(d1, d2));
    }

    private static TickDay All(TickDay a, TickDay b) =>
        new(a.TimeUs.Take(a.Count).Concat(b.TimeUs.Take(b.Count)).ToArray(), a.Price.Take(a.Count).Concat(b.Price.Take(b.Count)).ToArray(),
            a.Volume.Take(a.Count).Concat(b.Volume.Take(b.Count)).ToArray(), a.Aggressor.Take(a.Count).Concat(b.Aggressor.Take(b.Count)).ToArray(), a.Count + b.Count);

    private static Candle[] Reference(TickDay all, long t, ChartInterval iv, SessionMode mode) =>
        Aggregator.Aggregate(M1Builder.FromTicks(Syn.Slice(all, t)).ToArray(), iv, mode, Nq);

    [Theory]
    [InlineData("1m", "ETH")] [InlineData("5m", "ETH")] [InlineData("7m", "ETH")] [InlineData("90m", "ETH")] [InlineData("1h", "ETH")] [InlineData("1D", "ETH")]
    [InlineData("5m", "RTH")] [InlineData("45m", "RTH")]
    public void Rewind_Gives_The_Same_Chart_As_A_Fresh_Seek_And_Replay_Forward_Again_Is_Exact(string ivs, string mode)
    {
        var (prov, d1, d2, m1) = Setup();
        var iv = ChartInterval.Parse(ivs); var md = mode == "RTH" ? SessionMode.Rth : SessionMode.Eth;
        var all = All(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, md);
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 12, 30)));
        Syn.Sync(prov, () => e.AdvanceTo(Syn.Us(2026, 5, 13, 15, 0)));
        // cofanie przez północ UTC, granicę dnia handlowego (22:00 UTC), środek świec, dokładnie początek minuty i chwilę przed nią
        foreach (var t in new[] { Syn.Us(2026, 5, 13, 9, 17, 41, 500), Syn.Us(2026, 5, 13, 0, 0, 0, 0), Syn.Us(2026, 5, 12, 23, 59, 59, 999_000 / 1000), Syn.Us(2026, 5, 12, 22, 0, 0),
                                  Syn.Us(2026, 5, 12, 21, 59, 59), Syn.Us(2026, 5, 12, 17, 3, 5), Syn.Us(2026, 5, 12, 13, 31, 0), Syn.Us(2026, 5, 12, 13, 30, 59, 999), Syn.Us(2026, 5, 12, 12, 30) })
        {
            Syn.Sync(prov, () => e.Rewind(t));
            Assert.Equal(t, e.CursorUs);
            Syn.AssertSame(Reference(all, t, iv, md), e, $"{ivs} {mode} po cofnięciu do T={t}");
        }
        // znów do przodu po cofnięciu: dokładnie jak odtwarzanie od zera
        foreach (var t in new[] { Syn.Us(2026, 5, 12, 12, 45, 3), Syn.Us(2026, 5, 12, 23, 59, 59), Syn.Us(2026, 5, 13, 0, 0, 2), Syn.Us(2026, 5, 13, 12, 0) })
        {
            Syn.Sync(prov, () => e.AdvanceTo(t));
            Syn.AssertSame(Reference(all, t, iv, md), e, $"{ivs} {mode} po cofnięciu i dalej do T={t}");
        }
    }

    [Fact]
    public void Rewind_Needing_An_Unloaded_Day_Waits_And_Changes_Nothing_Until_It_Is_Loaded()
    {
        var (prov, d1, d2, m1) = Setup();
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 13, 10, 0)));
        var n = e.Count; var cur = e.CursorUs; var last = e.Items[e.Count - 1];
        var r = e.Rewind(Syn.Us(2026, 5, 12, 15, 0));          // dzień 12.05 nie jest wczytany (Seek ominął go)
        Assert.Equal(AdvanceStatus.Waiting, r.Status);
        Assert.Equal("2026-05-12", r.Day);
        Assert.Equal((n, cur, last), (e.Count, e.CursorUs, e.Items[e.Count - 1]));
        prov.Load(r.Day!);
        Assert.Equal(AdvanceStatus.Done, e.Rewind(Syn.Us(2026, 5, 12, 15, 0)).Status);
        Syn.AssertSame(Reference(All(d1, d2), Syn.Us(2026, 5, 12, 15, 0), ChartInterval.M5, SessionMode.Eth), e);
    }

    [Fact]
    public void Plain_Seek_And_AdvanceTo_Still_Refuse_To_Go_Back()
    {
        var (prov, _, _, m1) = Setup();
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        var t = Syn.Us(2026, 5, 12, 15, 0);
        Syn.Sync(prov, () => e.Seek(t));
        Assert.Equal(AdvanceStatus.Rejected, e.Seek(t - 1).Status);
        Assert.Equal(AdvanceStatus.Rejected, e.AdvanceTo(t - 1).Status);
        Assert.Equal(t, e.CursorUs);
    }

    // ───────────────────────── krok świecy wstecz ─────────────────────────
    [Theory]
    [InlineData("1m")] [InlineData("5m")] [InlineData("7m")] [InlineData("90m")] [InlineData("1h")]
    public void StepBack_Removes_Exactly_The_Last_Visible_Candle_Through_Midnight_And_Day_Boundary(string ivs)
    {
        var (prov, d1, d2, m1) = Setup();
        var iv = ChartInterval.Parse(ivs); var all = All(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 12, 30)); clock.Add(e);
        Syn.Sync(prov, () => e.Seek(clock.TimeUs));
        Sync(() => clock.AdvanceTo(Syn.Us(2026, 5, 13, 4, 12, 33)));
        var floor = Syn.Us(2026, 5, 12, 12, 30);
        var steps = 0;
        while (clock.TimeUs > floor)
        {
            var n = e.Count; var lastStart = e.Items[n - 1].Time;
            var r = Sync(() => clock.StepBack(e, floor));
            Assert.Equal(AdvanceStatus.Done, r.Status);
            steps++;
            // ta świeca zniknęła (poza dojściem do dolnej granicy, gdzie kursor jest przycięty)
            if (clock.TimeUs > floor) { Assert.True(e.Count == n - 1 || e.Items[e.Count - 1].Time < lastStart, $"krok {steps}: świeca {lastStart} nie zniknęła"); Assert.True(e.Items[e.Count - 1].Time < lastStart); }
            Syn.AssertSame(Reference(all, clock.TimeUs, iv, SessionMode.Eth), e, $"{ivs} krok wstecz {steps}");
            if (steps > 2000) break;
        }
        Assert.Equal(floor, clock.TimeUs);
        Assert.Equal(AdvanceStatus.Rejected, clock.StepBack(e, floor).Status);
        Assert.True(steps > 3);
    }

    [Fact]
    public void StepBack_Then_StepCandle_Forward_Returns_To_The_Same_Candle_Count()
    {
        var (prov, d1, d2, m1) = Setup();
        var iv = ChartInterval.M5;
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 14, 0)); clock.Add(e);
        Syn.Sync(prov, () => e.Seek(clock.TimeUs));
        Sync(() => clock.StepCandle(e)); Sync(() => clock.StepCandle(e));
        var n = e.Count; var t = clock.TimeUs;
        Sync(() => clock.StepBack(e));
        Assert.Equal(n - 1, e.Count);
        Sync(() => clock.StepCandle(e));
        Assert.Equal(n, e.Count);
        Assert.Equal(t, clock.TimeUs);
    }

    // ───────────────────────── luka (weekend) ─────────────────────────
    private static (MemoryTicks prov, TickDay fri, TickDay mon, M1Bar[] m1) Weekend()
    {
        var fri = Syn.Ticks(Syn.Us(2026, 5, 15, 12, 0), Syn.Us(2026, 5, 15, 21, 0), 5, maxGapMs: 8000);     // pt 08:00-17:00 NY
        var sun = Syn.Ticks(Syn.Us(2026, 5, 17, 22, 0), Syn.Us(2026, 5, 18, 0, 0), 6, fri.Price[fri.Count - 1], maxGapMs: 8000);   // nd 18:00 NY
        var mon = Syn.Ticks(Syn.Us(2026, 5, 18, 0, 0), Syn.Us(2026, 5, 18, 6, 0), 7, sun.Price[sun.Count - 1], maxGapMs: 8000);
        var prov = new MemoryTicks(); prov.Add("2026-05-15", fri); prov.Add("2026-05-17", sun); prov.Add("2026-05-18", mon);
        return (prov, fri, mon, Syn.M1(fri, sun, mon));
    }

    [Theory]
    [InlineData("1m")] [InlineData("5m")] [InlineData("1h")] [InlineData("1D")]
    public void StepBack_Crosses_The_Weekend_Gap_One_Candle_At_A_Time(string ivs)
    {
        var (prov, fri, mon, m1) = Weekend();
        var iv = ChartInterval.Parse(ivs);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        var clock = new ReplayClock(Syn.Us(2026, 5, 17, 22, 5)); clock.Add(e);
        Syn.Sync(prov, () => e.Seek(clock.TimeUs));
        var fridayLast = M1Builder.FromTicks(fri).Last().Time;
        var seenFriday = false;
        for (var i = 0; i < 400; i++)
        {
            var n = e.Count; var last = e.Items[n - 1].Time;
            var r = Sync(() => clock.StepBack(e));
            Assert.Equal(AdvanceStatus.Done, r.Status);
            Assert.True(e.Count == 0 || e.Items[e.Count - 1].Time < last, "ostatnia świeca musi zniknąć");
            if (e.Count > 0 && e.Items[e.Count - 1].Time <= fridayLast) { seenFriday = true; Assert.True(clock.TimeUs <= Syn.Us(2026, 5, 17, 22, 0)); break; }
        }
        Assert.True(seenFriday, "po cofnięciu z niedzieli widać piątkową świecę");
    }

    [Fact]
    public void RewindBy_Skips_The_Weekend_Gap_Instead_Of_Crawling_Through_It()
    {
        var (prov, fri, _, m1) = Weekend();
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Eth);
        var clock = new ReplayClock(Syn.Us(2026, 5, 17, 22, 0, 10)) { Lead = e }; clock.Add(e);
        Syn.Sync(prov, () => e.Seek(clock.TimeUs));
        var r = Sync(() => clock.RewindBy(1_000_000L));              // sekunda wstecz: jesteśmy tuż po luce
        Assert.Equal(AdvanceStatus.Done, r.Status);
        Assert.True(clock.TimeUs <= Syn.Us(2026, 5, 15, 21, 1), $"T={PlTimeText(clock.TimeUs)} powinno być przy końcu piątkowych danych");
        Assert.True(clock.TimeUs >= Syn.Us(2026, 5, 15, 20, 0));
    }

    private static string PlTimeText(long us) => (MarketTime.Epoch.AddTicks(us * 10)).ToString("u");

    // ───────────────────────── zegar, narzędzia, punkt zaczepienia ─────────────────────────
    [Fact]
    public void Clock_Rewind_Moves_All_Engines_Together_And_Raises_The_Hook()
    {
        var (prov, d1, d2, m1) = Setup();
        var all = All(d1, d2);
        var a = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M1, SessionMode.Eth);
        var b = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.Parse("90m"), SessionMode.Eth);
        var clock = new ReplayClock(Syn.Us(2026, 5, 12, 13, 0)); clock.Add(a); clock.Add(b);
        Sync(() => clock.Seek(clock.TimeUs));
        Sync(() => clock.AdvanceTo(Syn.Us(2026, 5, 12, 19, 0)));
        var hooks = new List<long>(); clock.Rewound += hooks.Add;
        var t = Syn.Us(2026, 5, 12, 16, 20, 5);
        Assert.Equal(AdvanceStatus.Done, Sync(() => clock.Rewind(t)).Status);
        Assert.Equal([t], hooks);
        Assert.Equal(t, clock.TimeUs); Assert.Equal(t, a.CursorUs); Assert.Equal(t, b.CursorUs);
        Syn.AssertSame(Reference(all, t, ChartInterval.M1, SessionMode.Eth), a);
        Syn.AssertSame(Reference(all, t, ChartInterval.Parse("90m"), SessionMode.Eth), b);
        Assert.Equal(AdvanceStatus.Rejected, clock.Rewind(t + 1).Status);          // Rewind nie idzie do przodu
    }

    [Fact]
    public void After_Rewind_Footprint_And_Delta_Show_Nothing_Beyond_T_Even_With_A_Cache_Filled_Further_Ahead()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 1, maxGapMs: 4000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 10, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 4000);
        var days = new Dictionary<string, TickDay> { ["2026-05-12"] = d1, ["2026-05-13"] = d2 };
        var store = new FootprintStore(Nq, days.Keys, k => days[k]);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        var iv = ChartInterval.Parse("5m");
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, iv, SessionMode.Eth);
        using var feed = new FootprintFeed(Nq, store);
        var loc = new CandleLocator(iv, SessionMode.Eth, Nq);

        FootprintBar?[] Fp()
        {
            var c = e.Items.Take(e.Count).ToArray();
            for (var i = 0; i < 400; i++)
            {
                var r = feed.Get(c, c.Length, Math.Max(0, c.Length - 10), c.Length - 1, iv, SessionMode.Eth, 1, e, out var pending);
                if (!pending) return r;
                Thread.Sleep(10);
            }
            throw new InvalidOperationException("dzień się nie policzył");
        }

        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 13, 6, 0, 3)));
        Fp();                                                         // cache wypełniony „z przodu”
        foreach (var t in new[] { Syn.Us(2026, 5, 13, 2, 33, 41), Syn.Us(2026, 5, 13, 0, 0, 0, 0), Syn.Us(2026, 5, 12, 21, 7, 59), Syn.Us(2026, 5, 12, 14, 3, 17) })
        {
            Syn.Sync(prov, () => e.Rewind(t));
            var fps = Fp();
            var c = e.Items.Take(e.Count).ToArray();
            var from = Math.Max(0, c.Length - 10);
            for (var k = 0; k < fps.Length; k++)
            {
                var cStart = c[from + k].Time;
                var direct = new FootprintAccumulator(Nq.TickSize);
                foreach (var d in new[] { d1, d2 })
                    for (var q = 0; q < d.Count; q++)
                        if (d.TimeUs[q] <= t && loc.TryStart(d.TimeUs[q] / 1_000_000L / 60 * 60, out var s) && s == cStart) direct.Add(d.Price[q], d.Volume[q], d.Aggressor[q]);
                if (direct.IsEmpty) { Assert.Null(fps[k]); continue; }
                Assert.NotNull(fps[k]);
                Assert.Equal(direct.ToBar(cStart).Volume, fps[k]!.Volume);
            }
            // profil okresu (Range) i delta: też bez przyszłości
            FootprintBar? rng = null; var p2 = true;
            for (var i = 0; i < 400 && p2; i++) { rng = feed.Range(c[0].Time, c[^1].Time + 300, e, out p2); if (p2) Thread.Sleep(10); }
            Assert.False(p2);
            long want = 0;
            foreach (var d in new[] { d1, d2 }) for (var q = 0; q < d.Count; q++) if (d.TimeUs[q] <= t && d.TimeUs[q] / 1_000_000L >= c[0].Time) want += d.Volume[q];
            Assert.Equal(want, rng?.Volume ?? 0);
            var (delta, _) = DeltaSeries.Compute(c, from, c.Length - 1, m1, 0, iv, SessionMode.Eth, Nq, CvdReset.TradingDay, e);
            long lastDelta = 0;
            foreach (var d in new[] { d1, d2 })
                for (var q = 0; q < d.Count; q++)
                    if (d.TimeUs[q] <= t && loc.TryStart(d.TimeUs[q] / 1_000_000L / 60 * 60, out var s) && s == c[^1].Time)
                        lastDelta += d.Aggressor[q] == TickDay.AggrBuy ? d.Volume[q] : d.Aggressor[q] == TickDay.AggrSell ? -d.Volume[q] : 0;
            Assert.Equal(lastDelta, delta[^1].Delta);
        }
    }

    [Fact]
    public void Power_Trades_Scan_Run_Past_T_Gives_The_Same_Zones_Up_To_T_As_A_Scan_That_Stopped_At_T()
    {
        var d = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 20, 0), 9, maxGapMs: 3000);
        var s = new PowerTradeSettings { TotalVolume = 40, IntervalSec = 60 };
        var t = Syn.Us(2026, 5, 12, 15, 0);
        var ahead = new PowerTrades.Scan(d, Syn.Us(2026, 5, 12, 12, 0));
        PowerTrades.Advance(ahead, Syn.Us(2026, 5, 12, 19, 0), s, Nq.TickSize);
        var stopped = PowerTrades.Detect(d, Syn.Us(2026, 5, 12, 12, 0), t + 1, s, Nq.TickSize);
        var visible = ahead.Zones.Where(z => z.EndUs < t + 1).ToList();    // tak filtruje wykres (znaczniki z EndUs < T + 1 µs)
        Assert.True(stopped.Count > 3);
        Assert.Equal(stopped, visible);
    }

    [Fact]
    public void Session_Store_Can_Save_A_Rewound_Cursor_Only_When_Asked()
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "vdr-test-" + Guid.NewGuid().ToString("N")));
        var s = store.Create("t", "NQ", 100, VdReplay.Core.Charting.ChartInterval.M5, VdReplay.Core.Charting.SessionMode.Eth);
        s.CursorUs = 5000; store.Save(s);
        s.CursorUs = 3000; store.Save(s);
        Assert.Equal(5000, store.Load(s.Id)!.CursorUs);                         // domyślnie: nigdy w tył
        s.CursorUs = 3000; store.Save(s, allowCursorBack: true);
        Assert.Equal(3000, store.Load(s.Id)!.CursorUs);                         // po cofnięciu replaya: zapisuje się T po cofnięciu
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
}
