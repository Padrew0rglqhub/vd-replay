using VdReplay.Core.Charting;
using VdReplay.Core.OrderFlow;
using Xunit;

namespace VdReplay.Core.Tests;

public class IndicatorLookTests
{
    [Fact]
    public void Visibility_Default_Shows_Every_Interval_And_Ranges_Filter_By_Unit()
    {
        var v = new IntervalVisibility();
        Assert.True(v.IsDefault);
        Assert.All(ChartInterval.Presets, iv => Assert.True(v.Shows(iv)));
        v.MinutesTo = 15; v.Hours = false;
        Assert.True(v.Shows(ChartInterval.M15)); Assert.False(v.Shows(ChartInterval.M30));
        Assert.False(v.Shows(ChartInterval.H1)); Assert.True(v.Shows(ChartInterval.D1));
    }

    [Fact]
    public void Visibility_Normalize_Clamps_And_Swaps_Range()
    {
        var v = new IntervalVisibility { MinutesFrom = 30, MinutesTo = 5, DaysTo = 999 };
        v.Normalize();
        Assert.Equal((5, 30), (v.MinutesFrom, v.MinutesTo));
        Assert.Equal(IntervalVisibility.MaxDays, v.DaysTo);
    }

    [Fact]
    public void CopyLook_Moves_Only_The_Given_Indicator()
    {
        var src = new IndicatorSettings { Reset = CvdReset.None, CvdMa = true };
        src.SetColor("cvd.up", "#2962FF"); src.SetColor("delta.up", "#FF9800");
        src.VisibilityOf(IndicatorRegistry.Cvd).Hours = false;
        var dst = new IndicatorSettings();
        dst.SetColor("delta.up", "#00BCD4");
        IndicatorLook.CopyLook(src, dst, IndicatorRegistry.Cvd);
        Assert.Equal(CvdReset.None, dst.Reset); Assert.True(dst.CvdMa);
        Assert.Equal("#2962FF", dst.ColorOf("cvd.up"));
        Assert.Equal("#00BCD4", dst.ColorOf("delta.up"));   // inny wskaźnik nietknięty
        Assert.False(dst.ShowsOn(IndicatorRegistry.Cvd, ChartInterval.H1));
        // reset do fabrycznych
        IndicatorLook.CopyLook(new IndicatorSettings(), dst, IndicatorRegistry.Cvd);
        Assert.Null(dst.ColorOf("cvd.up")); Assert.True(dst.ShowsOn(IndicatorRegistry.Cvd, ChartInterval.H1)); Assert.Equal(CvdReset.TradingDay, dst.Reset);
    }

    [Fact]
    public void Clone_Copies_Colors_And_Visibility_Deeply()
    {
        var s = new IndicatorSettings();
        s.SetColor("volume.up", "#123456"); s.VisibilityOf("volume").Days = false;
        var c = s.Clone();
        s.SetColor("volume.up", null); s.VisibilityOf("volume").Days = true;
        Assert.Equal("#123456", c.ColorOf("volume.up")); Assert.False(c.VisibilityOf("volume").Days);
        Assert.True(c.HasState);
    }
}
