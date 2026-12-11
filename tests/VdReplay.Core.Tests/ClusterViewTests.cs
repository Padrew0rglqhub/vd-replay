using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;

namespace VdReplay.Core.Tests;

public class ClusterViewTests
{
    [Theory]
    [InlineData(0.25, 1, 600.0, 0.25 * 600 / 11)]
    [InlineData(0.25, 4, 600.0, 4 * 0.25 * 600 / 11)]
    [InlineData(0.1, 1, 440.0, 0.1 * 440 / 11)]
    public void PriceSpan_GivesTargetRowHeight(double tick, int step, double priceH, double expected)
    {
        var span = ClusterView.PriceSpan(tick, step, priceH, candleRange: 1);
        Assert.Equal(expected, span, 6);
        Assert.Equal(ClusterView.TargetCellH, ClusterView.CellHeight(tick, step, span, priceH), 6);
    }

    [Fact]
    public void PriceSpan_CustomStep_MeansMoreTicksPerRow_SoLessZoomIn()
    {
        var s1 = ClusterView.PriceSpan(0.25, 1, 600, 1);
        var s4 = ClusterView.PriceSpan(0.25, 4, 600, 1);
        Assert.Equal(4 * s1, s4, 6);
    }

    [Fact]
    public void PriceSpan_WideCandle_WidensButKeepsTextReadable()
    {
        var span = ClusterView.PriceSpan(0.25, 1, 600, candleRange: 40);   // 40 pkt > 12 pkt przy wierszu 11 px
        Assert.True(span >= 40 * 1.08 - 1e-9 || ClusterView.CellHeight(0.25, 1, span, 600) >= ClusterView.MinTextCellH - 1e-9);
        Assert.True(ClusterView.CellHeight(0.25, 1, span, 600) >= ClusterView.MinTextCellH - 1e-9);
        var span2 = ClusterView.PriceSpan(0.25, 1, 600, candleRange: 20);   // 21,6 pkt > 600/10*0,25 = 15 pkt: poszerza tylko do wiersza 10 px
        Assert.Equal(600 / ClusterView.MinTextCellH * 0.25, span2, 6);
    }

    [Theory]
    [InlineData(FpPlacement.Left, true, 4)]
    [InlineData(FpPlacement.Centered, true, 5)]
    [InlineData(FpPlacement.Right, false, 6)]
    public void RequiredBarW_FitsTextAtTargetFont(FpPlacement p, bool both, int chars)
    {
        var w = ClusterView.RequiredBarW(ClusterView.TargetCellH, chars, p, both, 220);
        Assert.InRange(w, ClusterView.MinCellsBarW, 220);
        var fs = ClusterView.CellFontSize(ClusterView.TargetCellH, ClusterView.HalfWidth(w, p, both), chars);
        Assert.True(fs >= 8.8 - 1e-9, $"font {fs}");
        if (w > ClusterView.MinCellsBarW)   // o piksel węższa: tekst już się nie mieści w pełnym rozmiarze
            Assert.True(ClusterView.CellFontSize(ClusterView.TargetCellH, ClusterView.HalfWidth(w - 1, p, both), chars) < 8.8);
    }

    [Fact]
    public void RequiredBarW_MoreDigits_NeedsWiderCandle_AndIsCapped()
    {
        var a = ClusterView.RequiredBarW(11, 3, FpPlacement.Left, true, 220);
        var b = ClusterView.RequiredBarW(11, 6, FpPlacement.Left, true, 220);
        Assert.True(b > a);
        Assert.Equal(100, ClusterView.RequiredBarW(11, 30, FpPlacement.Left, true, 100));
    }

    [Fact]
    public void Anchor_KeepsCandleAtScreenX()
    {
        const double plotW = 1000, barW = 90;
        var right = ClusterView.RightFor(400, 640, plotW, barW);
        var x = plotW - (right - (400 + 0.5)) * barW;   // XCenter(400)
        Assert.Equal(640, x, 6);
    }

    [Fact]
    public void AnchorX_ClampsSlotInsidePlot_AndLeavesRoomForNextCandle()
    {
        Assert.Equal(45 + 2, ClusterView.AnchorX(5, 1000, 90, false), 6);
        Assert.Equal(1000 - 45 - 2, ClusterView.AnchorX(990, 1000, 90, false), 6);
        Assert.Equal(1000 - 90 * 0.75, ClusterView.AnchorX(990, 1000, 90, true), 6);
        Assert.Equal(50, ClusterView.AnchorX(10, 100, 200, false), 6);   // slot szerszy niż pole
    }

    [Fact]
    public void Center_And_Recenter()
    {
        var (lo, hi) = ClusterView.Center(100, 110, 20);
        Assert.Equal(95, lo, 9); Assert.Equal(115, hi, 9);
        Assert.False(ClusterView.NeedsRecenter(102, 108, lo, hi));
        Assert.True(ClusterView.NeedsRecenter(102, 113, lo, hi));
        Assert.True(ClusterView.NeedsRecenter(96, 108, lo, hi));
    }

    [Fact]
    public void Restore_ReturnsExactlyTheSavedView_EvenAfterUserChangedIt()
    {
        var saved = new ChartViewState(Right: 150.5, BarW: 8, Auto: false, Lo: 100, Hi: 130, FollowSpan: 0, Count: 400);
        var r = saved.Restored(400);
        Assert.Equal(saved, r);
    }

    [Fact]
    public void Restore_ViewAtTail_FollowsNewCandles_ButScrolledBackViewDoesNot()
    {
        var tail = new ChartViewState(405, 8, true, 0, 0, 0, 400);
        Assert.Equal(412, tail.Restored(407).Right, 9);
        var back = new ChartViewState(300, 8, true, 0, 0, 0, 400);
        Assert.Equal(300, back.Restored(407).Right, 9);
        Assert.Equal(407, back.Restored(407).Count);
    }
}
