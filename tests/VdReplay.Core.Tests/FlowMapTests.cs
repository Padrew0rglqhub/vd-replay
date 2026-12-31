using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Flow map: grupy odchyleń i uwięzieni, gwiazdki stref, sesje NY przez zmianę czasu, nic z przyszłości w replayu, przyrost = jednorazowo.</summary>
public class FlowMapTests
{
    private static readonly Instrument Nq = Instrument.Nq;
    private const double Tick = 0.25;

    private static FpLevel Lv(double price, int buy, int sell) => new() { Idx = (int)Math.Round(price / Tick), Buy = buy, Sell = sell, Volume = buy + sell, Trades = 1 };

    private static FlowMapSettings S() => new() { Enabled = true, MinDelta = 100, OutlierMult = 3, QuietMins = 0, MergePts = 10, MaxOutliers = 3 };

    // ───────────── grupy odchyleń ─────────────
    private static List<FpLevel> Quiet()
    {
        var l = new List<FpLevel>();
        for (var p = 20000.0; p < 20060; p += 1) l.Add(Lv(p, 12, 10));          // tło: delta +2 na pasmo
        return l;
    }

    [Fact]
    public void Outlier_Bands_Merge_By_Side_And_Keep_The_Strongest_First()
    {
        var l = Quiet();
        l.RemoveAll(x => x.Idx * Tick is >= 20010 and < 20013 or >= 20040 and < 20041);
        l.Add(Lv(20010, 400, 10)); l.Add(Lv(20011, 300, 10)); l.Add(Lv(20012, 5, 5));    // dwa sąsiednie pasma kupujących (+390, +290)
        l.Add(Lv(20040, 5, 500));                                                          // sprzedający (-495), osobno
        var g = FlowLogic.Groups(l, Tick, S(), false);
        Assert.Equal(2, g.Count);
        Assert.Equal(1, g[0].Sign); Assert.Equal(680, g[0].Delta); Assert.Equal(20010, g[0].Lo); Assert.Equal(20012, g[0].Hi);
        Assert.Equal(-1, g[1].Sign); Assert.Equal(-495, g[1].Delta); Assert.Equal(20040, g[1].Lo); Assert.Equal(20041, g[1].Hi);
    }

    [Fact]
    public void Quiet_Period_Min_Delta_And_Max_Groups_Limit_The_Result()
    {
        var l = Quiet();
        l.RemoveAll(x => x.Idx * Tick is >= 20010 and < 20011);
        l.Add(Lv(20010, 150, 10));
        var s = S();
        Assert.Empty(FlowLogic.Groups(l, Tick, s, true));                                  // pierwsze minuty sesji: cisza
        Assert.Single(FlowLogic.Groups(l, Tick, s, false));
        s.MinDelta = 200; Assert.Empty(FlowLogic.Groups(l, Tick, s, false));              // +140 poniżej minimum
        s.MinDelta = 100; s.MaxOutliers = 0; Assert.Empty(FlowLogic.Groups(l, Tick, s, false));
    }

    [Fact]
    public void Trapped_Means_Price_Moved_Away_Against_The_Group()
    {
        var buy = new FlowGroup { Lo = 100, Hi = 101, Delta = 500, Sign = 1 };
        var sell = new FlowGroup { Lo = 100, Hi = 101, Delta = -500, Sign = -1 };
        Assert.True(buy.Trapped(99.5)); Assert.False(buy.Trapped(100.5)); Assert.False(buy.Trapped(105));
        Assert.True(sell.Trapped(101.5)); Assert.False(sell.Trapped(100.5)); Assert.False(sell.Trapped(95));
    }

    [Fact]
    public void Candles_Behind_A_Group_Are_The_Minutes_With_Enough_Share()
    {
        var g = new FlowGroup { Lo = 20010, Hi = 20011, Delta = 400, Sign = 1 };
        FootprintBar Min(long t, int buyAtGroup, int sellAtGroup) => new() { Time = t, Levels = [Lv(20010, buyAtGroup, sellAtGroup), Lv(20020, 50, 50)], Trades = 1, Volume = 1 };
        var s = S(); s.MinSharePct = 20; s.MaxContrib = 2;
        FlowLogic.Contributors([g], [Min(60, 250, 0), Min(120, 120, 0), Min(180, 40, 0), Min(240, 10, 0)], Tick, s);
        Assert.Equal([60L, 120L], g.Contrib.Select(c => c.Time).OrderBy(x => x));          // 62 %, 30 %; 10 % i 2 % odpadają (min. 20 %)
        Assert.Equal(0.625, g.Contrib[0].Share, 6);
        Assert.DoesNotContain(g.Contrib, c => c.Time == 240);
    }

    // ───────────── strefy i gwiazdki ─────────────
    private static FlowBar B(int i, double hi, double lo, double close, double delta = 0, double avg = 100) => new(i * 60L, hi, lo, close, delta, avg);

    private static FlowLevel Pdh(double p) => new() { Price = p, Name = "PDH", Rank = 1, ZoneSrc = true };

    [Fact]
    public void Stars_Are_One_Per_Source_Plus_Holds_And_Absorption()
    {
        var s = S(); s.LineHalf = 2; s.MinStars = 1;
        var lv = new[] { Pdh(20000), new FlowLevel { Price = 20001, Name = "PDPOC", Rank = 2, ZoneSrc = true } };   // dwa źródła w jednej strefie
        // cena nad strefą, dwa razy dotyka od góry i wraca (utrzymanie), drugi raz z silną deltą przeciwną (absorpcja); trzecie utrzymanie nie dodaje gwiazdki
        FlowBar[] bars =
        [
            B(0, 20010, 20008, 20009), B(1, 20009, 20001, 20003, delta: -300), B(2, 20008, 20004, 20007),
            B(3, 20009, 20000, 20004), B(4, 20012, 20008, 20011), B(5, 20009, 20000, 20003), B(6, 20012, 20008, 20011),
        ];
        var z = FlowLogic.BuildZones(null, null, lv, [], _ => "", bars, 20011, s).Single();
        Assert.Equal(2, z.Base); Assert.Equal(3, z.Holds); Assert.Equal(1, z.Abs);
        Assert.Equal(2 + 2 + 1, z.Score);                                                   // utrzymania max 2, +1 za absorpcję
        Assert.Equal(-1, z.Side); Assert.Equal("S1", z.Tag);
        Assert.False(z.Flipped);
    }

    [Fact]
    public void Zone_Flips_When_A_Bar_Closes_Through_It_And_Holds_Reset()
    {
        var s = S(); s.LineHalf = 2; s.MinStars = 1;
        FlowBar[] bars = [B(0, 20010, 20008, 20009), B(1, 20009, 20001, 20003), B(2, 20008, 20004, 20007), B(3, 20009, 19990, 19995), B(4, 19996, 19990, 19993)];
        var z = FlowLogic.BuildZones(null, null, [Pdh(20000)], [], _ => "", bars, 19993, s).Single();
        Assert.True(z.Flipped); Assert.Equal(0, z.Holds);
        Assert.Equal(1, z.Side); Assert.Equal("R1", z.Tag);                                  // cena pod strefą: opór
    }

    [Fact]
    public void Zones_Below_Min_Stars_Are_Hidden_And_Inside_Is_Tagged_In()
    {
        var s = S(); s.LineHalf = 3;
        var lv = new[] { Pdh(20000), new FlowLevel { Price = 20002, Name = "PDPOC", Rank = 2, ZoneSrc = true }, Pdh(20100) };
        var zs = FlowLogic.BuildZones(null, null, lv, [], _ => "", [], 20001, s);          // MinStars = 2: tylko strefa z dwóch źródeł
        var z = Assert.Single(zs);
        Assert.Equal("IN", z.Tag); Assert.Equal(0, z.Side);
        var g = new FlowGroup { Lo = 20030, Hi = 20031, Delta = 500, Sign = 1 };
        var zg = FlowLogic.BuildZones(null, null, [], [g], _ => "09:41", [], 20001, s).Single();   // order flow: 2 gwiazdki od 2 × MinDelta (200)
        Assert.Equal(2, zg.Base); Assert.Contains("buyers +500 09:41", zg.Why); Assert.Equal("R1", zg.Tag);
    }

    [Fact]
    public void Plan_Levels_Parse_And_Level_Tags_Cluster()
    {
        var p = FlowLogic.ParseExtra("27250 LONG above, 27000, x y, 26500 SHORT T1");
        Assert.Equal([(27250.0, "LONG above"), (27000.0, "PLAN"), (26500.0, "SHORT T1")], p);
        var s = S(); s.LabMerge = 10; s.LabRange = 100;
        FlowLevel L(double pr, string n, int rank) => new() { Price = pr, Name = n, Rank = rank };
        var tags = FlowLogic.Cluster([L(20000, "PDH", 1), L(20005, "PDVAH", 2), L(20009, "NY VWAP", 3), L(20008, "x", 3), L(20080, "ONL", 1), L(20500, "far", 1)], 20010, s);
        Assert.Equal(2, tags.Count);                                                        // „far” poza zasięgiem
        Assert.Equal("ONL", tags[0].Best.Name);
        Assert.Equal("PDH", tags[1].Best.Name);
        Assert.Equal(["PDVAH", "NY VWAP"], tags[1].Extras.Select(x => x.Name));
        Assert.Equal(1, tags[1].Rest);
    }

    // ───────────── sesje ET przez zmianę czasu ─────────────
    [Fact]
    public void Ny_Session_Boundaries_Follow_Daylight_Saving()
    {
        // wiosna: DST od niedzieli 8.03.2026 (2:00) — niedziela 18:00 to już EDT (22:00 UTC), piątek 6.03 jeszcze EST
        var days = FlowSessions.Days(Nq, Syn.Us(2026, 3, 4, 0, 0) / 1_000_000, Syn.Us(2026, 3, 12, 0, 0) / 1_000_000);
        var fri = days.Single(d => d.RthOpen == Syn.Us(2026, 3, 6, 14, 30) / 1_000_000);   // 9:30 EST = 14:30 UTC
        Assert.Equal(Syn.Us(2026, 3, 5, 23, 0) / 1_000_000, fri.From);                      // czwartek 18:00 EST
        Assert.Equal(Syn.Us(2026, 3, 6, 21, 0) / 1_000_000, fri.RthClose);                  // 16:00 EST
        var mon = days.Single(d => d.RthOpen == Syn.Us(2026, 3, 9, 13, 30) / 1_000_000);   // 9:30 EDT = 13:30 UTC
        Assert.Equal(Syn.Us(2026, 3, 8, 22, 0) / 1_000_000, mon.From);                      // niedziela 18:00 EDT
        Assert.Equal(15.5 * 3600, mon.RthOpen - mon.From);                                 // Globex 18:00-9:30 = 15,5 h w obu strefach
        Assert.Equal(fri.WeekKey, days.Single(d => d.RthOpen == Syn.Us(2026, 3, 4, 14, 30) / 1_000_000).WeekKey);   // środa i piątek: ten sam tydzień
        Assert.NotEqual(fri.WeekKey, mon.WeekKey);
        Assert.Equal(mon.From, days.Where(d => d.WeekKey == mon.WeekKey).Min(d => d.From));   // tydzień zaczyna się w niedzielę wieczorem
        // jesień: koniec DST w niedzielę 1.11.2026 — niedziela 18:00 to EST (23:00 UTC)
        var nov = FlowSessions.Days(Nq, Syn.Us(2026, 10, 30, 0, 0) / 1_000_000, Syn.Us(2026, 11, 5, 0, 0) / 1_000_000);
        var m2 = nov.Single(d => d.RthOpen == Syn.Us(2026, 11, 2, 14, 30) / 1_000_000);
        Assert.Equal(Syn.Us(2026, 11, 1, 23, 0) / 1_000_000, m2.From);
        Assert.Equal(Syn.Us(2026, 11, 2, 21, 0) / 1_000_000, m2.RthClose);
        Assert.Equal(1080, FlowSessions.EtMin(Syn.Us(2026, 3, 8, 22, 0) / 1_000_000));
        Assert.Equal(1080, FlowSessions.EtMin(Syn.Us(2026, 11, 1, 23, 0) / 1_000_000));
        Assert.Equal(570, FlowSessions.EtMin(Syn.Us(2026, 7, 6, 13, 30) / 1_000_000));
    }

    [Fact]
    public void Day_Levels_Use_Ny_Clock_Across_The_Spring_Change()
    {
        // minuty od niedzieli 18:00 EDT (22:00 UTC) co 1 min przez 4 h: Azja (19:00 ET) zaczyna się o 23:00 UTC, jej IB kończy się o 20:00 ET
        var bars = new List<M1Bar>();
        var t0 = Syn.Us(2026, 3, 8, 22, 0) / 1_000_000;
        for (var i = 0; i < 240; i++) bars.Add(new M1Bar { Time = t0 + i * 60, Open = 100 + i, High = 101 + i, Low = 99 + i, Close = 100.5 + i, Volume = 10, Buy = 6, Sell = 4 });
        var a = FlowDayAgg.Build(bars, Nq, new FlowMapSettings());
        Assert.Equal(t0 + 3600, a.OpenT[0]); Assert.Equal(160, a.OpenP[0]);                // Asia open: 19:00 ET
        Assert.True(a.IbDone[0]); Assert.Equal(t0 + 3600, a.IbT[0]);
        Assert.Equal(220, a.IbH[0]);                                                       // 60 minut od 19:00: do i=119 → high 101 + 119
        Assert.False(a.OrHas[1]);                                                          // Londyn (3:00 ET) jeszcze nie było
        Assert.Equal(100, a.OpenP[3]);                                                     // otwarcie Globex 18:00
        Assert.Equal(240, a.VwTime.Count); Assert.True(double.IsNaN(a.Vw[0][10])); Assert.False(double.IsNaN(a.Vw[0][100]));
    }

    // ───────────── model w replayu ─────────────
    private static TickDay Hour(int d, double lo, double poc)
    {
        var t = new List<(long, double, long, byte)> { (Syn.Us(2026, 5, d, 13, 30, 5), lo, 1, TickDay.AggrBuy) };   // tick na otwarciu RTH (9:30 EDT)
        for (var i = 0; i < 60; i++)
        {
            t.Add((Syn.Us(2026, 5, d, 14, i, 5), lo + (i % 41) * Tick, 1, TickDay.AggrBuy));
            t.Add((Syn.Us(2026, 5, d, 14, i, 10), poc, 6, TickDay.AggrSell));
        }
        t.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return new TickDay(t.Select(x => x.Item1).ToArray(), t.Select(x => x.Item2).ToArray(), t.Select(x => x.Item3).ToArray(), t.Select(x => x.Item4).ToArray(), t.Count);
    }

    private static TickDay Empty() => new([], [], [], [], 0);

    private sealed class Rig
    {
        public readonly Dictionary<string, TickDay> Arch = new()
        {
            ["2026-05-08"] = Hour(8, 20200, 20205), ["2026-05-09"] = Empty(), ["2026-05-10"] = Empty(),
            ["2026-05-11"] = Hour(11, 20206, 20212), ["2026-05-12"] = Empty(),
        };
        public readonly MemoryTicks Prov = new();
        public readonly ReplayEngine E;
        public readonly M1Bar[] M1;
        public Rig()
        {
            foreach (var kv in Arch) Prov.Add(kv.Key, kv.Value);
            M1 = Syn.M1(Arch.Values.ToArray());
            E = new ReplayEngine(Nq, M1, Prov, M1[0].Time, ChartInterval.M1, SessionMode.Eth);
        }
        public (FlowMapModel M, FootprintFeed F) NewModel() { var f = new FootprintFeed(Nq, new FootprintStore(Nq, Arch.Keys, k => Arch[k])); return (new FlowMapModel(Nq, f), f); }
        public void Seek(long us) => Syn.Sync(Prov, () => E.Seek(us));
        public long Ref => E.OpenMinuteSec + 60;
    }

    private static FlowResult Blocking(FlowMapModel m, FlowMapSettings s, Rig rig)
    {
        for (var i = 0; i < 600; i++)
        {
            var r = m.Compute(s, rig.Ref, rig.E, rig.M1);
            if (!r.Pending && !r.TicksPending) return r;
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("dni się nie wczytały");
    }

    private static FlowMapSettings ModelSettings() => new() { Enabled = true, MinDelta = 1, OutlierMult = 1.5, QuietMins = 0, MinSharePct = 1, ShowVwaps = true };

    private static double Brute(TickDay d, long fromUs, long toUs) { double v = 0; for (var i = 0; i < d.Count; i++) if (d.TimeUs[i] >= fromUs && d.TimeUs[i] <= toUs) v += d.Volume[i]; return v; }

    [Fact]
    public void Replay_Strip_And_Levels_Hold_Only_Ticks_Up_To_T()
    {
        var rig = new Rig(); var (m, f) = rig.NewModel(); using var _ = f;
        var t = Syn.Us(2026, 5, 11, 14, 30, 7, 500);                       // 10:30:07 ET, w sesji NY; dalsze minuty (i M1) są w przyszłości
        rig.Seek(t);
        var r = Blocking(m, ModelSettings(), rig);
        Assert.Equal(FlowSession.NewYork, r.Which); Assert.True(r.Live);
        var cur = rig.Arch["2026-05-11"];
        Assert.Equal(Brute(cur, 0, t), r.Strip!.Volume);
        Assert.Equal(r.Strip.Buy - r.Strip.Sell, r.StripDelta);
        Assert.All(r.Groups, g => Assert.All(g.Contrib, c => Assert.True(c.Time * 1_000_000L <= t)));
        Assert.All(r.Vwaps.Time, tm => Assert.True(tm * 1_000_000L <= t));
        var pdh = r.Levels.Single(l => l.Name == "PDH");
        Assert.Equal(20200 + 40 * Tick, pdh.Price);
        var onh = r.Levels.Where(l => l.Name == "ONH").ToList();
        Assert.True(onh.Count <= 1);
    }

    [Fact]
    public void Same_Frame_And_Scrolling_Do_Not_Recompute()
    {
        var rig = new Rig(); var (m, f) = rig.NewModel(); using var _ = f;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 20, 30));
        var s = ModelSettings();
        var r1 = Blocking(m, s, rig); var n = m.Computations;
        Assert.Same(r1, m.Compute(s, rig.Ref, rig.E, rig.M1));
        s.StripWidth = 500; s.FontSize = 16; s.BarScale = 200; s.OutlierLines = false;       // wygląd nie liczy
        Assert.Same(r1, m.Compute(s, rig.Ref, rig.E, rig.M1));
        Assert.Equal(n, m.Computations);
        s.MinDelta = 5;                                                                      // ustawienie liczące — przelicza
        Assert.NotSame(r1, m.Compute(s, rig.Ref, rig.E, rig.M1));
    }

    [Fact]
    public void Incremental_Steps_Equal_A_One_Shot_Calculation()
    {
        var rig = new Rig(); var (inc, f1) = rig.NewModel(); using var _ = f1;
        var s = ModelSettings(); s.PlanLevels = "20210 LONG";
        FlowResult r = null!;
        foreach (var min in new[] { 2, 5, 11, 12, 27, 41 })
        {
            rig.Seek(Syn.Us(2026, 5, 11, 14, min, 30));
            r = Blocking(inc, s, rig);                                                       // model dostaje kolejne klatki: tylko przyrost
        }
        var rig2 = new Rig(); var (one, f2) = rig2.NewModel(); using var _2 = f2;
        rig2.Seek(Syn.Us(2026, 5, 11, 14, 41, 30));
        var o = Blocking(one, s, rig2);                                                      // od zera, jedna klatka
        Assert.Equal(o.Strip!.Levels.Length, r.Strip!.Levels.Length);
        for (var i = 0; i < o.Strip.Levels.Length; i++)
        {
            Assert.Equal(o.Strip.Levels[i].Idx, r.Strip.Levels[i].Idx);
            Assert.Equal(o.Strip.Levels[i].Buy, r.Strip.Levels[i].Buy); Assert.Equal(o.Strip.Levels[i].Sell, r.Strip.Levels[i].Sell);
        }
        Assert.Equal((o.PocIdx, o.VahIdx, o.ValIdx), (r.PocIdx, r.VahIdx, r.ValIdx));
        Assert.Equal(o.Groups.Select(g => (g.Lo, g.Hi, g.Delta, g.Contrib.Count)), r.Groups.Select(g => (g.Lo, g.Hi, g.Delta, g.Contrib.Count)));
        Assert.Equal(o.Levels.Select(l => (l.Name, l.Price)), r.Levels.Select(l => (l.Name, l.Price)));
        Assert.Equal(o.Zones.Select(z => (z.Tag, z.Lo, z.Hi, z.Score)), r.Zones.Select(z => (z.Tag, z.Lo, z.Hi, z.Score)));
        Assert.Equal(o.Vwaps.V[3], r.Vwaps.V[3]);
        Assert.Contains(r.Levels, l => l.Plan && l.Price == 20210 && l.Name == "LONG");
    }

    [Fact]
    public void Plan_Date_Is_The_Replay_Trading_Day_And_Tape_Parts_See_Only_Closed_Minutes()
    {
        var rig = new Rig(); var (m, f) = rig.NewModel(); using var _ = f;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 20, 30));                                       // 10:20 ET w poniedziałek 11.05
        var s = ModelSettings(); s.PlanDate = "2026-05-11"; s.PLongLo = 20000; s.PLongHi = 20004; s.PLongT1 = 20100; s.PLongT2 = 20150;
        var r = Blocking(m, s, rig);
        Assert.True(r.PlanOk); Assert.NotNull(r.Plan); Assert.Equal(10 * 60 + 20, r.EtMinute);
        Assert.All(r.Marks, mk => Assert.True(mk.Time < rig.E.OpenMinuteSec));
        Assert.All(r.Flips, fl => Assert.True(fl.TimeUs <= rig.E.CursorUs));
        if (r.Meter is { } me) Assert.True(me.EndTime < rig.E.OpenMinuteSec);
        s.PlanDate = "2026-05-12";                                                        // data z zegara/jutra to nie dzień replaya
        Assert.False(Blocking(m, s, rig).PlanOk);
        s.PlanDate = "";
        Assert.False(Blocking(m, s, rig).PlanOk);
    }

    [Fact]
    public void Plan_Only_Sees_Closed_Bars_Of_The_Window_And_Rewind_Gives_The_Same_State_As_A_Fresh_Run()
    {
        var rig = new Rig(); var (m, f) = rig.NewModel(); using var _ = f;
        var s = ModelSettings(); s.PlanDate = "2026-05-11"; s.PLongLo = 20000; s.PLongHi = 20004; s.PLongT1 = 20100; s.PLongT2 = 20150;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 50, 30));
        var late = Blocking(m, s, rig);
        rig.E.Rewind(Syn.Us(2026, 5, 11, 14, 5, 30));                                    // cofnięcie: nic z późniejszych minut
        var back = Blocking(m, s, rig);
        Assert.Equal(10 * 60 + 5, back.EtMinute);
        Assert.All(back.Marks, mk => Assert.True(mk.Time < rig.E.OpenMinuteSec));
        var rig2 = new Rig(); var (m2, f2) = rig2.NewModel(); using var _2 = f2;
        rig2.Seek(Syn.Us(2026, 5, 11, 14, 5, 30));
        var fresh = Blocking(m2, s, rig2);
        Assert.Equal(fresh.Plan!.LS, back.Plan!.LS); Assert.Equal(fresh.Plan.SS, back.Plan.SS); Assert.Equal(fresh.Marks.Count, back.Marks.Count);
        Assert.NotNull(late.Plan);
    }
}
