using System.Text.Json;
using VdReplay.Core.Depth;
using VdReplay.Core.Replay;

namespace VdReplay.Core.Tests;

/// <summary>DOM Surface (e7e): mapowanie czas/cena, AutoCenter, paleta i alfa wg spec wzorzec §3b.3.3, markery, agregacja transakcji, zapis w workspace.</summary>
public class DomSurfaceTests
{
    private static SurfaceView View() => new(1000, 500, 10_000_000_000, 500_000, 20_000, 4 / 0.25);   // 0,5 s/px, 4 px na tick 0,25

    [Fact]
    public void Time_And_Price_Map_Both_Ways()
    {
        var v = View();
        Assert.Equal(1000, v.X(v.RightUs));
        Assert.Equal(0, v.X(v.RightUs - 500_000_000));                 // 1000 px × 0,5 s
        Assert.Equal(v.RightUs - 500_000_000, v.LeftUs);
        Assert.Equal(400, v.X(v.T(400)), 6);
        Assert.Equal(0, v.Y(20_000));
        Assert.Equal(16, v.Y(19_999));                                  // 1 punkt = 4 ticki × 4 px
        Assert.Equal(20_000 - 500 / 16.0, v.BottomPrice, 9);
        Assert.Equal(123.5, v.Y(v.P(123.5)), 9);
        var c = v.CenteredOn(19_000);
        Assert.Equal(19_000, c.MidPrice, 9);
        Assert.Equal(250, c.Y(19_000), 9);
    }

    [Fact]
    public void AutoCenter_Moves_Only_When_Watched_Price_Leaves_The_View()
    {
        var v = View();                                                  // ceny 19 968,75 … 20 000
        Assert.Null(DomSurfaceMath.Recenter(v, 19_990, 19_990.25, 19_990, true, false));
        Assert.Equal(20_010.125, DomSurfaceMath.Recenter(v, 20_010, 20_010.25, 19_990, true, false));
        // bid/ask w widoku, last poza — liczy się tylko przy Show last line (albo gdy linia bid/ask wyłączona)
        Assert.Null(DomSurfaceMath.Recenter(v, 19_990, 19_990.25, 19_900, true, false));
        Assert.Equal(19_900, DomSurfaceMath.Recenter(v, 19_990, 19_990.25, 19_900, true, true));
        Assert.Equal(19_900, DomSurfaceMath.Recenter(v, null, null, 19_900, false, false));
        Assert.Null(DomSurfaceMath.Recenter(v, null, null, null, true, true));
    }

    [Fact]
    public void Heat_Palette_Has_404_Steps_Interpolated_Per_Segment_And_Alpha_Capped_At_180()
    {
        Rgba[] c5 = [new(0, 0, 0, 255), new(100, 0, 0, 255), new(100, 200, 0, 255), new(0, 0, 0, 255), new(255, 255, 255, 255)];
        var p = DomSurfaceMath.HeatPalette(c5, 100);
        Assert.Equal(404, p.Length);
        Assert.Equal(new Rgba(0, 0, 0, 180), p[0]);
        Assert.Equal(new Rgba(50, 0, 0, 180), p[50]);                  // segment 1→2, krok 50/100
        Assert.Equal(new Rgba(100, 0, 0, 180), p[100]);
        Assert.Equal(new Rgba(100, 0, 0, 180), p[101]);                // początek segmentu 2→3
        Assert.Equal(new Rgba(100, 100, 0, 180), p[151]);
        Assert.Equal(new Rgba(255, 255, 255, 180), p[403]);
        Assert.Equal(128, DomSurfaceMath.HeatPalette(c5, 50)[0].A);    // round(0,5 · 255)
        Assert.Equal(180, DomSurfaceMath.PaletteAlpha(80));            // 204 → limit 180
        Assert.Equal(3, DomSurfaceMath.PaletteAlpha(1));
        Assert.Throws<ArgumentException>(() => DomSurfaceMath.HeatPalette(c5[..4], 100));
    }

    [Fact]
    public void Heat_Index_Clamps_To_Palette()
    {
        Assert.Equal(0, DomSurfaceMath.HeatIndex(5, 10, 110));
        Assert.Equal(201, DomSurfaceMath.HeatIndex(60, 10, 110));      // (int)(0,5 · 403)
        Assert.Equal(403, DomSurfaceMath.HeatIndex(500, 10, 110));
        Assert.Equal(403, DomSurfaceMath.HeatIndex(7, 7, 7));
    }

    [Fact]
    public void Level_Alpha_And_Contrast_Follow_QT_Formula()
    {
        Assert.Equal(255, DomSurfaceMath.LevelAlpha(5, 3, 3, 100));
        Assert.Equal(1, DomSurfaceMath.LevelAlpha(0, 0, 100, 100));
        Assert.Equal(255, DomSurfaceMath.LevelAlpha(100, 0, 100, 100));
        Assert.Equal(128, DomSurfaceMath.LevelAlpha(50, 0, 100, 100));  // (int)(1 + 127)
        // kontrast 50: próg 0,5; r = 0,25 → k = 5 − 4·0,5 + 1 = 4 → a = 64/4
        Assert.Equal(64 / 4, DomSurfaceMath.LevelAlpha(25, 0, 100, 50));
    }

    [Fact]
    public void Contrast_At_Threshold_Halves_Alpha()
    {
        // r = 0,5 = próg → k = 5 − 4 + 1 = 2
        Assert.Equal(64, DomSurfaceMath.LevelAlpha(50, 0, 100, 50));
    }

    [Fact]
    public void Size_Range_Auto_Uses_Cut_Offs_And_Custom_Uses_User_Values()
    {
        var s = new DomSurfaceSettings();
        Assert.Equal((0.0, 200.0), DomSurfaceMath.SizeRange(s, 200));
        s.Level2UpperCutOff = 90; s.Level2LowerCutOff = 10;            // (90−80)·5 = 50 %
        Assert.Equal((20.0, 100.0), DomSurfaceMath.SizeRange(s, 200));
        s.Level2UpperCutOff = 80;
        Assert.Equal(5, DomSurfaceMath.NormalizedUpperCutOff(80));
        Assert.Equal(100, DomSurfaceMath.NormalizedUpperCutOff(100));
        s.Level2SizeMode = SurfaceSizeMode.Custom; s.CustomLevel2MinSize = 3; s.CustomLevel2MaxSize = 40;
        Assert.Equal((3.0, 40.0), DomSurfaceMath.SizeRange(s, 200));
    }

    [Fact]
    public void Marker_Diameter_Depends_On_Size_Or_Is_Fixed_Within_Limits()
    {
        var s = new DomSurfaceSettings();                               // max 50 px, Auto
        Assert.Equal(50, DomSurfaceMath.MarkerDiameter(40, 40, s));
        Assert.Equal(25, DomSurfaceMath.MarkerDiameter(20, 40, s));
        Assert.Equal(5, DomSurfaceMath.MarkerDiameter(1, 40, s));      // co najmniej 5
        s.TradesSizeMode = SurfaceSizeMode.Custom; s.CustomTradeSize = 10;
        Assert.Equal(50, DomSurfaceMath.MarkerDiameter(40, 40, s));    // ponad custom → limit
        Assert.Equal(25, DomSurfaceMath.MarkerDiameter(5, 40, s));
        s.MarkerSizing = TradeMarkerSizing.Fixed; s.MarkerFixedSize = 30;
        Assert.Equal(15, DomSurfaceMath.MarkerDiameter(1, 40, s));
    }

    [Fact]
    public void Trades_Aggregate_With_Volume_Weighted_Last_And_Aggressor_Sides()
    {
        double[] p = [100, 101, 102, 103];
        long[] v = [1, 3, 0, 4];
        byte[] a = [1, 2, 1, 0];
        var c = DomSurfaceMath.Aggregate(p, v, a, 0, 4);
        Assert.Equal(8, c.Size);
        Assert.Equal(1, c.Buy); Assert.Equal(3, c.Sell);
        Assert.Equal((100 + 303 + 412) / 8.0, c.Last, 9);
        Assert.Equal(-1, c.Side);
        Assert.Equal(default, DomSurfaceMath.Aggregate(p, v, a, 2, 3));
        // kierunek ticka: wyżej = kupno, równo = poprzedni
        Assert.Equal(1, DomSurfaceMath.MarkerSide(TradeColoring.TickDirection, c, 100, -1));
        Assert.Equal(-1, DomSurfaceMath.MarkerSide(TradeColoring.TickDirection, c, c.Last, -1));
        Assert.Equal(-1, DomSurfaceMath.MarkerSide(TradeColoring.Aggressor, c, 0, 1));
    }

    [Fact]
    public void Columns_And_Rows_Stay_At_Least_Two_And_One_Pixel()
    {
        Assert.Equal(1_000_000, DomSurfaceMath.ColumnUs(500_000));        // 2 px
        Assert.Equal(100_000, DomSurfaceMath.ColumnUs(10_000));
        Assert.Equal(5_000_000, DomSurfaceMath.ColumnUs(2_000_000));      // 2,5 px
        Assert.Equal(0.25, DomSurfaceMath.RowStep(0.25, 16));
        Assert.Equal(1.0, DomSurfaceMath.RowStep(0.25, 1));               // 0,25 px → 4 ticki = 1 px
        Assert.Equal(80_001, DomSurfaceMath.RowKey(20_000.25, 0.25));
        Assert.Equal(20_000, DomSurfaceMath.RowKey(20_000.75, 1));
        Assert.Equal(25, DomSurfaceMath.Imbalance(50, 30));
        Assert.Equal(0, DomSurfaceMath.Imbalance(0, 0));
    }

    [Fact]
    public void Defaults_Match_QT_And_Normalize_Clamps()
    {
        var s = new DomSurfaceSettings();
        Assert.Equal(Level2Coloring.Heatmap, s.Coloring);
        Assert.True(s.AutoCenter && s.ShowOrderBook && s.ShowBidAskLine && s.ShowDomLevels);
        Assert.Equal(10, s.DomLevelsCount); Assert.Equal(100, s.DomLevelsContrast);
        Assert.Equal(50, s.MarkerMaxSize); Assert.Equal(60, s.MarkerOpacity); Assert.Equal(20, s.VolumeHeightPercent);
        s.DomLevelsContrast = 0; s.Level2UpperCutOff = 50; s.MarkerOpacity = 500; s.UsPerPx = double.NaN; s.Coloring = (Level2Coloring)9;
        s.Normalize();
        Assert.Equal(1, s.DomLevelsContrast); Assert.Equal(80, s.Level2UpperCutOff); Assert.Equal(100, s.MarkerOpacity);
        Assert.Equal(DomSurfaceMath.DefaultUsPerPx, s.UsPerPx); Assert.Equal(Level2Coloring.Heatmap, s.Coloring);
    }

    [Fact]
    public void Panel_Settings_Survive_Workspace_Json_Clone_And_Repair()
    {
        var st = new ChartLayoutState
        {
            Charts = [new ChartSpec { Id = 1, Symbol = "NQ", Interval = "1m", Mode = "ETH" }],
            Panels = [new PanelSpec { Id = 2, Kind = PanelSpec.KindDomSurface, Surface = new DomSurfaceSettings { Coloring = Level2Coloring.Bichrome, ShowOrderBook = false, AutoCenter = false, UsPerPx = 100_000, BookSize = true } }],
            Windows = [new PanelNode { Id = 1, Rect = new PRect(0, 0, 0.5, 1) }, new PanelNode { Id = 2, Rect = new PRect(0.5, 0, 0.5, 1) }],
        };
        var back = JsonSerializer.Deserialize<ChartLayoutState>(JsonSerializer.Serialize(st, new JsonSerializerOptions { WriteIndented = true }))!;
        PanelLayout.Normalize(back);
        var p = Assert.Single(back.Panels!);
        Assert.Equal(PanelSpec.KindDomSurface, p.Kind);
        Assert.NotNull(p.Surface);
        Assert.Equal(Level2Coloring.Bichrome, p.Surface!.Coloring);
        Assert.False(p.Surface.ShowOrderBook || p.Surface.AutoCenter);
        Assert.True(p.Surface.BookSize);
        Assert.Equal(100_000, p.Surface.UsPerPx);
        var c = p.Clone();
        c.Surface!.Coloring = Level2Coloring.Monochrome;
        Assert.Equal(Level2Coloring.Bichrome, p.Surface.Coloring);       // kopia głęboka
        // stary zapis bez ustawień: panel zostaje, ustawienia domyślne
        var old = JsonSerializer.Deserialize<PanelSpec>("""{"Id":3,"Kind":"DomSurface"}""")!;
        Assert.Null(old.Surface);
    }
}
