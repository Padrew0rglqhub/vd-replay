using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

/// <summary>Flow map, część 2: sygnały taśmy (EXH/FLIP/DIV/ABS) i reguła „wróć poza strefę”, miernik siły, silne flipy (próg, okno, kursor) i trener planu (long i short).</summary>
public class FlowTapeTests
{
    private const long T0 = 1_780_000_000;

    private static M1Bar B(int i, double o, double h, double l, double c, int buy, int sell) => new() { Time = T0 + i * 60L, Open = o, High = h, Low = l, Close = c, Buy = buy, Sell = sell, Volume = buy + sell };

    /// <summary>29 spokojnych minut (delta +10) + minuta testowa o indeksie 29; <paramref name="edit"/> poprawia minuty przed zbudowaniem serii.</summary>
    private static FlowSeries Series(Action<M1Bar[]> edit, Func<long, FootprintBar?>? fp = null)
    {
        var a = new M1Bar[30];
        for (var i = 0; i < 29; i++) a[i] = B(i, 100, 100.5, 99.5, 100, 55, 45);
        a[28] = B(28, 103.5, 104, 103, 104, 55, 45);           // zamknięcie 104: przed strefą oporu 105-106
        a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 50, 55);
        edit(a);
        return FlowSeries.From(a, fp ?? (_ => null));
    }

    private static FlowZone Z(double lo, double hi, int score = 3, bool travel = false) => new() { Lo = lo, Hi = hi, Score = score, Travel = travel };
    private static FlowMapSettings S(int sigMin = 1) => new() { SigMin = sigMin };

    private static FootprintBar Fp(long time, int topBuy)
    {
        var lv = new FpLevel[10];
        for (var i = 0; i < 10; i++) lv[i] = new FpLevel { Idx = 400 + i, Volume = 100, Buy = 50, Sell = 50 };
        lv[9].Buy = topBuy; lv[0].Sell = topBuy;
        return new FootprintBar { Time = time, Levels = lv };
    }

    // ───────────── sygnały ─────────────
    [Fact]
    public void Absorption_Needs_Heavy_Delta_Into_The_Zone_And_A_Close_In_The_Far_Part()
    {
        var q = Series(a => a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 150, 50));
        var mk = FlowTape.Signal(q, 29, 0, [Z(105, 106)], S());
        Assert.NotNull(mk); Assert.Equal("ABS", mk!.Text); Assert.Equal(-1, mk.Dir); Assert.Equal(105.5, mk.Price); Assert.Equal(q.Time[29], mk.Time);
        // słaba delta = brak absorpcji
        var weak = Series(a => a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 70, 50));
        Assert.Null(FlowTape.Signal(weak, 29, 0, [Z(105, 106)], S()));
    }

    [Fact]
    public void Delta_Flip_Needs_A_Strong_Bar_Then_A_Strong_Opposite_Bar_Closing_The_Other_Way()
    {
        var q = Series(a => { a[28] = B(28, 103.5, 104, 103, 104, 80, 45); a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 45, 57); });
        var mk = FlowTape.Signal(q, 29, 0, [Z(105, 106)], S());
        Assert.NotNull(mk); Assert.Equal("FLIP", mk!.Text);
        // bez silnej świecy poprzedzającej nie ma flipu
        var none = Series(a => { a[28] = B(28, 103.5, 104, 103, 104, 50, 45); a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 45, 57); });
        Assert.Null(FlowTape.Signal(none, 29, 0, [Z(105, 106)], S()));
    }

    [Fact]
    public void Divergence_Is_A_New_Extreme_With_Cumulative_Delta_Below_The_Previous_Extreme()
    {
        var q = Series(a =>
        {
            a[22] = B(22, 104.5, 105.0, 104, 104.5, 150, 50);                                     // poprzedni szczyt, wysoka CVD
            for (var i = 23; i <= 28; i++) a[i] = B(i, 103.5, 104, 103, 104, 40, 60);            // CVD spada
            a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 50, 55);
        });
        var mk = FlowTape.Signal(q, 29, 0, [Z(105, 106)], S());
        Assert.NotNull(mk); Assert.Equal("DIV", mk!.Text);
        // szczyt poniżej poprzedniego = brak dywergencji
        var low = Series(a => { a[22] = B(22, 104.5, 105.8, 104, 104.5, 150, 50); for (var i = 23; i <= 28; i++) a[i] = B(i, 103.5, 104, 103, 104, 40, 60); });
        Assert.Null(FlowTape.Signal(low, 29, 0, [Z(105, 106)], S()));
    }

    [Fact]
    public void Exhaustion_Is_A_New_Five_Bar_Extreme_With_Almost_Nothing_Traded_At_The_Extreme_Tick()
    {
        var thin = Series(_ => { }, t => t == T0 + 29 * 60 ? Fp(t, 5) : null);                    // 5 <= 0.15 x 100
        var mk = FlowTape.Signal(thin, 29, 0, [Z(105, 106)], S());
        Assert.NotNull(mk); Assert.Equal("EXH", mk!.Text);
        var heavy = Series(_ => { }, t => t == T0 + 29 * 60 ? Fp(t, 60) : null);
        Assert.Null(FlowTape.Signal(heavy, 29, 0, [Z(105, 106)], S()));
    }

    [Fact]
    public void Signals_Needed_On_One_Bar_Is_Respected()
    {
        var q = Series(a => a[29] = B(29, 104.5, 105.5, 103.5, 103.8, 150, 50), t => t == T0 + 29 * 60 ? Fp(t, 5) : null);       // ABS + EXH
        var two = FlowTape.Signal(q, 29, 0, [Z(105, 106)], S(2));
        Assert.NotNull(two); Assert.Equal("EXH+ABS", two!.Text);
        Assert.Null(FlowTape.Signal(q, 29, 0, [Z(105, 106)], S(3)));
    }

    [Fact]
    public void Bar_Must_Reach_The_Zone_And_Close_Back_Out_Of_It()
    {
        var abs = (double close, double high) => Series(a => a[29] = B(29, 104.5, high, 103.5, close, 150, 50));
        Assert.NotNull(FlowTape.Signal(abs(103.8, 105.5), 29, 0, [Z(105, 106)], S()));        // dotknęła i wróciła
        Assert.Null(FlowTape.Signal(abs(105.4, 105.5), 29, 0, [Z(105, 106)], S()));          // zamknęła się w strefie
        Assert.Null(FlowTape.Signal(abs(103.8, 104.9), 29, 0, [Z(105, 106)], S()));          // nie sięgnęła
    }

    [Fact]
    public void Wide_And_Travel_Zones_Count_Only_At_The_Far_Edge()
    {
        var shallow = Series(a => a[29] = B(29, 104.5, 108, 103.5, 104.8, 150, 50));
        Assert.NotNull(FlowTape.Signal(shallow, 29, 0, [Z(105, 115)], S()));                  // wąska strefa: wystarczy wejście
        Assert.Null(FlowTape.Signal(shallow, 29, 0, [Z(105, 115, 3, travel: true)], S()));     // single prints: tylko górne EdgePts (109-115), świeca doszła do 108
        var wide = Series(a => a[29] = B(29, 104.5, 110, 103.5, 104.8, 150, 50));
        Assert.Null(FlowTape.Signal(wide, 29, 0, [Z(100, 130)], S()));                         // szeroka (30 > 25): krawędź 124-130
        var edge = Series(a => a[29] = B(29, 104.5, 126, 103.5, 104.8, 150, 50));
        Assert.NotNull(FlowTape.Signal(edge, 29, 0, [Z(100, 130)], S()));
    }

    [Fact]
    public void Support_Test_Mirrors_Resistance_And_Only_Starred_Zones_Qualify()
    {
        var q = Series(a => { a[28] = B(28, 96.2, 96.5, 96, 96, 55, 45); a[29] = B(29, 95.5, 96.5, 94.5, 96.2, 50, 150); });
        var mk = FlowTape.Signal(q, 29, 0, [Z(94, 95)], S());
        Assert.NotNull(mk); Assert.Equal(1, mk!.Dir); Assert.Equal(94.5, mk.Price); Assert.Equal("ABS", mk.Text);
        var s = new FlowMapSettings { AlertStars = 3, ExtremeStars = 2 };
        var ext = Z(94, 95, 2); ext.Why.Add("PDL");
        var plain = Z(90, 91, 2);
        Assert.Equal([ext], FlowTape.Qualifying([ext, plain, Z(80, 81, 3)], s).Where(z => z == ext));
        Assert.Equal(2, FlowTape.Qualifying([ext, plain, Z(80, 81, 3)], s).Count);
    }

    // ───────────── miernik ─────────────
    private static FlowSeries Trend(bool moving)
    {
        var a = new M1Bar[100]; var px = 100.0;
        for (var i = 0; i < 95; i++) { a[i] = B(i, px, px + 0.15, px - 0.05, px + 0.1, 55, 45); px += 0.1; }
        for (var i = 95; i < 100; i++)
        {
            var c = moving ? px + 0.5 : px + 0.0;
            a[i] = B(i, px, Math.Max(px, c), Math.Min(px, c) - (moving ? 0 : 0.05), c, 80, 50);       // delta +30 na minutę
            px = c;
        }
        return FlowSeries.From(a, _ => null);
    }

    [Fact]
    public void Meter_Scores_Effort_Result_Hold_And_Cvd_With_Price()
    {
        var m = FlowTape.Meter(Trend(true), 99, new FlowMapSettings())!;
        Assert.Equal(1, m.Side); Assert.Equal(5, m.N);
        Assert.True(m.Effort); Assert.True(m.Result); Assert.True(m.Hold); Assert.True(m.Cvd);
        Assert.Equal(4, m.Score); Assert.False(m.Absorbed); Assert.Equal("BUY 4/4", m.Label);
    }

    [Fact]
    public void Meter_Calls_Heavy_Delta_Without_Price_Response_Absorbed()
    {
        var m = FlowTape.Meter(Trend(false), 99, new FlowMapSettings())!;
        Assert.True(m.Effort); Assert.True(m.Absorbed); Assert.False(m.Result); Assert.True(m.Score < 4);
        Assert.Contains("absorbed", m.Label);
    }

    [Fact]
    public void Meter_Needs_History_And_Uses_Only_The_Bars_Up_To_The_Given_One()
    {
        var q = Trend(true);
        Assert.Null(FlowTape.Meter(q, 60, new FlowMapSettings()));                                  // i0 < 70
        var s5 = FlowTape.Meter(q, 99, new FlowMapSettings { MeterBars = 5 })!;
        var s9 = FlowTape.Meter(q, 99, new FlowMapSettings { MeterBars = 9 })!;
        Assert.Equal(5, s5.N); Assert.Equal(9, s9.N); Assert.Equal(q.Time[99], s5.EndTime);
        Assert.Equal(q.Time[90], FlowTape.Meter(q, 90, new FlowMapSettings())!.EndTime);
    }

    // ───────────── silne flipy ─────────────
    private static readonly long Day0 = new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    private const int EtOff = -4 * 3600;

    private static long Us(int etH, int etM, int sec, int ms = 0) => (Day0 + (etH * 3600L + etM * 60 + sec) - EtOff) * 1_000_000L + ms * 1000L;

    private static TickDay Ticks(params (long Us, double Px, long Vol, byte Side)[] t)
        => new(t.Select(x => x.Us).ToArray(), t.Select(x => x.Px).ToArray(), t.Select(x => x.Vol).ToArray(), t.Select(x => x.Side).ToArray(), t.Length);

    private static FlowFlipScan Scan(TickDay td, long toUs, int pct = 85, int min = 100)
    {
        var sc = new FlowFlipScan(); sc.Reset(td, pct, min); sc.Advance(Us(9, 0, 0), toUs, EtOff); return sc;
    }

    private static List<(long, double, long, byte)> BuySellRun(int h, int m, int sec0, int n, long vol, byte side, double px)
    {
        var l = new List<(long, double, long, byte)>();
        for (var i = 0; i < n; i++) l.Add((Us(h, m, sec0 + i), px, vol, side));
        return l;
    }

    private static TickDay FlipDay(int sellVol, int buyVol, int etH = 10, double afterPx = 100)
    {
        var l = BuySellRun(9, 40, 0, 5, 30, TickDay.AggrBuy, 100);                                      // pierwszy silny stan: kupujący (jeszcze nie flip)
        if (buyVol > 0) l.Add((Us(etH, 0, 0), 100, buyVol, TickDay.AggrBuy));
        l.AddRange(BuySellRun(etH, 0, 1, 4, sellVol / 4, TickDay.AggrSell, 100));                        // sprzedaż w 4 transakcjach
        l.Add((Us(etH, 0, 6), afterPx, 1, TickDay.AggrSell));
        return Ticks([.. l.OrderBy(x => x.Item1)]);
    }

    [Fact]
    public void Strong_Flip_Needs_The_One_Sided_Share_And_The_Contract_Minimum()
    {
        var all = Us(11, 0, 0);
        var f = Scan(FlipDay(200, 0), all).Flips;
        Assert.Single(f); Assert.Equal(-1, f[0].Dir); Assert.Equal(100, f[0].Pct); Assert.Equal(100, f[0].Cts);      // przy pierwszej transakcji, która daje 100 kontraktów
        Assert.Empty(Scan(FlipDay(200, 50), all).Flips);                                              // 80% sprzedających < 85%
        Assert.Empty(Scan(FlipDay(80, 0), all).Flips);                                                // 80 kontraktów < 100
        Assert.Single(Scan(FlipDay(80, 0), all, min: 60).Flips);                                      // niższy próg
        Assert.Single(Scan(FlipDay(200, 50), all, pct: 75).Flips);
    }

    [Fact]
    public void First_Strong_State_Is_Not_A_Flip_And_Only_The_Morning_Window_Counts()
    {
        var onlyBuys = Ticks([.. BuySellRun(9, 40, 0, 5, 30, TickDay.AggrBuy, 100)]);
        Assert.Empty(Scan(onlyBuys, Us(11, 0, 0)).Flips);
        Assert.Empty(Scan(FlipDay(200, 0, etH: 12), Us(13, 0, 0)).Flips);                            // 12:00 jest już poza oknem 09:30-12:00
        var early = Ticks([.. BuySellRun(9, 10, 0, 5, 30, TickDay.AggrBuy, 100), .. BuySellRun(9, 20, 0, 4, 50, TickDay.AggrSell, 100)]);
        Assert.Empty(Scan(early, Us(11, 0, 0)).Flips);                                                // 09:20 przed 09:30
    }

    [Fact]
    public void Flips_Appear_Only_Once_Their_Window_Is_At_Or_Before_The_Cursor_And_Rewind_Rescans()
    {
        var td = FlipDay(200, 0);
        var sc = new FlowFlipScan(); sc.Reset(td, 85, 100);
        sc.Advance(Us(9, 0, 0), Us(10, 0, 1, 500), EtOff);                                            // do 10:00:01.5: sprzedaż 50 kontraktów — za mało
        Assert.Empty(sc.Flips);
        sc.Advance(Us(9, 0, 0), Us(10, 0, 2, 500), EtOff);                                            // do 10:00:02.5: pełne 100 kontraktów
        Assert.Single(sc.Flips); Assert.True(sc.Flips[0].TimeUs <= Us(10, 0, 2, 500));
        Assert.True(sc.CanAdvanceTo(Us(10, 5, 0))); Assert.False(sc.CanAdvanceTo(Us(9, 50, 0)));       // cofnięcie wymaga nowego skanu
        sc.Reset(td, 85, 100); sc.Advance(Us(9, 0, 0), Us(9, 50, 0), EtOff);
        Assert.Empty(sc.Flips);
        Assert.Equal(0, sc.TapeAt(Us(9, 50, 0)).Buy);                                                 // okno 10 s przed 09:50 jest puste
        Assert.Equal(150, sc.TapeAt(Us(9, 40, 5)).Buy);
    }

    [Fact]
    public void Paper_Result_Enters_On_The_Next_Trade_Stops_At_15_And_Costs_One_Point()
    {
        var td = Ticks([.. BuySellRun(9, 40, 0, 5, 30, TickDay.AggrBuy, 100), (Us(10, 0, 0), 100, 100, TickDay.AggrSell), (Us(10, 0, 5), 99.0, 1, TickDay.AggrSell), (Us(10, 0, 9), 115.0, 1, TickDay.AggrSell)]);
        var sc = Scan(td, Us(10, 0, 6));
        var f = Assert.Single(sc.Flips);
        Assert.Equal(-1, f.Dir); Assert.True(f.In); Assert.False(f.Done); Assert.Equal(99.0, f.Entry);   // wejście na kolejnej transakcji, nie na tej, która zrobiła flip
        Assert.Equal(-1.0, f.Result);                                                                  // trwa: 0 pkt minus 1 pkt kosztu
        sc.Advance(Us(9, 0, 0), Us(10, 0, 10), EtOff);
        Assert.True(f.Done); Assert.Equal(115.0, f.Exit); Assert.Equal(-17.0, f.Pts);                  // short, cena +16 pkt przeciw: stop 15 + 1 pkt kosztu
    }

    // ───────────── trener planu ─────────────
    private static (List<int> M, List<double> H, List<double> L, List<double> C) Bars() => ([], [], [], []);

    private static void Five(ref int min, (List<int> M, List<double> H, List<double> L, List<double> C) b, double hi, double lo, double close)
    {
        for (var k = 0; k < 5; k++) { b.M.Add(min + k); b.H.Add(hi); b.L.Add(lo); b.C.Add(close); }
        min += 5;
    }

    private static readonly FlowPlanCfg LongCfg = new(100, 104, 130, 150, 0, 0, 0, 570, 720, 150, 10, 2, 2);
    private static readonly FlowPlanCfg ShortCfg = new(0, 0, 0, 0, 200, 170, 150, 570, 720, 150, 10, 2, 2);

    private static string P(double v) => v.ToString("0");

    [Fact]
    public void Long_Plan_Arms_On_A_Close_Above_The_Zone_Needs_A_Holding_Pullback_And_Goes_On_The_Close_Back_Above()
    {
        var b = Bars(); var min = 570;
        Five(ref min, b, 107, 105, 107);                                                              // zamknięcie 107 > 104+2: uzbrojony
        var s1 = FlowPlan.Run(b.M, b.H, b.L, b.C, LongCfg);
        Assert.Equal(1, s1.LS); Assert.Equal(0, s1.Dir);
        Five(ref min, b, 106, 103, 105);                                                              // cofnięcie w strefę
        var s2 = FlowPlan.Run(b.M, b.H, b.L, b.C, LongCfg);
        Assert.Equal(2, s2.LS); Assert.Equal(0, s2.Dir);
        var wait = FlowPlan.Describe(s2, LongCfg, true, 580, 105, 0, 0, 0, P);
        Assert.Equal("Wait", wait.Tag); Assert.Contains("back above 106", wait.Why);
        Five(ref min, b, 109, 106.5, 108);                                                            // zamknięcie z powrotem nad strefą
        var s3 = FlowPlan.Run(b.M, b.H, b.L, b.C, LongCfg);
        Assert.Equal(1, s3.Dir); Assert.Equal(108, s3.Entry); Assert.Equal(90, s3.Stop);              // pullback 103, strefa 100 → 100 - 10
        Assert.Equal(585, s3.GoMin);
        Assert.Equal("Go", FlowPlan.Describe(s3, LongCfg, true, 586, 108, 0, 0, 0, P).Tag);
        var hold = FlowPlan.Describe(s3, LongCfg, true, 590, 109, 1, 108.25, 1, P);
        Assert.Equal("Hold", hold.Tag); Assert.Equal(108.25, hold.Entry); Assert.Equal(130, hold.Next);
        Assert.Equal("Off plan", FlowPlan.Describe(s3, LongCfg, true, 590, 109, -1, 108, 1, P).Tag);
        Assert.Equal("Wait", FlowPlan.Describe(s3, LongCfg, true, 592, 109, 0, 0, 1, P).Tag);          // plan odjechał bez Ciebie
        Five(ref min, b, 131, 109, 130);                                                              // T1 i potem T2
        Five(ref min, b, 151, 130, 150);
        var s4 = FlowPlan.Run(b.M, b.H, b.L, b.C, LongCfg);
        Assert.Equal(0, s4.Dir); Assert.Equal("T2", s4.How); Assert.Equal(1, s4.Done); Assert.Equal((130 - 108 + 150 - 108) / 2.0, s4.LastPts);
    }

    [Fact]
    public void Long_Stop_Starts_A_Cooling_Period_And_Marks_The_Side_Used()
    {
        var b = Bars(); var min = 570;
        Five(ref min, b, 107, 105, 107); Five(ref min, b, 106, 103, 105); Five(ref min, b, 109, 106.5, 108);
        Five(ref min, b, 108, 85, 95);                                                                // stop 90 trafiony
        var s = FlowPlan.Run(b.M, b.H, b.L, b.C, LongCfg);
        Assert.Equal(0, s.Dir); Assert.Equal("STOPPED", s.How); Assert.Equal(9, s.LS); Assert.True(s.CoolUntil > 590);
        Assert.Contains("Cooling off", FlowPlan.Describe(s, LongCfg, true, 592, 95, 0, 0, 1, P).Why);
    }

    [Fact]
    public void Short_Plan_Arms_Below_The_Trigger_Needs_A_Failing_Rally_And_Goes_On_The_Close_Back_Below()
    {
        var b = Bars(); var min = 570;
        Five(ref min, b, 197, 190, 196);                                                              // 196 < 200-2: uzbrojony
        Assert.Equal(1, FlowPlan.Run(b.M, b.H, b.L, b.C, ShortCfg).SS);
        Five(ref min, b, 199, 195, 199);                                                              // rajd do wyzwalacza
        Assert.Equal(2, FlowPlan.Run(b.M, b.H, b.L, b.C, ShortCfg).SS);
        Five(ref min, b, 197, 193, 195);                                                              // zamknięcie z powrotem pod: Go short
        var s = FlowPlan.Run(b.M, b.H, b.L, b.C, ShortCfg);
        Assert.Equal(-1, s.Dir); Assert.Equal(195, s.Entry); Assert.Equal(209, s.Stop);               // szczyt rajdu 199 + 10
        var go = FlowPlan.Describe(s, ShortCfg, true, 586, 195, 0, 0, 0, P);
        Assert.Equal("Go", go.Tag); Assert.Contains("$28", go.Why);                                    // 14 pkt x 2 $
        Assert.Equal("Hold", FlowPlan.Describe(s, ShortCfg, true, 590, 194, -1, 195, 1, P).Tag);
        Assert.Equal("Off plan", FlowPlan.Describe(s, ShortCfg, true, 590, 194, 1, 195, 1, P).Tag);
    }

    [Fact]
    public void Coach_States_Before_Window_After_Window_Without_Plan_And_When_Trades_Are_Used()
    {
        var empty = new FlowPlanOut();
        Assert.Equal("No plan", FlowPlan.Describe(empty, LongCfg, false, 600, 100, 0, 0, 0, P).Tag);
        var pre = FlowPlan.Describe(empty, LongCfg, true, 540, 100, 0, 0, 0, P);
        Assert.Equal("Wait", pre.Tag); Assert.Contains("09:30", pre.Why);
        Assert.Equal("Wait", FlowPlan.Describe(empty, LongCfg, true, 1100, 100, 0, 0, 0, P).Tag);      // wieczór = już przed następnym oknem
        Assert.Equal("Done", FlowPlan.Describe(empty, LongCfg, true, 725, 100, 0, 0, 0, P).Tag);
        Assert.Equal("Done", FlowPlan.Describe(empty, LongCfg, true, 600, 100, 0, 0, 2, P).Tag);
        Assert.Equal("Off plan", FlowPlan.Describe(empty, LongCfg, true, 600, 100, 1, 100, 0, P).Tag);  // jesteś w pozycji, planu brak
    }
}
