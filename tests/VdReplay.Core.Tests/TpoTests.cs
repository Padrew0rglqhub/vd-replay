using System.Text.Json;
using VdReplay.Core.Charting;
using VdReplay.Core.Tpo;

namespace VdReplay.Core.Tests;

/// <summary>Model TPO (§7.1.6–7.1.9): litery, flagi, migrating POC, POC, MidPoint, VA (remis → oba), Singles, RF, IB, TPO Up/Down, korekta kroku, Overloaded, układ profili.</summary>
public class TpoTests
{
    private static readonly Instrument One = new("T1", "T1", new(9, 30, 0), new(16, 0, 0), TickSize: 1);

    private static Candle K(long t, double o, double h, double l, double c, long v = 10) => new() { Time = t, Open = o, High = h, Low = l, Close = c, Volume = v };

    /// <summary>Czas ścienny Nowego Jorku → sekundy epoki UTC.</summary>
    private static long Ny(int y, int mo, int d, int h, int mi = 0) =>
        (long)(TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified), MarketTime.NewYork) - MarketTime.Epoch).TotalSeconds;

    // Profil wzorcowy (tick 1, krok 1), świece co 30 min:
    //  A: O10 H12 L10 C11 → 10,11,12   B: O11 H13 L11 C13 → 11,12,13   C: O13 H13 L9 C9 → 9..13
    //  wiersze: 9:[C] 10:[A,C] 11:[A,B,C] 12:[A,B,C] 13:[B,C]
    private static Candle[] Sample() => [K(0, 10, 12, 10, 11), K(1800, 11, 13, 11, 13), K(3600, 13, 13, 9, 9)];
    private static TpoProfile SampleProfile(int va = 70) => TpoProfile.Build(Sample(), 0, 2, 1, 1, va, 3600);

    private static string Letters(TpoProfile p, int lvl) => string.Concat(p.Row(lvl)!.Select(l => l.Char));

    [Fact]
    public void Letters_One_Per_Level_Per_Bar_With_Alphabet()
    {
        var p = SampleProfile();
        Assert.Equal((9, 13), (p.MinLvl, p.MaxLvl));
        Assert.Equal("C", Letters(p, 9)); Assert.Equal("AC", Letters(p, 10)); Assert.Equal("ABC", Letters(p, 11)); Assert.Equal("ABC", Letters(p, 12)); Assert.Equal("BC", Letters(p, 13));
        Assert.Equal(11, p.Tpo);
        Assert.Equal(3, p.BaseWidth);
        Assert.Equal(TpoDir.Down, p.Row(9)![0].Dir);      // C: open 13 > close 9
        Assert.Equal(TpoDir.Up, p.Row(11)![0].Dir);       // A: close 11 > open 10
    }

    [Fact]
    public void Alphabet_Wraps_After_52_And_Start_Letter_Shifts()
    {
        var c = Enumerable.Range(0, 54).Select(i => K(i * 60, 10, 10, 10, 10)).ToArray();
        var p = TpoProfile.Build(c, 0, 53, 1, 1, 70, 0);
        var row = Letters(p, 10);
        Assert.Equal('z', row[51]); Assert.Equal('A', row[52]); Assert.Equal('B', row[53]);
        var q = TpoProfile.Build(Sample(), 0, 2, 1, 1, 70, 0, startLetter: 51);
        Assert.Equal("zB", Letters(q, 10));    // świeca 1 = z, świeca 3 = (51+2) mod 52 = B
    }

    [Fact]
    public void Letter_Flags_Open_Close_Halfback()
    {
        var p = SampleProfile();
        TpoLetterType T(int lvl, char ch) => p.Row(lvl)!.First(l => l.Char == ch).Type;
        Assert.Equal(TpoLetterType.OpenOfProfile | TpoLetterType.OpenOfBar, T(10, 'A'));
        Assert.Equal(TpoLetterType.CloseOfBar | TpoLetterType.Halfback, T(11, 'A'));   // close 11 i środek (12+10)/2 = 11
        Assert.Equal(TpoLetterType.OpenOfBar, T(11, 'B'));
        Assert.Equal(TpoLetterType.Halfback, T(12, 'B'));
        Assert.Equal(TpoLetterType.CloseOfBar, T(13, 'B'));
        Assert.Equal(TpoLetterType.CloseOfProfile | TpoLetterType.CloseOfBar, T(9, 'C'));
        Assert.Equal(TpoLetterType.OpenOfBar, T(13, 'C'));
        Assert.Equal(TpoLetterType.Halfback, T(11, 'C'));
        Assert.Equal(TpoLetterType.None, T(12, 'A'));
    }

    [Fact]
    public void Poc_Mid_ValueArea_TpoUpDown()
    {
        var p = SampleProfile();
        Assert.Equal(11, p.MidLvl);                 // round((13+9)/2)
        Assert.Equal(11, p.PocLvl);                 // 11 i 12 po 3 litery → bliżej środka
        Assert.Equal(3, p.PocCount);
        // VA 70 %: cel round(11·0,7) = 8; POC 3 → +12 (3 > 2) = 6 → remis 13 (2) i 10 (2) → oba = 10 ≥ 8
        Assert.True(p.HasVa);
        Assert.Equal((13, 10), (p.VahLvl, p.ValLvl));
        Assert.Equal(3, p.VaRange);
        Assert.Equal(5, p.TpoUp);                   // 12 (3) + 13 (2)
        Assert.Equal(3, p.TpoDown);                 // 10 (2) + 9 (1)
        Assert.Equal(4, p.Range);
        Assert.Equal(TpoDir.Down, p.Direction);     // open 10, close 9
        Assert.Equal((10.0, 9.0), (p.Open, p.Close));
    }

    [Fact]
    public void Poc_Tie_Equal_Distance_Takes_Lower_Price_And_Gaps_Are_Skipped_In_Va()
    {
        // wiersze 10 i 12 po jednej literze, 11 pusty (luka) → środek 11, remis odległości → niższa cena
        var p = TpoProfile.Build([K(0, 10, 10, 10, 10), K(60, 12, 12, 12, 12)], 0, 1, 1, 1, 70, 0);
        Assert.Equal(11, p.MidLvl);
        Assert.Equal(10, p.PocLvl);
        Assert.Equal(0, p.RowCount(11));
        Assert.Equal((10, 10), (p.VahLvl, p.ValLvl));  // cel round(1,4) = 1 → sam POC
    }

    [Theory]
    [InlineData(new[] { 1, 2, 5, 2, 1 }, 2, 9, 1, 3)]     // remis sąsiadów → oba naraz
    [InlineData(new[] { 3, 1, 4, 2 }, 2, 8, 0, 3)]        // większy sąsiad; poza listą = 0
    [InlineData(new[] { 4 }, 0, 4, 0, 0)]
    public void ValueArea_Algorithm(int[] counts, int poc, int target, int up, int down)
    {
        var va = TpoProfile.ValueArea(counts, poc, target);
        Assert.True(va.Ok);
        Assert.Equal((up, down), (va.Up, va.Down));
    }

    [Fact]
    public void ValueArea_Percent_100_Takes_Whole_Profile()
    {
        var p = SampleProfile(100);
        Assert.Equal((13, 9), (p.VahLvl, p.ValLvl));
    }

    [Fact]
    public void Single_Prints_Inside_Profile_Only_First_Price_Of_Run()
    {
        // A,B: 10–11; C: 11–15; D: 15–16 → 12,13,14 po jednej literze między wierszami z >1 literą; 16 (brzeg) się nie liczy
        Candle[] c = [K(0, 10, 11, 10, 11), K(60, 10, 11, 10, 11), K(120, 11, 15, 11, 15), K(180, 15, 16, 15, 16)];
        var p = TpoProfile.Build(c, 0, 3, 1, 1, 70, 0);
        Assert.Equal(TpoDir.Up, p.Direction);
        Assert.Equal(new[] { 12 }, p.Singles);                       // profil Up: rosnąco → pierwsza cena ciągu = najniższa
        Assert.Equal(new[] { 14 }, TpoProfile.SinglePrints([16, 15, 14, 13, 12, 11, 10], p.RowCount));   // Down: malejąco → najwyższa
        Assert.Equal(new[] { 12, 14 }, TpoProfile.SinglePrints([10, 11, 12, 13, 14, 15], l => l switch { 10 or 11 or 13 or 15 => 2, _ => 1 }));
    }

    [Fact]
    public void Rotation_Factor()
    {
        // B: H 13>12 +1, L 11>10 +1; C: H równe 0, L 9<11 −1 → 1
        Assert.Equal(1, SampleProfile().Rf);
    }

    [Fact]
    public void Initial_Balance_First_Hour()
    {
        var p = SampleProfile();   // IB 3600 s: świece 0 i 1800 (3600 − 0 nie jest < 3600)
        Assert.True(p.HasIb);
        Assert.Equal(2, p.IbBars);
        Assert.Equal((13.0, 10.0), (p.IbHigh, p.IbLow));
        Assert.Equal(3, p.IbRange);
        Assert.Equal(11.5, p.IbMid);
        Assert.Equal(20, p.IbVolume);
    }

    [Fact]
    public void Migrating_Poc_After_Each_Bar()
    {
        var p = SampleProfile();
        // po A: 10,11,12 po 1 → środek 11; po B: 11 i 12 po 2, środek round(11,5) = 12 → 12; po C: POC 11
        Assert.Equal(new[] { 11, 12, 11 }, p.MigratingPoc);
        Assert.True(p.Row(11)!.First(l => l.Char == 'A').MigPoc);
        Assert.True(p.Row(12)!.First(l => l.Char == 'B').MigPoc);
        Assert.True(p.Row(11)!.First(l => l.Char == 'C').MigPoc);
        Assert.False(p.Row(12)!.First(l => l.Char == 'C').MigPoc);
    }

    [Fact]
    public void Step_Rounds_Prices_To_Multiples()
    {
        // krok 2 (tick 0,25 → 0,5): 10,1 → 10,0; 11,4 → 11,5
        var p = TpoProfile.Build([K(0, 10.1, 11.4, 10.1, 11.4)], 0, 0, 0.25, 2, 70, 0);
        Assert.Equal(0.5, p.Inc);
        Assert.Equal((20, 23), (p.MinLvl, p.MaxLvl));
        Assert.Equal(4, p.Tpo);
    }

    [Theory]
    [InlineData(1600, 1, 100)]   // 1600 → 160 (×10) → 16 (×100)
    [InlineData(16, 100, 100)]   // A<50 i krok>1: 1600 przy kroku 1 → znów 100
    [InlineData(120, 1, 1)]
    [InlineData(30, 4, 1)]       // 30·4 = 120 przy kroku 1
    [InlineData(151, 1, 10)]
    public void Auto_Step_Correction(double a, int step, int expected) => Assert.Equal(expected, TpoBuilder.CorrectStep(a, step));

    [Fact]
    public void Overloaded_Profile_Stops()
    {
        var p = TpoProfile.Build([K(0, 0, 6000, 0, 6000)], 0, 0, 1, 1, 70, 0);
        Assert.True(p.Overloaded);
    }

    [Fact]
    public void Width_By_State()
    {
        var p = SampleProfile();
        Assert.Equal(3, p.WidthCells);
        p.State = TpoState.Split; Assert.Equal(3, p.WidthCells);
        p.State = TpoState.StandardAndSplit; Assert.Equal(7, p.WidthCells);
        p.State = TpoState.SplitAndStandard; Assert.Equal(7, p.WidthCells);
    }

    // ───────────────────────── kolory ─────────────────────────
    private static readonly (byte, byte, byte)[] Stops = [(255, 2, 0), (254, 203, 0), (217, 254, 0), (108, 255, 61), (0, 224, 199), (0, 3, 255)];

    [Fact]
    public void Heat_Gradient_Five_Segments()
    {
        Assert.Equal(((byte)255, (byte)2, (byte)0), TpoPainter.Heat(0, Stops));
        Assert.Equal(((byte)254, (byte)203, (byte)0), TpoPainter.Heat(0.2, Stops));
        Assert.Equal(((byte)0, (byte)3, (byte)255), TpoPainter.Heat(1, Stops));
        Assert.Equal(((byte)236, (byte)229, (byte)0), TpoPainter.Heat(0.3, Stops));   // połowa między pomarańczowym a żółto-zielonym
    }

    [Fact]
    public void Painter_Order_Of_Overrides()
    {
        var s = new TpoSettings();   // HeatMap, POC Final, Midpoint, IB Area
        var p = SampleProfile();
        TpoPaint At(int lvl, char ch) => TpoPainter.Resolve(s, p, lvl, p.Row(lvl)!.First(l => l.Char == ch));
        Assert.Equal(TpoPaintRole.Ib, At(10, 'A').Role);             // A w oknie IB
        Assert.Equal(TpoPaintRole.Heat, At(10, 'C').Role);
        Assert.Equal(2.0 / 3, At(10, 'C').Heat, 6);                  // indeks świecy / liczba świec
        Assert.Equal(TpoPaintRole.PocFinal, At(11, 'A').Role);       // POC (11) nadpisuje IB i Midpoint
        Assert.True(At(9, 'C').Shadow);                              // poza VA [10,13] → cień
        Assert.False(At(10, 'C').Shadow);
        s.Poc = TpoPoc.None;
        Assert.Equal(TpoPaintRole.Midpoint, At(11, 'C').Role);
        s.OutOfVa = TpoOutOfVa.CustomColor;
        Assert.Equal(TpoPaintRole.OutOfVa, At(9, 'C').Role);
        s.Coloring = TpoColoring.UpDownBars; s.ShowIb = false; s.ShowMidpoint = false;
        Assert.Equal(TpoPaintRole.Up, At(12, 'A').Role);
        Assert.Equal(TpoPaintRole.Down, At(12, 'C').Role);
        s.Coloring = TpoColoring.UpDownProfile;
        Assert.Equal(TpoPaintRole.Down, At(12, 'A').Role);
        s.Poc = TpoPoc.Migrating;
        Assert.Equal(TpoPaintRole.PocMigrating, At(12, 'B').Role);
        s.CloseMarker = TpoMarker.LetterBack;
        Assert.Equal(TpoPaintRole.CloseMarker, At(9, 'C').Role);
        s.EachBar = TpoEachBar.Halfback; s.EachBarType = TpoEachBarType.LetterBack;
        Assert.Equal(TpoPaintRole.EachHalf, At(12, 'B').Role);
    }

    // ───────────────────────── walidacja i zapis ─────────────────────────
    [Fact]
    public void Aggregation_Validation_Messages()
    {
        Assert.Null(TpoSettings.ValidateAggregation(30, TpoPeriod.Minute, 1, TpoPeriod.Day));
        Assert.Equal("Incorrect parameters: build from should be less than the profile.", TpoSettings.ValidateAggregation(2, TpoPeriod.Hour, 30, TpoPeriod.Minute));
        Assert.Equal("Incorrect parameters: build from should be a multiple of the profile.", TpoSettings.ValidateAggregation(7, TpoPeriod.Minute, 1, TpoPeriod.Hour));
        Assert.Null(TpoSettings.ValidateAggregation(1, TpoPeriod.Day, 1, TpoPeriod.Week));
        Assert.Equal(ChartInterval.M30, new TpoSettings().BuildInterval);
    }

    [Fact]
    public void Settings_Defaults_And_Json_Roundtrip()
    {
        var s = new TpoSettings();
        Assert.Equal((TpoDisplay.Boxes, TpoColoring.HeatMap, TpoPoc.Final, TpoMarker.ArrowOutside, 70), (s.Display, s.Coloring, s.Poc, s.OpenMarker, s.ValueAreaPercent));
        Assert.Equal(new[] { 50, 100, 200, 300 }, s.IbExtensions.Select(e => e.Value));
        Assert.Equal(new[] { TpoStat.Tpo, TpoStat.Vah, TpoStat.Val, TpoStat.Poc, TpoStat.Rf }, s.StatColumns);
        s.Coloring = TpoColoring.SingleColor; s.PocLine.Mode = TpoLines.Ray; s.StatColumns.Add(TpoStat.IbRange);
        var back = JsonSerializer.Deserialize<TpoSettings>(JsonSerializer.Serialize(s))!;
        back.Normalize();
        Assert.Equal(TpoColoring.SingleColor, back.Coloring);
        Assert.Equal(TpoLines.Ray, back.PocLine.Mode);
        Assert.Contains(TpoStat.IbRange, back.StatColumns);
        var old = JsonSerializer.Deserialize<TpoSettings>("{\"Display\":0}")!;
        old.Normalize();
        Assert.Equal(TpoDisplay.Letters, old.Display);
        Assert.Equal(LineKind.Dot, old.IbMidLine.Style);
        var bad = new TpoSettings { BuildValue = 7, ProfileValue = 1, ProfilePeriod = TpoPeriod.Hour };
        bad.Normalize();
        Assert.Equal((30, TpoPeriod.Minute, 1, TpoPeriod.Day), (bad.BuildValue, bad.BuildPeriod, bad.ProfileValue, bad.ProfilePeriod));
    }

    // ───────────────────────── zegar profili ─────────────────────────
    [Fact]
    public void Clock_Eth_Day_From_18_Ny_And_Split_Sessions()
    {
        var s = new TpoSettings();
        var clk = new TpoClock(s, SessionMode.Eth, One);
        Assert.True(clk.TryKey(Ny(2026, 8, 19, 10, 0), out var f, out var t));
        Assert.Equal((Ny(2026, 8, 18, 18, 0), Ny(2026, 8, 19, 17, 0)), (f, t));
        Assert.True(clk.TryKey(Ny(2026, 8, 18, 19, 30), out f, out _));
        Assert.Equal(Ny(2026, 8, 18, 18, 0), f);                                     // wieczór = dzień następny
        s.SplitSessions = true;
        var sp = new TpoClock(s, SessionMode.Eth, One);
        Assert.True(sp.TryKey(Ny(2026, 8, 19, 3, 0), out f, out t));
        Assert.Equal((Ny(2026, 8, 18, 18, 0), Ny(2026, 8, 19, 9, 30)), (f, t));     // noc
        Assert.True(sp.TryKey(Ny(2026, 8, 19, 9, 30), out f, out t));
        Assert.Equal((Ny(2026, 8, 19, 9, 30), Ny(2026, 8, 19, 16, 0)), (f, t));     // RTH
        Assert.False(sp.TryKey(Ny(2026, 8, 19, 16, 30), out _, out _));              // po zamknięciu RTH — poza sesjami
    }

    [Fact]
    public void Clock_Week_Month_Hours_And_History()
    {
        var s = new TpoSettings { ProfilePeriod = TpoPeriod.Week };
        var w = new TpoClock(s, SessionMode.Eth, One);
        Assert.True(w.TryKey(Ny(2026, 8, 19, 10, 0), out var f, out var t));     // środa
        Assert.Equal((Ny(2026, 8, 16, 18, 0), Ny(2026, 8, 21, 17, 0)), (f, t));  // niedziela 18:00 → piątek 17:00
        s.ProfilePeriod = TpoPeriod.Month;
        var m = new TpoClock(s, SessionMode.Eth, One);
        Assert.True(m.TryKey(Ny(2026, 8, 19, 10, 0), out f, out t));
        Assert.Equal((Ny(2026, 8, 2, 18, 0), Ny(2026, 8, 31, 17, 0)), (f, t));  // 1.08 to sobota → pierwszy dzień 3.08 (pon) od niedzieli 18:00; 31.08 = poniedziałek
    }

    [Fact]
    public void Clock_Rth_Hours()
    {
        var s = new TpoSettings { ProfileValue = 2, ProfilePeriod = TpoPeriod.Hour };
        var c = new TpoClock(s, SessionMode.Rth, One);
        Assert.True(c.TryKey(Ny(2026, 8, 19, 12, 0), out var f, out var t));
        Assert.Equal((Ny(2026, 8, 19, 11, 30), Ny(2026, 8, 19, 13, 30)), (f, t));
        Assert.True(c.TryKey(Ny(2026, 8, 19, 15, 45), out f, out t));
        Assert.Equal((Ny(2026, 8, 19, 15, 30), Ny(2026, 8, 19, 16, 0)), (f, t));   // ostatni kubełek ucięty na zamknięciu
        Assert.Equal(Ny(2026, 8, 17, 9, 30), c.HistoryStart(Ny(2026, 8, 19, 12, 0), 3));
        var e = new TpoClock(new TpoSettings(), SessionMode.Eth, One);
        Assert.Equal(Ny(2026, 8, 13, 18, 0), e.HistoryStart(Ny(2026, 8, 18, 10, 0), 3));   // wt, pn, pt (weekend pominięty)
    }

    // ───────────────────────── budowa w panelu ─────────────────────────
    /// <summary>Świece 30 min ETH dzień po dniu (18:00 NY → 17:00), ceny falujące.</summary>
    private static Candle[] Days(int days, int startDay = 17)
    {
        var res = new List<Candle>();
        for (var d = 0; d < days; d++)
        {
            var date = new DateTime(2026, 8, startDay).AddDays(d);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var start = Ny(date.Year, date.Month, date.Day, 18) - 86400;
            for (var k = 0; k < 46; k++)
            {
                var b = 100 + 10 * Math.Sin(k / 7.0) + d;
                res.Add(K(start + k * 1800, b, b + 3, b - 2, b + 1));
            }
        }
        return [.. res];
    }

    [Fact]
    public void Builder_One_Profile_Per_Trading_Day_And_No_Leak()
    {
        var c = Days(5);   // pn 17 – pt 21
        var b = new TpoBuilder();
        var s = new TpoSettings { UseCustomStep = true, CustomStep = 1 };
        var layout = new TpoLayout();
        b.Update(c, c.Length, s, SessionMode.Eth, One, layout);
        Assert.Equal(5, b.Profiles.Count);
        Assert.All(b.Profiles, p => Assert.Equal(46, p.Bars));
        // replay w połowie piątku: tylko świece do T
        var half = c.Length - 23;
        b.Update(c, half, s, SessionMode.Eth, One, layout);
        Assert.Equal(23, b.Profiles[^1].Bars);
        Assert.Equal(half - 1, b.Profiles[^1].Last);
        Assert.True(b.Profiles.All(p => p.Last < half));
    }

    [Fact]
    public void Builder_History_Days_And_Split_Sessions()
    {
        var c = Days(5);
        var b = new TpoBuilder();
        var s = new TpoSettings { HistoryDays = 2, UseCustomStep = true };
        b.Update(c, c.Length, s, SessionMode.Eth, One, new TpoLayout());
        Assert.Equal(2, b.Profiles.Count);
        s.HistoryDays = 10; s.SplitSessions = true;
        b.Update(c, c.Length, s, SessionMode.Eth, One, new TpoLayout());
        Assert.Equal(10, b.Profiles.Count);                       // noc + RTH każdego dnia
        Assert.Equal(31, b.Profiles[0].Bars);                     // 18:00 → 9:30 = 15,5 h
        Assert.Equal(13, b.Profiles[1].Bars);                     // 9:30 → 16:00
    }

    [Fact]
    public void Builder_Incremental_Keeps_Finished_Profiles()
    {
        var c = Days(3);
        var b = new TpoBuilder();
        var s = new TpoSettings { UseCustomStep = true };
        var layout = new TpoLayout();
        b.Update(c, c.Length - 10, s, SessionMode.Eth, One, layout);
        var v0 = b.Profiles[0].Version; var full = b.FullBuilds;
        // bieżąca świeca rośnie
        var live = (Candle[])c.Clone();
        live[c.Length - 11].High += 5;
        Assert.True(b.Update(live, c.Length - 10, s, SessionMode.Eth, One, layout));
        Assert.Equal(full, b.FullBuilds);
        Assert.Equal(v0, b.Profiles[0].Version);
        var lp = b.Profiles[^1];
        Assert.Equal(Enumerable.Range(lp.First, lp.Bars).Max(i => live[i].High), lp.High);
        Assert.Equal(c.Length - 11, lp.Last);
        // nowa świeca
        Assert.True(b.Update(live, c.Length - 9, s, SessionMode.Eth, One, layout));
        Assert.Equal(full, b.FullBuilds);
        Assert.False(b.Update(live, c.Length - 9, s, SessionMode.Eth, One, layout));   // bez zmian
        // cofnięcie (świeca przed ostatnią inna) → pełne przeliczenie
        b.Update(c, c.Length - 20, s, SessionMode.Eth, One, layout);
        Assert.Equal(full + 1, b.FullBuilds);
    }

    [Fact]
    public void Builder_Auto_Step_Written_To_Settings()
    {
        var c = Days(3);
        var s = new TpoSettings { CustomStep = 1 };
        var b = new TpoBuilder();
        b.Update(c, c.Length, s, SessionMode.Eth, One, new TpoLayout(), allowStepCorrection: true);
        Assert.Equal(1, b.Step);   // zakres ~25 ticków < 50 przy kroku 1 — bez zmian
        var big = c.Select(x => K(x.Time, x.Open * 100, x.High * 100, x.Low * 100, x.Close * 100)).ToArray();
        b.Update(big, big.Length, s, SessionMode.Eth, One, new TpoLayout(), allowStepCorrection: true);
        Assert.Equal(100, s.CustomStep);
        Assert.Equal(100, b.Step);
    }

    [Fact]
    public void Merge_Divide_Undo_Reset_And_Layout_Persistence()
    {
        var c = Days(5);
        var s = new TpoSettings { UseCustomStep = true };
        var layout = new TpoLayout();
        var b = new TpoBuilder();
        void Up() => b.Update(c, c.Length, s, SessionMode.Eth, One, layout);
        Up();
        Assert.Equal(-1, b.AllowMerge(0, right: false));
        Assert.True(b.Merge(1, right: true, layout, s, SessionMode.Eth));
        Up();
        Assert.Equal(4, b.Profiles.Count);
        Assert.Equal(92, b.Profiles[1].Bars);
        Assert.True(layout.Modified);
        Assert.True(b.AllowUndo(1));
        // podział w świecy 10 (continuous: druga część od litery K)
        Assert.False(b.AllowDivide(0, 0));
        Assert.True(b.Divide(0, 10, continuous: true, layout, s, SessionMode.Eth));
        Up();
        Assert.Equal(5, b.Profiles.Count);
        Assert.Equal(10, b.Profiles[0].Bars);
        Assert.Equal(10, b.Profiles[1].StartLetter);
        Assert.Equal('K', b.Profiles[1].Rows.SelectMany(r => r).First(l => l.Bar == 0).Char);
        // stan + POC ray zapisane w układzie, przeżywają zapis JSON i nową budowę
        b.SetState(2, TpoState.Split, layout, s, SessionMode.Eth);
        b.SetPocRay(2, true, layout, s, SessionMode.Eth);
        var back = JsonSerializer.Deserialize<TpoLayout>(JsonSerializer.Serialize(layout))!;
        back.Normalize();
        var b2 = new TpoBuilder();
        b2.Update(c, c.Length, s, SessionMode.Eth, One, back);
        Assert.Equal(5, b2.Profiles.Count);
        Assert.Equal((TpoState.Split, true), (b2.Profiles[2].State, b2.Profiles[2].PocRay));
        Assert.Equal(92, b2.Profiles[2].Bars);
        // Undo last merge → znów dwa dni
        Assert.True(b2.Undo(2, back, s, SessionMode.Eth));
        b2.Update(c, c.Length, s, SessionMode.Eth, One, back);
        Assert.Equal(6, b2.Profiles.Count);
        // Reset all
        TpoBuilder.Reset(back);
        b2.Update(c, c.Length, s, SessionMode.Eth, One, back);
        Assert.Equal(5, b2.Profiles.Count);
        Assert.False(back.Modified);
        // inna agregacja → zapisany układ pomijany
        b.SetState(-1, TpoState.Split, layout, s, SessionMode.Eth);
        s.SplitSessions = true;
        Up();
        Assert.All(b.Profiles, p => Assert.Equal(TpoState.Standard, p.State));
    }

    [Fact]
    public void Merged_Live_Profile_Takes_New_Bars()
    {
        var c = Days(3);
        var s = new TpoSettings { UseCustomStep = true };
        var layout = new TpoLayout();
        var b = new TpoBuilder();
        var n = c.Length - 30;   // środa: 16 świec
        b.Update(c, n, s, SessionMode.Eth, One, layout);
        Assert.True(b.Merge(2, right: false, layout, s, SessionMode.Eth));
        b.Update(c, n, s, SessionMode.Eth, One, layout);
        Assert.Equal(46 + 16, b.Profiles[^1].Bars);
        b.Update(c, c.Length, s, SessionMode.Eth, One, layout);   // replay dalej: nowe świece trafiają do scalonego profilu
        Assert.Equal(2, b.Profiles.Count);
        Assert.Equal(92, b.Profiles[^1].Bars);
    }

    // ───────────────────────── order flow (część B) ─────────────────────────
    private static VdReplay.Core.OrderFlow.FootprintBar Fp(params (int Idx, int Buy, int Sell)[] lv)
    {
        var levels = lv.Select(x => new VdReplay.Core.OrderFlow.FpLevel { Idx = x.Idx, Buy = x.Buy, Sell = x.Sell, Volume = x.Buy + x.Sell, Trades = 1 }).ToArray();
        return new VdReplay.Core.OrderFlow.FootprintBar { Levels = levels, Volume = levels.Sum(l => l.Volume), Buy = levels.Sum(l => l.Buy), Sell = levels.Sum(l => l.Sell), Trades = levels.Length };
    }

    [Fact]
    public void Flow_Rows_Totals_Poc_Va_And_Coloring_Values()
    {
        var p = SampleProfile();
        var range = Fp((10, 3, 2), (11, 2, 8), (12, 3, 0));
        var bars = new VdReplay.Core.OrderFlow.FootprintBar?[] { Fp((10, 3, 2)), Fp((11, 2, 8)), null };
        var f = TpoFlow.Build(p, range, bars, VdReplay.Core.OrderFlow.VaField.Volume, 70);
        Assert.True(f.Loaded);
        Assert.Equal((18L, -2L, 3L), (f.Volume, f.Delta, f.Trades));
        Assert.Equal(10, f.RowVolume[f.RowIndex(11)]);
        // POC wolumenu 11 (10); cel 12,6: dolny sąsiad 10 (5) > górny 12 (3) → VA 10–11, wolumen VA 15
        Assert.Equal((11, 10, 11), (f.PocLvl, f.ValLvl, f.VahLvl));
        Assert.Equal(15, f.VaVolume);
        Assert.Equal(new TpoFlowValue(true, -6, -6, 3), f.Value(TpoColoring.DeltaPrice, 11, 0));
        Assert.Equal(new TpoFlowValue(true, -6, -6, 1), f.Value(TpoColoring.DeltaBars, 0, 1));
        Assert.Equal(new TpoFlowValue(true, 0, 0, 10), f.Value(TpoColoring.VolumeBars, 0, 2));
        var s = new TpoSettings { Coloring = TpoColoring.DeltaPrice, ShowIb = false, ShowMidpoint = false, Poc = TpoPoc.None };
        var l = p.Row(11)![2];
        Assert.Equal(TpoPaintRole.DeltaDown, TpoPainter.Resolve(s, p, 11, l, f.Value(s.Coloring, 11, l.Bar)).Role);
        Assert.Equal(TpoPaintRole.DeltaUp, TpoPainter.Resolve(s, p, 12, l, f.Value(s.Coloring, 12, l.Bar)).Role);
        Assert.Equal(TpoPaintRole.NotLoaded, TpoPainter.Resolve(s, p, 12, l, new TpoFlowValue(false, 0, 0, 0)).Role);
        Assert.Equal(255, TpoPainter.DeltaAlpha(new TpoFlowValue(true, -6, -6, 3)));   // |−6| = maksimum modułów
        Assert.Equal(100, TpoPainter.VolumeAlpha(new TpoFlowValue(true, 0, 0, 10)));
    }

    [Fact]
    public void Flow_Maps_Ticks_To_Tpo_Rows_With_Step()
    {
        // tick 0,25, krok 2 (0,5): ticki 40 (10,00) i 41 (10,25 → 10,5) i 42 (10,50) → wiersze 20 i 21
        var p = TpoProfile.Build([K(0, 10, 10.5, 10, 10.5)], 0, 0, 0.25, 2, 70, 0);
        var f = TpoFlow.Build(p, Fp((40, 1, 0), (41, 2, 0), (42, 0, 4)), null, VdReplay.Core.OrderFlow.VaField.Volume, 70);
        Assert.Equal(20, f.RowMin);
        Assert.Equal(new long[] { 1, 6 }, f.RowVolume);
        Assert.Equal(new long[] { 1, -2 }, f.RowDelta);
        var empty = TpoFlow.Build(p, null, null, VdReplay.Core.OrderFlow.VaField.Volume, 70);
        Assert.False(empty.Loaded);
    }

    [Theory]
    [InlineData(1, 3, 4)]        // < 10: +1 za krok
    [InlineData(9, 2, 12)]       // 9→10 (+1), 10→12 (+2)
    [InlineData(100, -1, 90)]    // w dół: przyrost wg bieżącego kroku (100 → −10)
    [InlineData(1, -5, 1)]       // minimum 1
    [InlineData(20, 1, 25)]
    public void Step_Drag_Increments(int start, int ticks, int expected) => Assert.Equal(expected, TpoBuilder.StepDrag(start, ticks));
}
