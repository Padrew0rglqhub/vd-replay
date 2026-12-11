using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

public class ScrollToLastTests
{
    [Theory]
    [InlineData(500, 1000, 8)]
    [InlineData(37, 1000, 8)]      // niewiele świec (replay tuż po starcie)
    [InlineData(20000, 1000, 2)]   // ciasny zoom
    [InlineData(500, 1000, 40)]    // 25 świec w widoku
    public void Last_Candle_Sits_At_The_Right_Edge_With_The_Start_Margin_And_Zoom_Is_Kept(int count, double plotW, double barW)
    {
        var right = ChartMath.RightForLast(count, 5, plotW, barW);
        var visible = plotW / barW;
        Assert.True(right >= count - 1e-9, "ostatnia świeca w widoku");
        Assert.Equal(Math.Min(count + 5, count + visible * 0.5), right, 6);   // margines jak przy starcie, najwyżej pół ekranu
        // pozycja środka ostatniej świecy: PlotW - (right - (n - 0.5)) * barW
        var x = plotW - (right - (count - 0.5)) * barW;
        Assert.InRange(x, 0, plotW);
    }

    [Fact]
    public void Moving_T_Back_Or_Forward_Gives_A_Right_Index_That_Follows_The_Count()
    {
        var a = ChartMath.RightForLast(300, 5, 1000, 8); var b = ChartMath.RightForLast(120, 5, 1000, 8);
        Assert.Equal(305, a, 6); Assert.Equal(125, b, 6);
    }

    [Fact]
    public void After_Scrolling_Away_The_Same_Call_Returns_To_The_Same_Place()
    {
        var home = ChartMath.RightForLast(400, 5, 900, 9);
        var away = ChartMath.ClampRight(home - 150, 400, 900, 9);
        Assert.NotEqual(home, away);
        Assert.Equal(home, ChartMath.RightForLast(400, 5, 900, 9), 9);
    }
}
