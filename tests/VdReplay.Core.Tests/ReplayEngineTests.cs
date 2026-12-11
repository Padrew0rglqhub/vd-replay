using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Dostawca ticków w pamięci: dzień jest „wczytany” dopiero po Load (tak jak prawdziwy magazyn — silnik musi umieć czekać).</summary>
internal sealed class MemoryTicks : ITickDayProvider
{
    private readonly Dictionary<string, TickDay> _all = new();
    private readonly HashSet<string> _loaded = [];
    public int Loads;
    public IReadOnlyList<string> Days => _all.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    public void Add(string day, TickDay d) => _all[day] = d;
    public bool TryGet(string day, out TickDay ticks) { ticks = _all.GetValueOrDefault(day)!; return _loaded.Contains(day); }
    public TickDay Load(string day) { _loaded.Add(day); Loads++; return _all[day]; }
    public void Prefetch(string day) { }
    public void PreloadAll() { foreach (var k in _all.Keys) _loaded.Add(k); }
}

internal static class Syn
{
    public static long Us(int y, int mo, int d, int h, int mi, int s = 0, int ms = 0) =>
        (new DateTime(y, mo, d, h, mi, s, ms, DateTimeKind.Utc) - MarketTime.Epoch).Ticks / 10;

    public static long NyUs(int y, int mo, int d, int h, int mi)
    {
        var local = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        return (TimeZoneInfo.ConvertTimeToUtc(local, MarketTime.NewYork) - MarketTime.Epoch).Ticks / 10;
    }

    /// <summary>Losowy, ale deterministyczny strumień ticków: co ~0.5–20 s, ceny błądzą, agresor K/S/brak.</summary>
    public static TickDay Ticks(long fromUs, long toUs, int seed, double start = 20000, int maxGapMs = 20000)
    {
        var rnd = new Random(seed);
        var t = new List<long>(); var p = new List<double>(); var v = new List<long>(); var a = new List<byte>();
        var px = start; var cur = fromUs;
        while (true)
        {
            cur += 500_000L + rnd.NextInt64(maxGapMs) * 1000L;
            if (cur >= toUs) break;
            px += (rnd.Next(-4, 5)) * 0.25;
            t.Add(cur); p.Add(px); v.Add(rnd.Next(1, 8)); a.Add((byte)rnd.Next(0, 3));
            if (rnd.Next(10) == 0) { t.Add(cur); p.Add(px); v.Add(1); a.Add(TickDay.AggrBuy); }   // dwa ticki w tej samej µs
        }
        return new TickDay(t.ToArray(), p.ToArray(), v.ToArray(), a.ToArray(), t.Count);
    }

    public static TickDay Slice(TickDay d, long maxUsInclusive)
    {
        var n = 0; while (n < d.Count && d.TimeUs[n] <= maxUsInclusive) n++;
        return new TickDay(d.TimeUs[..n], d.Price[..n], d.Volume[..n], d.Aggressor[..n], n);
    }

    public static M1Bar[] M1(params TickDay[] days) =>
        days.SelectMany(d => M1Builder.FromTicks(d)).OrderBy(b => b.Time).ToArray();

    public static AdvanceResult Sync(ITickDayProvider p, Func<AdvanceResult> op)
    {
        for (var i = 0; i < 100; i++)
        {
            var r = op();
            if (r.Status != AdvanceStatus.Waiting) return r;
            p.Load(r.Day!);
        }
        throw new InvalidOperationException("za dużo oczekiwań");
    }

    public static void AssertSame(Candle[] expected, ReplayEngine e, string what = "")
    {
        Assert.True(expected.Length == e.Count, $"{what}: liczba świec {e.Count} != {expected.Length}");
        for (var i = 0; i < expected.Length; i++)
        {
            var a = expected[i]; var b = e.Items[i];
            Assert.True(a.Time == b.Time && a.Open == b.Open && a.High == b.High && a.Low == b.Low && a.Close == b.Close && a.Volume == b.Volume,
                $"{what}: świeca {i}: oczekiwano {a.Time}/{a.Open}/{a.High}/{a.Low}/{a.Close}/{a.Volume}, jest {b.Time}/{b.Open}/{b.High}/{b.Low}/{b.Close}/{b.Volume}");
        }
    }
}

public class ReplayEngineTests
{
    private static readonly Instrument Nq = Instrument.Nq;

    // dwa dni UTC (wt 12.05 i śr 13.05 2026), po kilka godzin ticków, z ciągłością przez północ UTC
    private static (MemoryTicks prov, TickDay d1, TickDay d2, M1Bar[] m1, long tickStart) Setup()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 1, maxGapMs: 8000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 16, 0), 2, d1.Price[d1.Count - 1], maxGapMs: 8000);
        var prov = new MemoryTicks();
        prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2);
        var m1 = Syn.M1(d1, d2);
        return (prov, d1, d2, m1, m1[0].Time);
    }

    private static TickDay All(TickDay a, TickDay b) =>
        new(a.TimeUs.Take(a.Count).Concat(b.TimeUs.Take(b.Count)).ToArray(), a.Price.Take(a.Count).Concat(b.Price.Take(b.Count)).ToArray(),
            a.Volume.Take(a.Count).Concat(b.Volume.Take(b.Count)).ToArray(), a.Aggressor.Take(a.Count).Concat(b.Aggressor.Take(b.Count)).ToArray(), a.Count + b.Count);

    private static Candle[] Reference(TickDay all, long cursorUs, ChartInterval iv, SessionMode mode)
    {
        var m1 = M1Builder.FromTicks(Syn.Slice(all, cursorUs)).ToArray();   // zamknięte + minuta w budowie, tylko z ticków <= T
        return Aggregator.Aggregate(m1, iv, mode, Nq);
    }

    [Fact]
    public void Replay_Reproduces_Cache_M1_Exactly_Across_Midnight()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        var closed = new List<M1Bar>();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M1, SessionMode.Eth);
        e.MinuteClosed += closed.Add;
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 12, 0)));
        Syn.Sync(prov, () => e.AdvanceTo(Syn.Us(2026, 5, 13, 23, 0)));
        Assert.True(e.Partial.HasValue);
        var all = closed.Append(e.Partial!.Value).ToArray();
        Assert.Equal(m1.Length, all.Length);
        for (var i = 0; i < m1.Length; i++) Assert.Equal(m1[i], all[i]);
    }

    [Theory]
    [InlineData("1m", "ETH")] [InlineData("5m", "ETH")] [InlineData("90m", "ETH")] [InlineData("1h", "ETH")] [InlineData("1D", "ETH")]
    [InlineData("5m", "RTH")] [InlineData("45m", "RTH")]
    public void Chart_Equals_Aggregation_Of_Ticks_Up_To_T_And_Never_Leaks_Future(string ivs, string mode)
    {
        var (prov, d1, d2, m1, ts) = Setup();
        var iv = ChartInterval.Parse(ivs); var md = mode == "RTH" ? SessionMode.Rth : SessionMode.Eth;
        var all = All(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, ts, iv, md);
        Syn.Sync(prov, () => e.Seek(Syn.Us(2026, 5, 12, 12, 30)));
        foreach (var t in new[] { Syn.Us(2026, 5, 12, 12, 30, 17), Syn.Us(2026, 5, 12, 13, 31, 59, 999), Syn.Us(2026, 5, 12, 14, 0), Syn.Us(2026, 5, 12, 17, 45),
                                  Syn.Us(2026, 5, 12, 23, 59, 59, 900), Syn.Us(2026, 5, 13, 0, 0, 0, 1), Syn.Us(2026, 5, 13, 13, 40, 5), Syn.Us(2026, 5, 13, 14, 29), Syn.Us(2026, 5, 13, 15, 0) })
        {
            Syn.Sync(prov, () => e.AdvanceTo(t));
            Assert.Equal(t, e.CursorUs);
            Syn.AssertSame(Reference(all, t, iv, md), e, $"{ivs} {mode} T={t}");
            // nic z przyszłości: żadna świeca nie zaczyna się po T i żadna nie ma ceny spoza ticków <= T
            var seen = Syn.Slice(all, t);
            var lo = seen.Price.Take(seen.Count).Min(); var hi = seen.Price.Take(seen.Count).Max();
            for (var i = 0; i < e.Count; i++)
            {
                Assert.True(e.Items[i].Time * 1_000_000L <= t);
                Assert.InRange(e.Items[i].High, lo, hi); Assert.InRange(e.Items[i].Low, lo, hi);
            }
        }
    }

    [Fact]
    public void Seek_And_Playback_Give_Identical_Charts()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        prov.PreloadAll();
        foreach (var iv in new[] { ChartInterval.M1, ChartInterval.M5, ChartInterval.H1 })
        {
            var a = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
            a.Seek(Syn.Us(2026, 5, 12, 12, 10));
            a.AdvanceTo(Syn.Us(2026, 5, 13, 3, 3, 3));
            var b = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
            b.Seek(Syn.Us(2026, 5, 13, 3, 3, 3));
            Syn.AssertSame(b.Items.Take(b.Count).ToArray(), a, iv.Label);
            Assert.Equal(a.Partial, b.Partial);
        }
    }

    [Fact]
    public void Backward_Moves_Are_Rejected_And_Change_Nothing()
    {
        var (prov, _, _, m1, ts) = Setup();
        prov.PreloadAll();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M5, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 15, 0));
        var t = e.CursorUs; var n = e.Count; var last = e.Items[n - 1];
        Assert.Equal(AdvanceStatus.Rejected, e.Seek(t - 1).Status);
        Assert.Equal(AdvanceStatus.Rejected, e.Jump(t - 3_600_000_000L).Status);
        Assert.Equal(AdvanceStatus.Rejected, e.AdvanceTo(t - 1).Status);
        Assert.Equal(t, e.CursorUs); Assert.Equal(n, e.Count); Assert.Equal(last, e.Items[n - 1]);
        Assert.Equal(AdvanceStatus.Done, e.Seek(t).Status);                    // ten sam punkt jest dozwolony
        Assert.Equal(AdvanceStatus.Done, e.Seek(t + 15 * 60_000_000L).Status); // do przodu też
    }

    [Fact]
    public void Jumps_Forward_Work_Including_Across_Days_And_Clamp_To_Archive_End()
    {
        var (prov, _, _, m1, ts) = Setup();
        prov.PreloadAll();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M15, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 13, 0));
        Assert.Equal(AdvanceStatus.Done, e.Jump(e.CursorUs + 15 * 60_000_000L).Status);
        Assert.Equal(Syn.Us(2026, 5, 12, 13, 15), e.CursorUs);
        Assert.Equal(AdvanceStatus.Done, e.Jump(e.CursorUs + 3_600_000_000L).Status);
        Assert.Equal(Syn.Us(2026, 5, 12, 14, 15), e.CursorUs);
        e.Jump(Syn.Us(2030, 1, 1, 0, 0));
        Assert.Equal(e.EndLimitUs, e.CursorUs);
        Assert.True(e.AtEnd);
        Assert.Equal(AdvanceStatus.End, e.Play(1_000_000).Status);
    }

    [Fact]
    public void StepTick_Consumes_Exactly_The_Next_Tick_Group()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        prov.PreloadAll();
        var all = All(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M1, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 12, 0, 30));
        var idx = 0; while (all.TimeUs[idx] <= e.CursorUs) idx++;
        for (var k = 0; k < 40; k++)
        {
            var r = e.StepTick();
            Assert.Equal(AdvanceStatus.Done, r.Status);
            Assert.Equal(all.TimeUs[idx], e.CursorUs);
            while (idx < all.Count && all.TimeUs[idx] <= e.CursorUs) idx++;
            Syn.AssertSame(Reference(all, e.CursorUs, ChartInterval.M1, SessionMode.Eth), e, "krok " + k);
        }
    }

    [Fact]
    public void StepTick_Waits_For_Unloaded_Day_Then_Continues()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M1, SessionMode.Eth);
        var seek = e.Seek(Syn.Us(2026, 5, 12, 23, 59, 59, 999));
        Assert.Equal(AdvanceStatus.Waiting, seek.Status);
        Assert.Equal("2026-05-12", seek.Day);
        prov.Load("2026-05-12");
        Assert.Equal(AdvanceStatus.Done, e.Seek(Syn.Us(2026, 5, 12, 23, 59, 59, 999)).Status);
        var step = e.StepTick();
        Assert.Equal(AdvanceStatus.Waiting, step.Status);
        Assert.Equal("2026-05-13", step.Day);
        prov.Load("2026-05-13");
        Assert.Equal(AdvanceStatus.Done, e.StepTick().Status);
        Assert.True(e.CursorUs >= Syn.Us(2026, 5, 13, 0, 0));
    }

    [Fact]
    public void StepCandle_Runs_Until_A_New_Candle_Starts()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        prov.PreloadAll();
        var all = All(d1, d2);
        foreach (var ivs in new[] { "1m", "5m", "1h" })
        {
            var iv = ChartInterval.Parse(ivs);
            var e = new ReplayEngine(Nq, m1, prov, ts, iv, SessionMode.Eth);
            e.Seek(Syn.Us(2026, 5, 12, 12, 40));
            for (var k = 0; k < 6; k++)
            {
                var n0 = e.Count; var lastTime = e.Items[n0 - 1].Time;
                Assert.Equal(AdvanceStatus.Done, e.StepCandle().Status);
                Assert.Equal(n0 + 1, e.Count);
                Assert.True(e.Items[e.Count - 1].Time > lastTime);
                // kursor stoi na pierwszym ticku nowej świecy — świeca ma dokładnie jego dane
                Syn.AssertSame(Reference(all, e.CursorUs, iv, SessionMode.Eth), e, $"{ivs} krok {k}");
                Assert.Equal(e.CursorUs, all.TimeUs[Enumerable.Range(0, all.Count).Last(i => all.TimeUs[i] <= e.CursorUs)]);
            }
        }
    }

    [Fact]
    public void Play_Advances_By_Market_Time_And_Skips_Long_Gaps()
    {
        // dwa bloki ticków rozdzielone 3 h ciszy
        var a = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 12, 13, 0), 5, maxGapMs: 3000);
        var b = Syn.Ticks(Syn.Us(2026, 5, 12, 16, 0), Syn.Us(2026, 5, 12, 17, 0), 6, maxGapMs: 3000);
        var all = All(a, b);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", all); prov.PreloadAll();
        var m1 = Syn.M1(all);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M1, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 12, 59, 50));
        e.Play(5_000_000);
        Assert.Equal(Syn.Us(2026, 5, 12, 12, 59, 55), e.CursorUs);
        // ostatnie ticki bloku, potem cisza — przeskok do pierwszego ticka drugiego bloku
        var guard = 0;
        while (e.CursorUs < Syn.Us(2026, 5, 12, 15, 0) && guard++ < 50) e.Play(5_000_000);
        Assert.True(guard < 50);
        Assert.Equal(b.TimeUs[0], e.CursorUs);
    }

    [Fact]
    public void Rebuild_Changes_Interval_Without_Moving_Cursor()
    {
        var (prov, d1, d2, m1, ts) = Setup();
        prov.PreloadAll();
        var all = All(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, ts, ChartInterval.M1, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 12, 0));
        e.AdvanceTo(Syn.Us(2026, 5, 13, 1, 17, 30));
        var t = e.CursorUs;
        foreach (var (s, m) in new[] { ("15m", SessionMode.Eth), ("90m", SessionMode.Eth), ("5m", SessionMode.Rth), ("1D", SessionMode.Eth) })
        {
            var iv = ChartInterval.Parse(s);
            e.Rebuild(iv, m);
            Assert.Equal(t, e.CursorUs);
            Syn.AssertSame(Reference(all, t, iv, m), e, s);
        }
    }

    [Fact]
    public void Rth_Mode_Chart_Stands_Outside_Session_And_Skip_Jumps_To_Next_Open()
    {
        // ticki od wtorku 12.05 13:00 UTC (09:00 NY) do środy 13.05 19:00 UTC (15:00 NY), co 1–10 s
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 13, 0), Syn.Us(2026, 5, 13, 0, 0), 11, maxGapMs: 4000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 19, 0), 12, d1.Price[d1.Count - 1], maxGapMs: 4000);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2); prov.PreloadAll();
        var m1 = Syn.M1(d1, d2);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Rth) { RthSkip = true };
        var close = Syn.NyUs(2026, 5, 12, 16, 0); var open2 = Syn.NyUs(2026, 5, 13, 9, 30);
        e.Seek(close - 60_000_000L);
        Assert.True(e.IsRth(e.CursorUs));
        e.Play(120_000_000L);                                             // przekracza zamknięcie: zatrzymuje się dokładnie na 16:00
        Assert.Equal(close, e.CursorUs);
        Assert.False(e.IsRth(e.CursorUs));
        var n = e.Count;
        e.Play(1_000_000L);                                                // poza RTH: skok do następnego otwarcia
        Assert.Equal(open2, e.CursorUs);
        Assert.Equal(n, e.Count);                                          // świece z nocy nie weszły do wykresu
        e.StepCandle();
        Assert.Equal(n + 1, e.Count);
        Assert.True(e.Items[e.Count - 1].Time >= open2 / 1_000_000L);
        // bez opcji: czas płynie w nocy
        var e2 = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M5, SessionMode.Rth) { RthSkip = false };
        e2.Seek(close);
        e2.Play(1_000_000L);
        Assert.Equal(close + 1_000_000L, e2.CursorUs);
    }

    [Fact]
    public void Market_Time_Helpers_Handle_Dst_Weekends_And_Mgc()
    {
        var m1 = new[] { new M1Bar { Time = 1 } };
        var e = new ReplayEngine(Nq, m1, null, 0, ChartInterval.M1, SessionMode.Eth);
        // piątek po zamknięciu → poniedziałek 09:30 NY (lato i zima)
        Assert.Equal(Syn.NyUs(2026, 7, 13, 9, 30), e.NextRthOpenUs(Syn.NyUs(2026, 7, 10, 16, 0)));
        Assert.Equal(Syn.NyUs(2026, 1, 12, 9, 30), e.NextRthOpenUs(Syn.NyUs(2026, 1, 9, 12, 0)));
        Assert.Equal(Syn.NyUs(2026, 7, 14, 9, 30), e.NextRthOpenUs(Syn.NyUs(2026, 7, 13, 9, 30)));   // dokładnie otwarcie → następne
        var mgc = new ReplayEngine(Instrument.Mgc, m1, null, 0, ChartInterval.M1, SessionMode.Eth);
        Assert.Equal(Syn.NyUs(2026, 5, 13, 8, 20), mgc.NextRthOpenUs(Syn.NyUs(2026, 5, 12, 20, 0)));
        // następny dzień handlowy 18:00 NY; piątek/sobota → niedziela
        Assert.Equal(Syn.NyUs(2026, 5, 12, 18, 0), ReplayEngine.NextTradingDayStartUs(Syn.NyUs(2026, 5, 12, 10, 0)));
        Assert.Equal(Syn.NyUs(2026, 5, 13, 18, 0), ReplayEngine.NextTradingDayStartUs(Syn.NyUs(2026, 5, 12, 18, 0)));
        Assert.Equal(Syn.NyUs(2026, 5, 17, 18, 0), ReplayEngine.NextTradingDayStartUs(Syn.NyUs(2026, 5, 15, 10, 0)));
        Assert.Equal(Syn.NyUs(2026, 5, 17, 18, 0), ReplayEngine.NextTradingDayStartUs(Syn.NyUs(2026, 5, 16, 12, 0)));
        // tydzień zmiany czasu w USA (08.03.2026): niedziela 18:00 NY to już EDT
        Assert.Equal(Syn.NyUs(2026, 3, 8, 18, 0), ReplayEngine.NextTradingDayStartUs(Syn.NyUs(2026, 3, 6, 10, 0)));
    }

    [Fact]
    public void Legacy_Period_Without_Ticks_Replays_Minute_By_Minute_Then_Switches_To_Ticks()
    {
        // 90 minut samego M1 (12:00–13:30 UTC), potem ticki od 13:30
        var legacy = Enumerable.Range(0, 90).Select(i => new M1Bar
        {
            Time = Syn.Us(2026, 5, 12, 12, 0) / 1_000_000L + i * 60, Open = 100 + i, High = 101 + i, Low = 99 + i, Close = 100.5 + i, Volume = 10,
        }).ToArray();
        var ticks = Syn.Ticks(Syn.Us(2026, 5, 12, 13, 30), Syn.Us(2026, 5, 12, 15, 0), 21, 190, maxGapMs: 6000);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", ticks); prov.PreloadAll();
        var tickM1 = Syn.M1(ticks);
        var m1 = legacy.Concat(tickM1).ToArray();
        var e = new ReplayEngine(Nq, m1, prov, tickM1[0].Time, ChartInterval.M1, SessionMode.Eth);
        e.Seek(Syn.Us(2026, 5, 12, 12, 10));
        // krok = następna minuta, bez ticków
        Assert.Equal(10, e.Count);
        Assert.Equal(AdvanceStatus.Done, e.StepTick().Status);
        Assert.Equal(Syn.Us(2026, 5, 12, 12, 11), e.CursorUs);
        Assert.Equal(11, e.Count);
        Assert.Null(e.Partial);
        // odtwarzanie przez granicę legacy → ticki
        e.AdvanceTo(Syn.Us(2026, 5, 12, 13, 29, 30));
        Assert.Equal(89, e.Count);                                         // minuty 12:00..13:28 zamknięte
        e.AdvanceTo(Syn.Us(2026, 5, 12, 13, 45, 7));
        var all = new TickDay(ticks.TimeUs, ticks.Price, ticks.Volume, ticks.Aggressor, ticks.Count);
        var refM1 = legacy.Concat(M1Builder.FromTicks(Syn.Slice(all, Syn.Us(2026, 5, 12, 13, 45, 7)))).ToArray();
        Syn.AssertSame(Aggregator.Aggregate(refM1, ChartInterval.M1, SessionMode.Eth, Nq), e, "po przejściu na ticki");
        Assert.NotNull(e.Partial);
    }

    [Fact]
    public void Same_Microsecond_Ticks_Are_One_Step()
    {
        var t0 = Syn.Us(2026, 5, 12, 12, 0, 30);
        var d = new TickDay([t0, t0, t0 + 1000, t0 + 2000], [100, 101, 102, 103], [1, 2, 3, 4], [1, 2, 1, 0], 4);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d); prov.PreloadAll();
        var m1 = Syn.M1(d);
        var e = new ReplayEngine(Nq, m1, prov, m1[0].Time, ChartInterval.M1, SessionMode.Eth);
        e.Seek(t0 - 1_000_000);
        e.StepTick();
        Assert.Equal(t0, e.CursorUs);
        Assert.Equal(101, e.Partial!.Value.Close); Assert.Equal(3, e.Partial!.Value.Volume);
        e.StepTick();
        Assert.Equal(102, e.Partial!.Value.Close);
    }
}

public class ReplayResumeTests
{
    [Fact]
    public void Saved_Session_Resumes_Exactly_Where_It_Stopped()
    {
        var d1 = Syn.Ticks(Syn.Us(2026, 5, 12, 12, 0), Syn.Us(2026, 5, 13, 0, 0), 31, maxGapMs: 8000);
        var d2 = Syn.Ticks(Syn.Us(2026, 5, 13, 0, 0), Syn.Us(2026, 5, 13, 16, 0), 32, d1.Price[d1.Count - 1], maxGapMs: 8000);
        var prov = new MemoryTicks(); prov.Add("2026-05-12", d1); prov.Add("2026-05-13", d2); prov.PreloadAll();
        var m1 = Syn.M1(d1, d2);
        using var tmp = new TempDir();
        var store = new SessionStore(tmp.Path);

        // sesja: start, odtwarzanie (kroki i play), zapis kursora
        var s = store.Create("t", "NQ", Syn.Us(2026, 5, 12, 12, 30), ChartInterval.Parse("90m"), SessionMode.Eth);
        var e1 = new ReplayEngine(Instrument.Nq, m1, prov, m1[0].Time, ChartInterval.Parse(s.Interval), s.SessionMode);
        e1.Seek(s.CursorUs);
        for (var i = 0; i < 25; i++) e1.StepTick();
        e1.StepCandle();
        e1.Play(7_654_321);
        s.CursorUs = e1.CursorUs; store.Save(s);

        // „nowe uruchomienie”: wczytanie sesji i otwarcie
        var l = store.Load(s.Id)!;
        var e2 = new ReplayEngine(Instrument.Nq, m1, prov, m1[0].Time, ChartInterval.Parse(l.Interval), l.SessionMode);
        e2.Seek(l.CursorUs);
        Assert.Equal(e1.CursorUs, e2.CursorUs);
        Syn.AssertSame(e1.Items.Take(e1.Count).ToArray(), e2, "wznowienie");
        Assert.Equal(e1.Partial, e2.Partial);
        // i dalsze odtwarzanie jest identyczne
        e1.AdvanceTo(e1.CursorUs + 3_600_000_000L); e2.AdvanceTo(e2.CursorUs + 3_600_000_000L);
        Syn.AssertSame(e1.Items.Take(e1.Count).ToArray(), e2, "po wznowieniu");
    }
}
