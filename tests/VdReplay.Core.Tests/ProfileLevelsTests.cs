using VdReplay.Core.Charting;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>Profile levels: POC/VA, wybór HVN/LVN, łączenie etykiet oraz model profili w replayu (nic z przyszłości, niezakryte POC do T, przyrost = jednorazowo).</summary>
public class ProfileLevelsTests
{
    private static readonly Instrument Nq = Instrument.Nq;
    private const double Tick = 0.25;

    // ───────────── profil syntetyczny ─────────────
    private static LevelProfile Prof(int minIdx, params double[] vol) =>
        new() { MinIdx = minIdx, Vol = vol, Total = vol.Sum(), Lo = minIdx, Hi = minIdx + vol.Length - 1 };

    [Fact]
    public void Poc_And_Value_Area_Follow_The_Shared_Profile_Rules()
    {
        // jeden wiersz = jeden tick: POC na indeksie 104 (wolumen 50), VA 70 % z sumy 200 = 140 → 50 + 40 + 30 + 20 = 140
        var p = Prof(100, 5, 10, 20, 40, 50, 30, 20, 10, 10, 5);
        var st = LevelAnalysis.Analyze(p, Tick, 1, 70, 0, 3)!;
        Assert.Equal(104 * Tick, st.Poc);
        Assert.Equal(200, st.Total);
        // ten sam wynik daje wspólny VolumeProfile.Mark
        var pd = new ProfileData { Step = 1, Idx = Enumerable.Range(100, 10).ToArray(), Value = p.Vol.ToArray(), Buy = new int[10], Sell = new int[10] };
        VolumeProfile.Mark(pd, VaField.Volume, 70);
        Assert.Equal(pd.Poc, st.PocRow); Assert.Equal(pd.Vah, st.VaUp); Assert.Equal(pd.Val, st.VaDn);
        Assert.Equal((100 + pd.Vah) * Tick, st.Vah); Assert.Equal((100 + pd.Val) * Tick, st.Val);
        Assert.True(st.Val < st.Poc && st.Poc < st.Vah);
    }

    [Fact]
    public void Rows_Of_Several_Ticks_Put_The_Poc_On_The_Busiest_Tick_And_Va_On_Row_Edges()
    {
        // wiersz po 4 ticki: wiersz 25 (idx 100..103) ma największą sumę, w nim tick 102 jest najgrubszy
        var p = Prof(100, 3, 4, 20, 5, 2, 2, 2, 2, 1, 1, 1, 1);
        var st = LevelAnalysis.Analyze(p, Tick, 4, 70, 0, 3)!;
        Assert.Equal(102 * Tick, st.Poc);
        Assert.Equal(25, st.MinRow); Assert.Equal(0, st.PocRow);
        Assert.Equal((25 * 4) * Tick, st.Val);                      // dolny tick dolnego wiersza VA
        Assert.Equal(((25 + st.VaUp) * 4 + 3) * Tick, st.Vah);      // górny tick górnego wiersza VA
    }

    [Fact]
    public void Nodes_Pick_The_Second_Peak_As_Hvn_And_The_Valley_Between_As_Lvn()
    {
        // dwa szczyty: główny (POC) przy 20 i słabszy przy 60, dolina przy 40
        var v = new double[80];
        for (var i = 0; i < v.Length; i++) v[i] = 4 + 80 * Math.Exp(-Math.Pow((i - 20) / 5.0, 2)) + 50 * Math.Exp(-Math.Pow((i - 60) / 5.0, 2));
        var st = LevelAnalysis.Analyze(Prof(1000, v), Tick, 1, 70, 2, 6)!;
        Assert.Equal(1020 * Tick, st.Poc);
        var hvn = st.Nodes.Where(n => n.High).OrderByDescending(n => n.Score).ToList();
        var lvn = st.Nodes.Where(n => !n.High).OrderByDescending(n => n.Score).ToList();
        Assert.Single(hvn);                                         // szczyt POC jest pomijany (to POC, nie węzeł)
        Assert.InRange(hvn[0].Price / Tick, 1058, 1062);
        Assert.NotEmpty(lvn);
        Assert.InRange(lvn[0].Price / Tick, 1036, 1044);
        Assert.Equal("Double distribution", st.Shape);
    }

    [Fact]
    public void Only_The_Strongest_Nodes_Near_Price_Are_Marked()
    {
        var st = new LevelStats { Poc = 100, Vah = 101, Val = 99, Nodes = [new(100.5, true, 0.9), new(103, true, 0.8), new(99.7, true, 0.3), new(100.2, false, 0.6), new(90, false, 0.9)] };
        var r = new LevelResult { Views = [new LevelView { Kind = LevelKind.CurDay, Tag = "d", Color = LevelColor.CurDay, Stats = st, Pri = 40 }] };
        var s = new ProfileLevelsSettings { MaxNodes = 1, NodeRangePct = 1.0 };          // 1 % od 100 = ±1
        var m = LevelMarks.Build(r, s, 100);
        Assert.Equal([100.5], m.Where(x => x.Kind == "HVN").Select(x => x.Price));
        Assert.Equal([100.2], m.Where(x => x.Kind == "LVN").Select(x => x.Price));
        s.MaxNodes = 2; s.NodeRangePct = 0;                                              // 0 = wszędzie
        m = LevelMarks.Build(r, s, 100);
        Assert.Equal([100.5, 103], m.Where(x => x.Kind == "HVN").Select(x => x.Price));
        Assert.Equal([90, 100.2], m.Where(x => x.Kind == "LVN").Select(x => x.Price).OrderBy(x => x));
    }

    // ───────────── etykiety ─────────────
    private static LevelMark M(double p, string tag, string kind, int pri) => new() { Price = p, Tag = tag, Kind = kind, Pri = pri };

    [Fact]
    public void Close_Levels_Merge_Into_One_Label_Sorted_By_Priority()
    {
        var g = LevelLabels.Group([M(100.0, "w", "POC", 31), M(100.5, "pd", "VAH", 1), M(120, "d", "VAL", 41), M(100.25, "pd", "POC", 0), M(140, "pw", "HVN", 60)], 8, Tick);
        Assert.Equal(3, g.Count);
        Assert.Equal(["pd POC", "pd VAH", "w POC"], g[0].Marks.Select(LevelLabels.NameOf));
        Assert.Equal((100.0 + 100.25 + 100.5) / 3, g[0].Price, 9);
        Assert.Equal(120, g[1].Price); Assert.Equal(140, g[2].Price);
        Assert.Equal(5, LevelLabels.Group([M(100, "a", "POC", 0), M(101.25, "b", "POC", 0)], 4, Tick).Count + 3);   // 5 ticków > 4 → osobno (2 grupy)
        Assert.Equal("nPOC 5/7", LevelLabels.NameOf(new LevelMark { Naked = true, Kind = "5/7", Tag = "nPOC" }));
    }

    [Fact]
    public void Placed_Labels_Never_Overlap_And_Stay_Inside_The_Pane()
    {
        var ys = new List<double> { 10, 12, 13, 14, 300, 598, 599, 600 };
        var tops = LevelLabels.Place(ys, 16, 2, 600);
        for (var i = 1; i < tops.Length; i++) Assert.True(tops[i] >= tops[i - 1] + 16 + 2 - 1e-9, $"{i}");
        Assert.True(tops[^1] + 16 <= 600 + 1e-9);
        Assert.Equal(300 - 8, tops[4]);                                                   // osamotniona etykieta zostaje na swoim poziomie
    }

    // ───────────── model w replayu ─────────────
    private static readonly string[] Days = ["2026-05-04", "2026-05-05", "2026-05-06", "2026-05-07", "2026-05-08", "2026-05-09", "2026-05-10", "2026-05-11", "2026-05-12"];

    /// <summary>Godzina ticków jednego dnia: co minutę tick po kolei po poziomach lo.. (wolumen 1) i tick POC o wolumenie 6; opcjonalnie dodatkowe ticki.</summary>
    private static TickDay Hour(int d, double lo, double poc, params (int Min, int Sec, double Px)[] extra)
    {
        var t = new List<(long, double, long, byte)>();
        for (var i = 0; i < 60; i++)
        {
            t.Add((Syn.Us(2026, 5, d, 14, i, 5), lo + (i % 41) * Tick, 1, TickDay.AggrBuy));
            t.Add((Syn.Us(2026, 5, d, 14, i, 10), poc, 6, TickDay.AggrSell));
        }
        foreach (var e in extra) t.Add((Syn.Us(2026, 5, d, 14, e.Min, e.Sec), e.Px, 1, TickDay.AggrBuy));
        t.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return new TickDay(t.Select(x => x.Item1).ToArray(), t.Select(x => x.Item2).ToArray(), t.Select(x => x.Item3).ToArray(), t.Select(x => x.Item4).ToArray(), t.Count);
    }

    private static TickDay Empty() => new([], [], [], [], 0);

    private static Dictionary<string, TickDay> Archive() => new()
    {
        ["2026-05-04"] = Empty(),
        ["2026-05-05"] = Hour(5, 20000, 20005),                                   // wt: POC 20005
        ["2026-05-06"] = Hour(6, 20100, 20105),                                   // śr: POC 20105 (czw. go odwiedza)
        ["2026-05-07"] = Hour(7, 20102, 20107),                                   // czw: POC 20107
        ["2026-05-08"] = Hour(8, 20200, 20205),                                   // pt: POC 20205
        ["2026-05-09"] = Empty(), ["2026-05-10"] = Empty(),
        ["2026-05-11"] = Hour(11, 20206, 20212, (50, 30, 20205)),                // pon (bieżący): nad pt.; o 14:50:30 jeden tick na POC piątku
        ["2026-05-12"] = Empty(),
    };

    private sealed class Rig : IDisposable
    {
        public readonly Dictionary<string, TickDay> Arch = Archive();
        public readonly MemoryTicks Prov = new();
        public readonly ReplayEngine E;
        public readonly M1Bar[] M1;
        public Rig()
        {
            foreach (var kv in Arch) Prov.Add(kv.Key, kv.Value);
            M1 = Syn.M1(Arch.Values.ToArray());
            E = new ReplayEngine(Nq, M1, Prov, M1[0].Time, ChartInterval.M1, SessionMode.Eth);
        }
        public (ProfileLevelsModel M, FootprintFeed F) NewModel() { var f = new FootprintFeed(Nq, new FootprintStore(Nq, Arch.Keys, k => Arch[k])); return (new ProfileLevelsModel(Nq, f), f); }
        public void Seek(long us) => Syn.Sync(Prov, () => E.Seek(us));
        public void Step() => Syn.Sync(Prov, () => E.StepTick());
        public long Ref => E.OpenMinuteSec + 60;
        public void Dispose() { }
    }

    private static LevelResult Blocking(ProfileLevelsModel m, ProfileLevelsSettings s, long refSec, ReplayEngine? e)
    {
        for (var i = 0; i < 600; i++)
        {
            var r = m.Compute(s, refSec, e);
            if (!r.Pending) return r;
            Thread.Sleep(10);
        }
        throw new InvalidOperationException("dni się nie wczytały");
    }

    private static ProfileLevelsSettings Settings() => new() { Enabled = true, PrevWeek = false, Composite = true, CompositeDays = 3, CompositeToday = true, CurWeek = true, PrevRth = false, Overnight = false, NakedDays = 10, RowTicks = 4 };

    private static double Brute(TickDay d, long fromUs, long toUs) { double v = 0; for (var i = 0; i < d.Count; i++) if (d.TimeUs[i] >= fromUs && d.TimeUs[i] <= toUs) v += d.Volume[i]; return v; }

    [Fact]
    public void Current_Profiles_Hold_Only_Ticks_Up_To_T_And_Naked_Pocs_Ignore_The_Future()
    {
        using var rig = new Rig();
        var s = Settings();
        var (m, f) = rig.NewModel(); using var _ = f;
        var cur = Archive()["2026-05-11"];

        var t1 = Syn.Us(2026, 5, 11, 14, 30, 7, 500);                          // tick na POC piątku (14:50:30) leży w przyszłości
        rig.Seek(t1);
        var r1 = Blocking(m, s, rig.Ref, rig.E);
        var want1 = Brute(cur, 0, t1);
        Assert.Equal(want1, r1.Views.Single(v => v.Kind == LevelKind.CurDay).Stats.Total);
        Assert.Equal(want1, r1.Views.Single(v => v.Kind == LevelKind.Rth).Stats.Total);
        Assert.Equal(want1, r1.Views.Single(v => v.Kind == LevelKind.CurWeek).Stats.Total);   // tydzień zaczyna się w poniedziałek: tylko dzisiejszy dzień do T
        var comp = r1.Views.Single(v => v.Kind == LevelKind.Composite);
        Assert.Equal(3 * 60 * 7 + want1, comp.Stats.Total);        // śr, czw, pt po 60 × (1 + 6) + dziś do T
        Assert.Equal(["5/5", "5/7", "5/8"], r1.Naked.OrderBy(n => n.DaysBack).Reverse().Select(n => n.Label));
        Assert.Equal([20005.0, 20107.0, 20205.0], r1.Naked.OrderBy(n => n.DaysBack).Reverse().Select(n => n.Price));
        Assert.DoesNotContain(r1.Naked, n => n.Label == "5/6");                // śr: POC 20105 odwiedzony w czwartek

        var t2 = Syn.Us(2026, 5, 11, 14, 55, 0);                               // po ticku 14:50:30 piątkowy POC jest już zakryty
        rig.Seek(t2);
        var r2 = Blocking(m, s, rig.Ref, rig.E);
        Assert.Equal(["5/5", "5/7"], r2.Naked.OrderBy(n => n.DaysBack).Reverse().Select(n => n.Label));
        Assert.Equal(Brute(cur, 0, t2), r2.Views.Single(v => v.Kind == LevelKind.CurDay).Stats.Total);
    }

    [Fact]
    public void Completed_Profiles_Come_From_Archive_Days_Only()
    {
        using var rig = new Rig();
        var s = Settings(); s.PrevDay = true;
        var (m, f) = rig.NewModel(); using var _ = f;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 30, 7, 500));
        var r = Blocking(m, s, rig.Ref, rig.E);
        var pd = r.Views.Single(v => v.Kind == LevelKind.PrevDay);
        Assert.Equal(60 * 7, pd.Stats.Total);
        Assert.Equal(20205, pd.Stats.Poc);
        Assert.False(pd.Live);
        Assert.True(r.Views.Single(v => v.Kind == LevelKind.CurDay).Live);
        Assert.True(r.Views.Single(v => v.Kind == LevelKind.CurDay).ToSec <= rig.Ref);
    }

    [Fact]
    public void Incremental_Updates_Equal_A_Fresh_Calculation_At_The_Same_T()
    {
        using var rig = new Rig();
        var s = Settings(); s.PrevDay = true; s.PrevWeek = true; s.Overnight = true; s.PrevOvernight = true; s.PrevRth = true;
        var (inc, f1) = rig.NewModel(); using var _1 = f1;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 2, 3));
        Blocking(inc, s, rig.Ref, rig.E);
        for (var step = 0; step < 90; step++)
        {
            rig.Step();
            if (step % 9 != 0) continue;
            var a = Blocking(inc, s, rig.Ref, rig.E);
            var (fresh, f2) = rig.NewModel(); using var _2 = f2;
            var b = Blocking(fresh, s, rig.Ref, rig.E);
            Assert.Equal(b.Views.Count, a.Views.Count);
            for (var i = 0; i < a.Views.Count; i++)
            {
                Assert.Equal((b.Views[i].Kind, b.Views[i].Tag), (a.Views[i].Kind, a.Views[i].Tag));
                Assert.Equal((b.Views[i].Stats.Total, b.Views[i].Stats.Poc, b.Views[i].Stats.Vah, b.Views[i].Stats.Val, b.Views[i].Stats.Shape),
                             (a.Views[i].Stats.Total, a.Views[i].Stats.Poc, a.Views[i].Stats.Vah, a.Views[i].Stats.Val, a.Views[i].Stats.Shape));
                Assert.Equal(b.Views[i].Stats.Rows, a.Views[i].Stats.Rows);
            }
            Assert.Equal(b.Naked.Select(n => (n.Label, n.Price)), a.Naked.Select(n => (n.Label, n.Price)));
        }
    }

    [Fact]
    public void Same_Frame_Scrolling_And_Visual_Settings_Do_Not_Recompute()
    {
        using var rig = new Rig();
        var s = Settings();
        var (m, f) = rig.NewModel(); using var _ = f;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 30, 7, 500));
        var a = Blocking(m, s, rig.Ref, rig.E);
        var n = m.Computations;
        Assert.Same(a, m.Compute(s, rig.Ref, rig.E));                           // przewijanie = ta sama klatka
        var sig = s.ComputeSignature();
        s.ShowPoc = false; s.ShowLabels = false; s.HistWidthPct = 80; s.NodeAlpha = 50; s.MaxNodes = 3; s.NodeRangePct = 0; s.MergeTicks = 20; s.ShowLegend = false; s.PocWidth = 4; s.SetColor(LevelColor.CurDay, "#112233"); s.HistComposite = false; s.NearTicks = 3;
        Assert.Equal(sig, s.ComputeSignature());
        Assert.Same(a, m.Compute(s, rig.Ref, rig.E));
        Assert.Equal(n, m.Computations);
        s.RowTicks = 8;                                                         // zmiana wiersza = nowy podpis → liczy ponownie
        Assert.NotEqual(sig, s.ComputeSignature());
        Assert.NotSame(a, Blocking(m, s, rig.Ref, rig.E));
    }

    [Fact]
    public void Days_Load_One_By_One_And_Result_Is_Marked_Pending_Until_Complete()
    {
        using var rig = new Rig();
        var s = Settings();
        var (m, f) = rig.NewModel(); using var _ = f;
        rig.Seek(Syn.Us(2026, 5, 11, 14, 30, 7, 500));
        var first = m.Compute(s, rig.Ref, rig.E);
        Assert.True(first.Pending);                                             // nic jeszcze nie wczytane
        var done = Blocking(m, s, rig.Ref, rig.E);
        Assert.False(done.Pending);
        Assert.NotEmpty(done.Views);
    }

    [Fact]
    public void Settings_Survive_A_Round_Trip_And_Normalize_Clamps()
    {
        var ind = new IndicatorSettings(); ind.Add(IndicatorRegistry.ProfileLevels); ind.ProfileLevels.CustomName = "  Asia  "; ind.ProfileLevels.RowTicks = 9; ind.ProfileLevels.PrevOvernightColor = "#abc";
        var back = ind.Clone(); back.Normalize();
        Assert.True(back.ProfileLevels.Enabled); Assert.True(back.IsAdded(IndicatorRegistry.ProfileLevels)); Assert.True(back.HasState); Assert.True(back.NeedsLevels);
        Assert.Equal(9, back.ProfileLevels.RowTicks); Assert.Equal("#AABBCC", back.ProfileLevels.PrevOvernightColor);
        var s = new ProfileLevelsSettings { CompositeDays = 99, NakedDays = 0, RowTicks = 0, ValueAreaPct = 100, CustomFromMin = 600, CustomToMin = 600, CustomName = "   " };
        s.Normalize();
        Assert.Equal((20, 1, 1, 99), (s.CompositeDays, s.NakedDays, s.RowTicks, s.ValueAreaPct));
        Assert.NotEqual(s.CustomFromMin, s.CustomToMin); Assert.Equal("C", s.CustomName);
    }
}
