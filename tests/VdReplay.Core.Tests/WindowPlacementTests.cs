using VdReplay.Core.Settings;

namespace VdReplay.Core.Tests;

public class WindowPlacementTests
{
    private static readonly Area Primary = new(0, 0, 1920, 1040);
    private static readonly IReadOnlyList<Area> Screens = [Primary, new Area(1920, 0, 1920, 1080)];

    [Fact]
    public void VisibleWindow_IsUnchanged()
    {
        var w = new Area(100, 100, 1400, 800);
        Assert.Equal(w, WindowPlacement.EnsureVisible(w, Screens, Primary));
    }

    [Fact]
    public void WindowOnSecondScreen_IsUnchanged()
    {
        var w = new Area(2000, 50, 1400, 800);
        Assert.Equal(w, WindowPlacement.EnsureVisible(w, Screens, Primary));
    }

    [Fact]
    public void WindowOffScreen_IsCenteredOnPrimary()
    {
        var r = WindowPlacement.EnsureVisible(new Area(-5000, -5000, 1400, 800), Screens, Primary);
        Assert.Equal(new Area(260, 120, 1400, 800), r);
    }

    [Fact]
    public void BarelyVisibleWindow_IsMoved()
    {
        var r = WindowPlacement.EnsureVisible(new Area(3800, 50, 1400, 800), [Primary], Primary);
        Assert.InRange(r.Left, 0, 1920);
    }

    [Fact]
    public void OversizedOffscreenWindow_IsClampedToPrimary()
    {
        var r = WindowPlacement.EnsureVisible(new Area(-9000, 0, 5000, 3000), [Primary], Primary);
        Assert.Equal(new Area(0, 0, 1920, 1040), r);
    }
}
