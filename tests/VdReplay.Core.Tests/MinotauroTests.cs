using System.Text.Json;
using VdReplay.Core.Drawing;

namespace VdReplay.Core.Tests;

/// <summary>Minotauro Move Up / Down (e5f): rejestr, poziomy domyślne, ceny poziomów i pudełek extension, uchwyty punktów 3–4, zapis.</summary>
public class MinotauroTests
{
    private static DrawingToolDef Tool(string id) => DrawingTools.Find(id)!;

    [Fact]
    public void Both_tools_are_implemented_with_four_points()
    {
        foreach (var id in new[] { DrawingTools.MinotauroUp, DrawingTools.MinotauroDown })
        {
            var t = Tool(id);
            Assert.True(t.Implemented, id);
            Assert.Equal(4, t.Clicks); Assert.False(t.Variable); Assert.True(t.Fill);
            Assert.Equal(DrawCategory.Fibonacci, t.Category);
            var s = DrawingTools.FactoryStyle(id);
            Assert.Equal(FibLabelMode.Percent, s.LabelMode);
            Assert.False(s.Fill);   // wzorzec: ExtensionBackColor pusty — same ramki
        }
    }

    [Fact]
    public void Default_levels_match_quantower()
    {
        var l = DrawingTools.DefaultMinotauroLevels();
        Assert.Equal([0, 61.8, 78.6, 129, 229, 329, 429], l.Select(x => x.Value));
        Assert.All(l, x => Assert.True(x.On && x.ExtLine));
        Assert.Equal([0, 67, 0, 161.8, 261.8, 361.8, 461.8], l.Select(x => x.ExtLevel));
        Assert.Equal([false, true, false, true, true, true, true], l.Select(x => x.ExtBox));
        Assert.Equal("TP - Main RZ", l[1].ExtLabel);
        Assert.Equal("TP - 161 Overall UP", l[3].ExtLabel);
        Assert.Equal("TP - 461 Overall UP", l[6].ExtLabel);
        Assert.All(l, x => Assert.Null(x.ExtColor));   // = MinotauroExtBrush (RGB 110, 222, 250)
    }

    [Fact]
    public void Move_up_levels_and_extension_boxes()
    {
        // P0 = 100, P1 = 120: 0% na P1, 100% na P0, rozszerzenia dalej za P0
        Assert.Equal(120, DrawingGeometry.MinotauroPrice(100, 120, 0, false), 9);
        Assert.Equal(107.64, DrawingGeometry.MinotauroPrice(100, 120, 61.8, false), 9);
        Assert.Equal(104.28, DrawingGeometry.MinotauroPrice(100, 120, 78.6, false), 9);
        Assert.Equal(100, DrawingGeometry.MinotauroPrice(100, 120, 100, false), 9);
        Assert.Equal(94.2, DrawingGeometry.MinotauroPrice(100, 120, 129, false), 9);
        Assert.Equal(34.2, DrawingGeometry.MinotauroPrice(100, 120, 429, false), 9);
        Assert.Equal((106.6, 107.64), Round(DrawingGeometry.MinotauroBox(100, 120, 61.8, 67, false)));
        Assert.Equal((87.64, 94.2), Round(DrawingGeometry.MinotauroBox(100, 120, 129, 161.8, false)));
        Assert.Equal((27.64, 34.2), Round(DrawingGeometry.MinotauroBox(100, 120, 429, 461.8, false)));
    }

    [Fact]
    public void Move_down_is_the_reversed_move_up()
    {
        // Move Down: 0% na P0, 100% na P1, rozszerzenia za P1
        Assert.Equal(100, DrawingGeometry.MinotauroPrice(100, 120, 0, true), 9);
        Assert.Equal(112.36, DrawingGeometry.MinotauroPrice(100, 120, 61.8, true), 9);
        Assert.Equal(120, DrawingGeometry.MinotauroPrice(100, 120, 100, true), 9);
        Assert.Equal(125.8, DrawingGeometry.MinotauroPrice(100, 120, 129, true), 9);
        Assert.Equal((112.36, 113.4), Round(DrawingGeometry.MinotauroBox(100, 120, 61.8, 67, true)));
        Assert.Equal((125.8, 132.36), Round(DrawingGeometry.MinotauroBox(100, 120, 129, 161.8, true)));
        // rysunek z punktami w odwrotnej kolejności daje te same ceny co Move Up
        foreach (var lv in new[] { 0, 61.8, 129, 461.8 })
            Assert.Equal(DrawingGeometry.MinotauroPrice(100, 120, lv, false), DrawingGeometry.MinotauroPrice(120, 100, lv, true), 9);
    }

    [Fact]
    public void Extension_line_reaches_five_moves_right_and_stops_at_the_edge()
    {
        Assert.Equal(110, DrawingGeometry.MinotauroLineEnd(30, 10, 1000), 9);
        Assert.Equal(50, DrawingGeometry.MinotauroLineEnd(10, 30, 50), 9);
    }

    [Fact]
    public void Points_three_and_four_only_move_time_at_the_height_of_point_two()
    {
        var h = DrawingGeometry.Handles(DrawingTools.MinotauroUp, [new Px(0, 100), new Px(50, 20), new Px(70, 300), new Px(120, 5)]);
        Assert.Equal(4, h.Count);
        Assert.Equal((0, 0), (h[0].TPoint, h[0].PPoint));
        Assert.Equal((1, 1), (h[1].TPoint, h[1].PPoint));
        Assert.Equal((2, -1), (h[2].TPoint, h[2].PPoint));
        Assert.Equal((3, -1), (h[3].TPoint, h[3].PPoint));
        Assert.Equal(new Px(70, 20), h[2].At);
        Assert.Equal(new Px(120, 20), h[3].At);
    }

    [Fact]
    public void Extension_settings_survive_save_clone_and_normalize()
    {
        var s = DrawingTools.FactoryStyle(DrawingTools.MinotauroDown);
        s.Levels![1].ExtColor = "#abcdef";
        var back = JsonSerializer.Deserialize<DrawingStyle>(JsonSerializer.Serialize(s))!;
        back.Levels![2].ExtLevel = double.NaN;
        back.Normalize();
        Assert.Equal(67, back.Levels![1].ExtLevel);
        Assert.Equal("TP - Main RZ", back.Levels[1].ExtLabel);
        Assert.True(back.Levels[1].ExtBox && back.Levels[1].ExtLine);
        Assert.Equal("#ABCDEF", back.Levels[1].ExtColor, ignoreCase: true);
        Assert.Equal(0, back.Levels[2].ExtLevel);
        var c = back.Clone(); c.Levels![3].ExtBox = false;
        Assert.True(back.Levels[3].ExtBox);
        // zwykły Fibonacci nie zapisuje pól extension
        var fib = JsonSerializer.Serialize(DrawingTools.FactoryStyle(DrawingTools.FibRetracement));
        Assert.DoesNotContain("ExtBox", fib); Assert.DoesNotContain("ExtLevel", fib);
    }

    private static (double, double) Round((double Lo, double Hi) b) => (Math.Round(b.Lo, 9), Math.Round(b.Hi, 9));
}
