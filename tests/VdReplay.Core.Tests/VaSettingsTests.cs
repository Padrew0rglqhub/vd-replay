using System.Text.Json;
using VdReplay.Core.Data;
using VdReplay.Core.OrderFlow;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

public class VaSettingsTests
{
    [Fact]
    public void Defaults_Follow_The_Spec()
    {
        var v = new VaSettings();
        Assert.False(v.Any);
        Assert.Equal([VaPeriod.Min15], v.Left.Periods); Assert.Equal([VaPeriod.Min15], v.Right.Periods);
        Assert.Equal(20, v.Left.WidthPercent); Assert.Equal(70, v.Left.VaPercent);
        Assert.Equal(5, v.Steps.Length);
        Assert.Equal([(VaField.Volume, VaUnit.Hours, 1), (VaField.BuySell, VaUnit.Hours, 1), (VaField.Delta, VaUnit.Hours, 1), (VaField.Volume, VaUnit.Days, 1), (VaField.Volume, VaUnit.Weeks, 1)],
            v.Steps.Select(s => (s.Field, s.Unit, s.Value)).ToArray());
        Assert.All(v.Steps, s => { Assert.False(s.Enabled); Assert.Equal(40, s.WidthPercent); Assert.Equal(70, s.VaPercent); });
    }

    [Fact]
    public void Survives_Json_Round_Trip_In_Chart_Spec_And_Normalizes_Broken_Input()
    {
        var spec = ChartSpec.Of("NQ", "1m", "ETH");
        spec.Va = new VaSettings();
        spec.Va.Left.Enabled = true; spec.Va.Left.Periods = [VaPeriod.Today, VaPeriod.Min30]; spec.Va.Steps[3].Enabled = true; spec.Va.Steps[3].Value = 3;
        var back = JsonSerializer.Deserialize<ChartSpec>(JsonSerializer.Serialize(spec.Clone()))!;
        Assert.True(back.Va!.Left.Enabled); Assert.Equal(3, back.Va.Steps[3].Value); Assert.True(back.Va.Steps[3].Enabled);

        var broken = JsonSerializer.Deserialize<VaSettings>("""{"Left":{"WidthPercent":500,"Periods":[3,3,99]},"Steps":[{"Value":0}]}""")!;
        broken.Normalize();
        Assert.Equal(100, broken.Left.WidthPercent); Assert.Equal([VaPeriod.Today], broken.Left.Periods);
        Assert.Equal(5, broken.Steps.Length); Assert.Equal(1, broken.Steps[0].Value); Assert.Equal(VaField.BuySell, broken.Steps[1].Field);
    }

    [Fact]
    public void Custom_Profiles_Persist_Get_Unique_Ids_And_Invalid_Ones_Are_Dropped()
    {
        var v = new VaSettings();
        Assert.Equal(1, v.NextId());
        v.CustomProfiles.Add(new CustomProfile { Id = v.NextId(), FromSec = 100, ToSec = 400, Field = VaField.Delta, CustomStep = 4 });
        v.CustomProfiles.Add(new CustomProfile { Id = v.NextId(), FromSec = 500, ToSec = 500 });   // pusty zakres
        Assert.Equal(3, v.NextId());
        Assert.True(v.Any);                                    // sam obiekt wystarcza, żeby zapisać ustawienia i mieć dane poziomów
        var back = v.Clone(); back.Normalize();
        var cp = Assert.Single(back.CustomProfiles);
        Assert.Equal((1, 100L, 400L, VaField.Delta, 4, 100, true), (cp.Id, cp.FromSec, cp.ToSec, cp.Field, cp.CustomStep, cp.WidthPercent, cp.ShowTotals));
    }
}

public class TimeHistTests
{
    [Fact]
    public void Defaults_Are_30_Percent_Volume_Full_History_And_Broken_Values_Are_Fixed()
    {
        var t = new TimeHistSettings();
        Assert.False(t.Enabled); Assert.Equal(30, t.HeightPercent); Assert.Equal(VaField.Volume, t.Field); Assert.True(t.FullHistory);
        var v = System.Text.Json.JsonSerializer.Deserialize<VaSettings>("""{"TimeHist":{"Enabled":true,"HeightPercent":500,"Field":5}}""")!;
        v.Normalize();
        Assert.Equal(90, v.TimeHist.HeightPercent); Assert.Equal(VaField.Volume, v.TimeHist.Field);   // BuySell nie ma sensu w histogramie czasu
        Assert.True(v.Any); Assert.False(v.NeedsLevels);                                              // sam wolumen świec nie potrzebuje poziomów
        v.TimeHist.Field = VaField.Delta; Assert.True(v.NeedsLevels);
    }
}

public class TimeStatsTests
{
    private static FootprintBar Bar()
    {
        var a = new FootprintAccumulator(0.25);
        a.Add(100.00, 5, VdReplay.Core.Data.TickDay.AggrBuy); a.Add(100.25, 3, VdReplay.Core.Data.TickDay.AggrSell); a.Add(100.00, 2, VdReplay.Core.Data.TickDay.AggrSell);
        a.Add(100.50, 9, VdReplay.Core.Data.TickDay.AggrBuy); a.Add(100.25, 1, VdReplay.Core.Data.TickDay.AggrBuy);
        return a.ToBar(0);
    }

    [Fact]
    public void Order_Move_Hide_Reset()
    {
        var t = new TimeStatsSettings();
        Assert.Equal(Enum.GetValues<StatCol>(), t.Order);
        Assert.Equal(t.Columns, t.Visible);                       // domyślnie kolejność jak dotąd
        Assert.True(t.Move(StatCol.Delta, 0));
        Assert.Equal(StatCol.Delta, t.Order[0]); Assert.Equal(StatCol.Delta, t.Visible[0]);
        Assert.Equal(20, t.Order.Count); Assert.Equal(20, t.Order.Distinct().Count());
        Assert.False(t.Move(StatCol.Delta, 0));                    // bez zmiany
        t.Move(StatCol.Trades, 99);                                // poza zakresem = na koniec
        Assert.Equal(StatCol.Trades, t.Order[^1]); Assert.Equal(StatCol.Trades, t.Visible[^1]);
        t.Toggle(StatCol.Volume);                                  // ukrycie pomija wiersz, ale zostawia jego miejsce
        Assert.DoesNotContain(StatCol.Volume, t.Visible); Assert.Contains(StatCol.Volume, t.Order);
        var pos = t.Order.IndexOf(StatCol.Volume);
        t.Toggle(StatCol.Volume); Assert.Equal(pos, t.Visible.IndexOf(StatCol.Volume) + t.Order.Take(pos).Count(c => !t.Has(c)));
        t.ResetOrder(); Assert.Equal(Enum.GetValues<StatCol>(), t.Order);
    }

    [Fact]
    public void Order_And_Visibility_Survive_Json_Roundtrip_Per_Chart()
    {
        var v = new VaSettings(); v.TimeStats.Enabled = true;
        v.TimeStats.Move(StatCol.DeltaPercent, 0); v.TimeStats.Move(StatCol.Trades, 5); v.TimeStats.Toggle(StatCol.Volume);
        var c = v.Clone(); c.Normalize();
        Assert.Equal(v.TimeStats.Order, c.TimeStats.Order); Assert.Equal(v.TimeStats.Visible, c.TimeStats.Visible);
        Assert.Equal(StatCol.DeltaPercent, c.TimeStats.Visible[0]);
        var other = new VaSettings(); Assert.Equal(Enum.GetValues<StatCol>(), other.TimeStats.Order);   // inny wykres nie dziedziczy
    }

    [Fact]
    public void Old_Settings_Without_Order_Migrate_To_Default_Order_And_Same_Rows()
    {
        var v = System.Text.Json.JsonSerializer.Deserialize<VaSettings>("""{"TimeStats":{"Enabled":true,"Columns":[8,0,3,9]}}""")!;
        v.Normalize();
        Assert.Equal(Enum.GetValues<StatCol>(), v.TimeStats.Order);
        Assert.Equal([StatCol.Trades, StatCol.Volume, StatCol.Delta, StatCol.DeltaPercent], v.TimeStats.Visible);   // jak dotąd: kolejność enuma
    }

    [Fact]
    public void Normalize_Repairs_Partial_Or_Garbage_Order()
    {
        var t = new TimeStatsSettings { Order = [StatCol.Delta, StatCol.Delta, (StatCol)99, StatCol.Trades] };
        t.Normalize();
        Assert.Equal(20, t.Order.Count); Assert.Equal([StatCol.Delta, StatCol.Trades], t.Order.Take(2));
        Assert.Equal(20, t.Order.Distinct().Count());
    }

    [Fact]
    public void Columns_Follow_The_Spec_Formulas()
    {
        var b = Bar();   // Volume 20, Buy 15, Sell 5, Trades 5 (3 buy / 2 sell); delta narastająca: +5 +2 0 +9 +10 → DMax 10, DMin 0
        double V(StatCol c) => TimeStatsCalc.Value(c, b, 42);
        Assert.Equal((5, 3, 2, 20), ((int)V(StatCol.Trades), (int)V(StatCol.BuyTrades), (int)V(StatCol.SellTrades), (int)V(StatCol.Volume)));
        Assert.Equal((15, 5, 10), ((int)V(StatCol.BuyVolume), (int)V(StatCol.SellVolume), (int)V(StatCol.Delta)));
        Assert.Equal(75, V(StatCol.BuyVolumePercent)); Assert.Equal(25, V(StatCol.SellVolumePercent)); Assert.Equal(50, V(StatCol.DeltaPercent));
        Assert.Equal(1, V(StatCol.DeltaTrades)); Assert.Equal(20, V(StatCol.DeltaTradesPercent));
        Assert.Equal((10, 0), (V(StatCol.MaxDelta), V(StatCol.MinDelta)));
        Assert.Equal(0, V(StatCol.DeltaFinish));            // delta końcowa 10 − ekstremum o większym module (Max = 10)
        Assert.Equal(4, V(StatCol.AverageSize)); Assert.Equal(9, V(StatCol.MaxOneTradeVolume)); Assert.Equal(42, V(StatCol.CumulativeDelta));
        Assert.Equal(50, V(StatCol.MaxDeltaPercent));
    }

    [Fact]
    public void Defaults_And_Empty_Candle_Do_Not_Divide_By_Zero()
    {
        Assert.Equal([StatCol.Trades, StatCol.Volume, StatCol.BuyVolume, StatCol.SellVolume, StatCol.Delta, StatCol.DeltaPercent], new TimeStatsSettings().Columns);
        var empty = new FootprintBar();
        foreach (var c in Enum.GetValues<StatCol>()) Assert.Equal(0, TimeStatsCalc.Value(c, empty));
        Assert.Equal("+10", TimeStatsCalc.Text(StatCol.Delta, 10)); Assert.Equal("-1 234", TimeStatsCalc.Text(StatCol.Delta, -1234)); Assert.Equal("12 345", TimeStatsCalc.Text(StatCol.Volume, 12345));
        Assert.Equal("+50.0%", TimeStatsCalc.Text(StatCol.DeltaPercent, 50));
    }
}

public class PowerTradesTests
{
    private static TickDay Td(params (double sec, double price, long vol, byte ag)[] t) =>
        new(t.Select(x => (long)(x.sec * 1_000_000)).ToArray(), t.Select(x => x.price).ToArray(), t.Select(x => x.vol).ToArray(), t.Select(x => x.ag).ToArray(), t.Length);

    private const byte B = VdReplay.Core.Data.TickDay.AggrBuy, S = VdReplay.Core.Data.TickDay.AggrSell;

    [Fact]
    public void Defaults_Follow_The_Spec()
    {
        var p = new PowerTradeSettings();
        Assert.Equal((100, 5, 300, PtSide.All, false, 0, 100_000, 0, 100_000, 0, 0), (p.TotalVolume, p.IntervalSec, p.BasisSec, p.Side, p.SameLevel, p.MinTrade, p.MaxTrade, p.MinZoneTicks, p.MaxZoneTicks, p.FilterDelta, p.FilterBasis));
        Assert.Equal(5, new VaSettings().Power.Length);
    }

    [Fact]
    public void Zone_Has_A_Fixed_Window_From_Its_First_Trade_And_Is_Judged_Only_When_The_Next_Trade_Arrives()
    {
        var s = new PowerTradeSettings();
        // okno 5 s od pierwszej transakcji (100 s): 4 x 30 + 20 = 140 >= 100; zamyka je dopiero transakcja z 200 s; paczka 6 x 10 rozciągnięta na 30 s → za mało w żadnym oknie
        var td = Td((100, 20000.00, 30, B), (101, 20000.25, 30, B), (102, 20000.25, 30, B), (103, 20000.50, 30, B), (104.5, 20000.50, 20, S),
                    (200, 20001, 10, B), (205, 20001, 10, B), (210, 20001, 10, B), (215, 20001, 10, B), (220, 20001, 10, B), (225, 20001, 10, B));
        var z = Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, s, 0.25));
        Assert.Equal((100_000_000L, 104_500_000L), (z.StartUs, z.EndUs));          // od pierwszej do ostatniej transakcji w oknie
        Assert.Equal((140L, 120L, 20L), (z.Volume, z.Buy, z.Sell));
        Assert.Equal((20000.00, 20000.50), (z.PriceLow, z.PriceHigh));
        Assert.Equal(100.0 * 100 / 140, z.DeltaPercent, 9);
        Assert.Empty(PowerTrades.Detect(td, 0, 105_000_000, s, 0.25));              // okno jeszcze nie zamknięte: nic z przyszłości, nic niedokończonego
    }

    [Fact]
    public void Dense_Trading_Gives_One_Zone_Per_Window_With_The_Whole_Window_Volume()
    {
        // 60 co sekundę: okno 5 s ma 300, a nie ciąg stref po 120 (próg 100) nachodzących na siebie
        var stream = Td(Enumerable.Range(0, 20).Select(i => ((double)i, 100.0, 60L, B)).ToArray());
        var zs = PowerTrades.Detect(stream, 0, long.MaxValue, new PowerTradeSettings(), 0.25);
        Assert.Equal(3, zs.Count);                                                   // okna 0-4, 5-9, 10-14; ostatnie (15-19) czeka na transakcję z 20 s
        Assert.All(zs, x => Assert.Equal(300, x.Volume));
        for (var i = 1; i < zs.Count; i++) Assert.True(zs[i].StartUs > zs[i - 1].EndUs);
    }

    [Fact]
    public void Rejected_Zone_Restarts_From_Later_Trades_Of_The_Last_Window()
    {
        // strefa od 0 s ma 20 < 100 i odpada przy transakcji z 6 s; transakcja z 3 s zakłada nową strefę, która zbiera 3, 6 i 7 s
        var td = Td((0, 100, 10, B), (3, 100, 10, B), (6, 100, 100, B), (7, 100, 100, B), (9, 100, 1, B));
        var z = Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings(), 0.25));
        Assert.Equal((3_000_000L, 7_000_000L, 210L), (z.StartUs, z.EndUs, z.Volume));
    }

    [Fact]
    public void Side_Trade_Size_And_Zone_Height_And_Delta_Filters()
    {
        var td = Td((10, 100, 60, B), (11, 100, 60, S), (12, 100.25, 5, B), (20, 100, 1, B));
        Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings(), 0.25));
        Assert.Empty(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings { FilterDelta = 50 }, 0.25));                 // delta ~ 4 % → odfiltrowane
        Assert.Empty(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings { Side = PtSide.Buy }, 0.25));               // kupno 65 < 100
        Assert.Empty(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings { MinTrade = 10, TotalVolume = 121 }, 0.25)); // transakcje >= 10: 120
        Assert.Empty(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings { MaxTrade = 50, TotalVolume = 60 }, 0.25));  // transakcje <= 50: tylko 5
        var two = Td((10, 100, 60, B), (11, 100.25, 60, B), (20, 100, 1, B));                                                       // 120 łącznie, wysokość 1 tick
        Assert.Single(PowerTrades.Detect(two, 0, long.MaxValue, new PowerTradeSettings { MinZoneTicks = 1 }, 0.25));
        Assert.Empty(PowerTrades.Detect(two, 0, long.MaxValue, new PowerTradeSettings { MinZoneTicks = 2 }, 0.25));                // Min zone height liczy się w tickach rozpiętości, nie w poziomach
        Assert.Empty(PowerTrades.Detect(two, 0, long.MaxValue, new PowerTradeSettings { SameLevel = true }, 0.25));                // jeden poziom ma tylko 60
        var same = Td((10, 100, 60, B), (11, 100.25, 60, B), (12, 100, 60, B), (20, 100, 1, B));
        Assert.Equal(120, Assert.Single(PowerTrades.Detect(same, 0, long.MaxValue, new PowerTradeSettings { SameLevel = true }, 0.25)).Volume);
    }

    [Fact]
    public void Max_Zone_Height_Limits_The_Price_Band_Around_The_First_Trade_Instead_Of_Rejecting_The_Zone()
    {
        var td = Td((10, 100, 60, B), (11, 100.25, 60, B), (12, 101, 60, B), (20, 100, 1, B));
        Assert.Equal(180, Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings(), 0.25)).Volume);
        var z = Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings { MaxZoneTicks = 4 }, 0.25));      // pasmo ±2 ticki (0,5)
        Assert.Equal((120L, 100.25), (z.Volume, z.PriceHigh));
    }

    [Fact]
    public void Basis_Ratio_Is_Zone_Volume_Over_All_Volume_In_The_Basis_Interval_Ending_At_The_Zone_And_Never_Reads_Past_To()
    {
        var s = new PowerTradeSettings { BasisSec = 100, IntervalSec = 5 };
        var ticks = new List<(double, double, long, byte)>();
        for (var t = 0; t < 100; t += 10) ticks.Add((t, 100, 2, B));                      // baza: 10 x 2 = 20
        ticks.Add((100, 100, 120, B));                                                  // strefa 120
        ticks.Add((106, 100, 1, B));                                                    // zamyka strefę
        ticks.Add((130, 100, 500, B));                                                  // przyszłość
        var td = Td(ticks.ToArray());
        var z = PowerTrades.Detect(td, 0, 107_000_000, s, 0.25).Last();
        Assert.Equal((100_000_000L, 120L), (z.StartUs, z.Volume));
        Assert.Equal(120.0 / 140, z.BasisRatio, 3);                                       // baza wlicza samą strefę: 20 + 120
        Assert.All(PowerTrades.Detect(td, 0, 107_000_000, s, 0.25), x => Assert.True(x.EndUs < 107_000_000));
        Assert.Empty(PowerTrades.Detect(td, 0, 107_000_000, new PowerTradeSettings { BasisSec = 100, FilterBasis = 86 }, 0.25));    // 85,71 % < 86 %
        Assert.Single(PowerTrades.Detect(td, 0, 107_000_000, new PowerTradeSettings { BasisSec = 100, FilterBasis = 85 }, 0.25));
    }
}

public class PowerTradesStyleTests
{
    private static TickDay Td(params (double sec, double price, long vol, byte ag)[] t) =>
        new(t.Select(x => (long)(x.sec * 1_000_000)).ToArray(), t.Select(x => x.price).ToArray(), t.Select(x => x.vol).ToArray(), t.Select(x => x.ag).ToArray(), t.Length);

    private const byte B = VdReplay.Core.Data.TickDay.AggrBuy, S = VdReplay.Core.Data.TickDay.AggrSell;

    [Fact]
    public void New_Fields_Default_To_Circle_Min5_Max100_ByDelta_And_Everything_In_The_Bubble()
    {
        var p = new PowerTradeSettings();
        Assert.Equal((PtDisplay.Circle, true, 5, 100, PtColoring.ByDelta, PtSession.None, false, false), (p.Display, p.ShowValue, p.MinSizePx, p.MaxSizePx, p.Coloring, p.Session, p.SoundUpOn, p.SoundDownOn));
        Assert.True(p.InfoVolume && p.InfoBuy && p.InfoSell && p.InfoDelta && p.InfoBasis);
    }

    [Fact]
    public void Old_Saves_Without_The_New_Fields_Migrate_To_Circle_And_Defaults()
    {
        var v = System.Text.Json.JsonSerializer.Deserialize<VaSettings>("{\"Power\":[{\"Enabled\":true,\"TotalVolume\":250,\"ShowValue\":false}]}")!;
        v.Normalize();
        var p = v.Power[0];
        Assert.Equal((true, 250, false, PtDisplay.Circle, 5, 100, PtColoring.ByDelta, PtSession.None), (p.Enabled, p.TotalVolume, p.ShowValue, p.Display, p.MinSizePx, p.MaxSizePx, p.Coloring, p.Session));
        // pełny zapis i odczyt zachowuje nowe pola
        p.Display = PtDisplay.Triangle; p.UpColor = ProfileColor.Format(0x11, 0x22, 0x33); p.SoundUpOn = true; p.SoundUpFile = "a.wav"; p.InfoBasis = false;
        var back = v.Clone(); back.Normalize();
        Assert.Equal((PtDisplay.Triangle, ProfileColor.Format(0x11, 0x22, 0x33), true, "a.wav", false), (back.Power[0].Display, back.Power[0].UpColor, back.Power[0].SoundUpOn, back.Power[0].SoundUpFile, back.Power[0].InfoBasis));
    }

    [Fact]
    public void Normalize_Clamps_Sizes_And_Colors()
    {
        var p = new PowerTradeSettings { MinSizePx = 50, MaxSizePx = 10, ValueFontSize = 99, UpColor = "zzz" };
        p.Normalize();
        Assert.Equal((50, 50, 24, null), (p.MinSizePx, p.MaxSizePx, p.ValueFontSize, p.UpColor));
    }

    [Fact]
    public void Marker_Diameter_Scales_Linearly_Between_Min_And_Max_Volume()
    {
        Assert.Equal(5, PowerMarker.Diameter(70, 70, 447, 5, 100));
        Assert.Equal(100, PowerMarker.Diameter(447, 70, 447, 5, 100));
        Assert.Equal(5 + (259 - 70) / 377.0 * 95, PowerMarker.Diameter(259, 70, 447, 5, 100), 6);
        Assert.Equal(52.5, PowerMarker.Diameter(100, 100, 100, 5, 100));         // jedna strefa = środek
        Assert.Equal(5, PowerMarker.Diameter(10, 20, 100, 5, 100));              // poniżej min nie schodzi pod Min
    }

    [Fact]
    public void Opacity_Follows_The_Coloring_Mode()
    {
        var weak = new PowerZone(0, 1, 100, 55, 45, 1, 1, 0);       // delta 10 %
        var strong = new PowerZone(0, 1, 400, 400, 0, 1, 1, 0);     // delta 100 %
        Assert.Equal(PowerMarker.Opacity(PtColoring.Default, weak, 400), PowerMarker.Opacity(PtColoring.Default, strong, 400));
        Assert.True(PowerMarker.Opacity(PtColoring.ByDelta, strong, 400) > PowerMarker.Opacity(PtColoring.ByDelta, weak, 400));
        Assert.True(PowerMarker.Opacity(PtColoring.ByFilteredVolume, strong, 400) > PowerMarker.Opacity(PtColoring.ByFilteredVolume, weak, 400));
        Assert.Equal(PowerMarker.Opacity(PtColoring.ByDelta, strong, 400), PowerMarker.Opacity(PtColoring.ByDelta, strong, 4000));    // by delta nie zależy od największego wolumenu
    }

    [Fact]
    public void Hit_Test_Circle_Square_Triangle()
    {
        Assert.True(PowerMarker.Hit(PtDisplay.Circle, 100, 100, 40, true, 100, 119));
        Assert.False(PowerMarker.Hit(PtDisplay.Circle, 100, 100, 40, true, 115, 115));    // róg kwadratu, poza kołem
        Assert.True(PowerMarker.Hit(PtDisplay.Square, 100, 100, 40, true, 115, 115));
        Assert.False(PowerMarker.Hit(PtDisplay.Square, 100, 100, 40, true, 121, 100));
        // trójkąt w górę: wierzchołek u góry (y = 80), podstawa u dołu (y = 120)
        Assert.True(PowerMarker.Hit(PtDisplay.Triangle, 100, 100, 40, true, 100, 82));
        Assert.False(PowerMarker.Hit(PtDisplay.Triangle, 100, 100, 40, true, 115, 82));    // obok wierzchołka
        Assert.True(PowerMarker.Hit(PtDisplay.Triangle, 100, 100, 40, true, 118, 118));     // róg podstawy
        // w dół: odwrotnie
        Assert.True(PowerMarker.Hit(PtDisplay.Triangle, 100, 100, 40, false, 100, 118));
        Assert.False(PowerMarker.Hit(PtDisplay.Triangle, 100, 100, 40, false, 118, 118));
        Assert.True(PowerMarker.Hit(PtDisplay.Circle, 100, 100, 2, true, 102, 100));          // mały znacznik ma min. 6 px do trafienia
        Assert.False(PowerMarker.Hit(PtDisplay.Area, 0, 0, 10, true, 0, 0));
    }

    [Fact]
    public void Tip_Shows_Only_The_Ticked_Info_Content()
    {
        var z = new PowerZone(0, 1, 447, 88, 359, 1, 1, 0.2111);
        var all = PowerMarker.TipLines(1, z, new PowerTradeSettings());
        Assert.Equal(["#1", "V: 447", "BV: 88", "SV: 359", "D: -60.63%", "BR: 21.11%"], all);
        Assert.Equal(["#3", "V: 447", "D: -60.63%"], PowerMarker.TipLines(3, z, new PowerTradeSettings { InfoBuy = false, InfoSell = false, InfoBasis = false }));
    }

    [Fact]
    public void Session_Keeps_Only_Ticks_Inside_The_Windows_And_Basis_Percent_Filter()
    {
        var td = Td((10, 100, 60, B), (11, 100, 60, B), (50, 100, 60, B), (51, 100, 60, B), (60, 100, 1, B));
        var s = new PowerTradeSettings();
        Assert.Equal(2, PowerTrades.Detect(td, 0, long.MaxValue, s, 0.25).Count);
        var win = new List<(long, long)> { (40, 100) };                                           // sekundy epoki
        var z = Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, s, 0.25, null, win));
        Assert.Equal(50_000_000L, z.StartUs);
        Assert.Empty(PowerTrades.Detect(td, 0, long.MaxValue, s, 0.25, null, new List<(long, long)> { (0, 5) }));
        Assert.Equal(100.0, z.Vwap, 9);
        // podpis cache uwzględnia sesję
        Assert.NotEqual(new PowerTradeSettings().Signature(), new PowerTradeSettings { Session = PtSession.Rth }.Signature());
    }

    [Fact]
    public void Marker_Price_Is_The_Volume_Weighted_Price_Of_The_Zone()
    {
        var td = Td((10, 100, 30, B), (11, 101, 90, B), (20, 100, 1, B));
        var z = Assert.Single(PowerTrades.Detect(td, 0, long.MaxValue, new PowerTradeSettings(), 0.25));
        Assert.Equal((100 * 30 + 101 * 90) / 120.0, z.MarkerPrice, 9);
    }

    [Fact]
    public void Alert_Only_For_New_Zones_While_Playing()
    {
        var old = new PowerZone(0, 5_000_000, 100, 100, 0, 1, 1, 0); var fresh = new PowerZone(0, 9_000_000, 100, 0, 100, 1, 1, 0);
        Assert.Equal([fresh], PowerMarker.NewForAlert([old, fresh], 6_000_000, true));
        Assert.Empty(PowerMarker.NewForAlert([old, fresh], 6_000_000, false));       // pauza / przeskok: cisza
        Assert.Empty(PowerMarker.NewForAlert([old, fresh], 0, true));                // pierwsza klatka: nic nie jest „nowe”
        Assert.Empty(PowerMarker.NewForAlert([old, fresh], 9_000_000, true));        // ta sama strefa nie dzwoni dwa razy
    }
}

public class GearNavigationTests
{
    [Theory]
    [InlineData("Step profile", 2, "Step profile #3")]
    [InlineData("Step profile", -1, "Step profile #1")]
    [InlineData("VWAP", 0, "VWAP #1")]
    [InlineData("Big trades", 4, "Big trades #5")]
    [InlineData("Big trades", 9, "Big trades #1")]
    [InlineData("Left profile", 3, "Left profile")]
    [InlineData("Time statistics", -1, "Time statistics")]
    [InlineData("Footprint", 0, "Footprint")]
    public void Gear_Opens_The_Group_Of_The_Tool_And_The_Expanded_Instance(string tool, int open, string expected) => Assert.Equal(expected, VaSettingsNav.Group(tool, open));

    [Theory]
    [InlineData("Big trades #2", "Big trades")]
    [InlineData("Big trades Presets", "Big trades")]
    [InlineData("VWAP #5", "VWAP")]
    [InlineData("Step profile #1", "Step profile")]
    [InlineData("Left profile", null)]
    [InlineData("Custom profile #1", null)]
    public void Parent_Of_An_Instance_Group_Is_Expanded_In_The_Navigation(string group, string? parent) => Assert.Equal(parent, VaSettingsNav.Parent(group));
}
