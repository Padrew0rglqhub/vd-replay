using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

public class ChartMathTests
{
    [Theory]
    [InlineData(10, 5, 2)]
    [InlineData(100, 8, 20)]
    [InlineData(0.9, 6, 0.2)]
    [InlineData(23.5, 6, 5)]
    public void NiceStep_Is_1_2_25_5_Times_Power_Of_10(double range, int ticks, double expected) =>
        Assert.Equal(expected, ChartMath.NiceStep(range, ticks), 9);

    [Fact]
    public void PriceTicks_Are_Multiples_Of_Step_Inside_Range()
    {
        var t = ChartMath.PriceTicks(20_003.3, 20_049.9, 5).ToArray();
        Assert.All(t, v => Assert.InRange(v, 20_003.3, 20_049.9));
        var step = t[1] - t[0];
        Assert.All(t, v => Assert.Equal(0, Math.Round(v / step) * step - v, 6));
    }

    [Theory]
    [InlineData(10, 90, 10)]
    [InlineData(4, 90, 30)]
    [InlineData(100, 90, 1)]
    [InlineData(0.01, 90, 10000)]
    public void TimeLabelStep_KeepsMinimumSpacing(double barW, double minPx, int expected)
    {
        Assert.Equal(expected, ChartMath.TimeLabelStep(barW, minPx));
        Assert.True(ChartMath.TimeLabelStep(barW, minPx) * barW >= minPx || ChartMath.TimeLabelStep(barW, minPx) == 100000);
    }

    [Fact]
    public void Zoom_Keeps_Candle_Under_Cursor_Fixed()
    {
        double right = 1000, barW = 8, plotW = 900, ax = 300;
        var idxBefore = right - (plotW - ax) / barW;
        var (r2, w2) = ChartMath.ZoomAt(right, barW, plotW, ax, 1.5, 0.1, 50);
        Assert.Equal(12, w2, 9);
        Assert.Equal(idxBefore, r2 - (plotW - ax) / w2, 9);
    }

    [Fact]
    public void Zoom_Clamps_BarWidth()
    {
        Assert.Equal(50, ChartMath.ZoomAt(100, 40, 800, 400, 10, 0.1, 50).barW);
        Assert.Equal(0.1, ChartMath.ZoomAt(100, 1, 800, 400, 0.001, 0.1, 50).barW);
    }

    [Fact]
    public void ClampRight_Keeps_Data_On_Screen()
    {
        Assert.Equal(1000 + 50, ChartMath.ClampRight(5000, 1000, 800, 8), 9); // 100 widocznych świec, wolno 50 pustych
        Assert.Equal(30, ChartMath.ClampRight(-10, 1000, 800, 8), 9);
    }

    [Fact]
    public void AutoScale_Places_Data_Inside_Padding()
    {
        var (lo, hi) = ChartMath.AutoScale(100, 200, 0.08, 0.22);
        var total = hi - lo;
        Assert.Equal(0.22, (100 - lo) / total, 9);
        Assert.Equal(0.08, (hi - 200) / total, 9);
    }

    [Fact]
    public void AutoScale_Flat_Series_DoesNotCollapse()
    {
        var (lo, hi) = ChartMath.AutoScale(100, 100, 0.08, 0.22);
        Assert.True(hi > lo);
    }

    [Fact]
    public void ScaleRange_Up_Zooms_In_Down_Zooms_Out_Around_Center()
    {
        var (lo, hi) = ChartMath.ScaleRange(100, 200, -50);
        Assert.True(hi - lo < 100); Assert.Equal(150, (lo + hi) / 2, 9);
        var (lo2, hi2) = ChartMath.ScaleRange(100, 200, 50);
        Assert.True(hi2 - lo2 > 100);
    }

    [Fact]
    public void LowerBound_FindsFirstAtOrAfter()
    {
        var c = Enumerable.Range(0, 10).Select(i => new Candle { Time = i * 60L }).ToArray();
        Assert.Equal(3, ChartMath.LowerBound(c, 180));
        Assert.Equal(4, ChartMath.LowerBound(c, 181));
        Assert.Equal(10, ChartMath.LowerBound(c, 99999));
        Assert.Equal(0, ChartMath.LowerBound(c, -5));
    }
}
