using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.Core.Tests.Display;

public sealed class WindowPlacementPolicyTests
{
    [Fact]
    public void ResolveVisibleBounds_Keeps_Window_When_Enough_Area_Is_Visible()
    {
        var requested = new ScreenRect(100, 120, 1040, 720);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(0, 0, 1920, 1080), true)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(requested, resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Centers_Window_On_Primary_Monitor_When_Offscreen()
    {
        var requested = new ScreenRect(4000, 3000, 1040, 720);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(0, 0, 1920, 1080), true)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(new ScreenRect(440, 180, 1040, 720), resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Uses_First_Monitor_When_Primary_Is_Not_Marked()
    {
        var requested = new ScreenRect(-3000, -2000, 1200, 620);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(100, 50, 1600, 900), false)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(new ScreenRect(300, 190, 1200, 620), resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Returns_Requested_When_Monitor_List_Is_Empty()
    {
        var requested = new ScreenRect(4000, 3000, 1040, 720);

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, Array.Empty<DisplayMonitor>());

        Assert.Equal(requested, resolved);
    }
}
