using VdReplay.Core.Charting;

namespace VdReplay.Core.Tests;

public class ChartRenderKeyTests
{
    private static ChartRenderKey Base() => new(
        Right: 1000.5, BarW: 8, Auto: true, Lo: 100, Hi: 200, Width: 1600, Height: 900,
        Count: 1000, LastTime: 1_700_000_000, LastOpen: 150, LastHigh: 151, LastLow: 149, LastClose: 150.5, LastVolume: 120,
        CursorUs: 1_700_000_000_000_000, Version: 7, Hover: -1);

    [Fact]
    public void Nothing_drawn_yet_is_invalidated() => Assert.True(ChartRenderKey.Invalidated(null, Base()));

    [Fact]
    public void Same_state_is_not_invalidated() => Assert.False(ChartRenderKey.Invalidated(Base(), Base()));

    [Fact]
    public void Mouse_position_is_not_part_of_the_key_only_the_hovered_marker_is()
    {
        // dwa różne położenia kursora nad tym samym znacznikiem (albo bez znacznika) dają ten sam klucz
        var a = Base() with { Hover = 3 };
        var b = Base() with { Hover = 3 };
        Assert.False(ChartRenderKey.Invalidated(a, b));
        // wejście na inny znacznik albo zejście ze znacznika = nowy rysunek (zmiana podświetlenia)
        Assert.True(ChartRenderKey.Invalidated(a, Base() with { Hover = 4 }));
        Assert.True(ChartRenderKey.Invalidated(a, Base() with { Hover = -1 }));
    }

    [Fact]
    public void New_tick_invalidates()
    {
        var k = Base();
        Assert.True(ChartRenderKey.Invalidated(k, k with { LastClose = 150.75 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { LastHigh = 151.25 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { LastVolume = 121 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { CursorUs = k.CursorUs + 1000 }));
    }

    [Fact]
    public void New_or_removed_candle_invalidates()
    {
        var k = Base();
        Assert.True(ChartRenderKey.Invalidated(k, k with { Count = 1001, LastTime = k.LastTime + 300 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Count = 999, LastTime = k.LastTime - 300 }));   // cofanie replaya
    }

    [Fact]
    public void Pan_zoom_vertical_scale_and_resize_invalidate()
    {
        var k = Base();
        Assert.True(ChartRenderKey.Invalidated(k, k with { Right = k.Right + 1 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { BarW = 9 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Auto = false }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Lo = 101 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Hi = 201 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Width = 1601 }));
        Assert.True(ChartRenderKey.Invalidated(k, k with { Height = 901 }));
    }

    [Fact]
    public void Settings_or_theme_change_invalidates_through_the_version() =>
        Assert.True(ChartRenderKey.Invalidated(Base(), Base() with { Version = 8 }));
}
