using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScreenRectTests
{
    [Fact]
    public void FromPoints_Normalizes_Dragged_Reverse_Direction()
    {
        var rect = ScreenRect.FromPoints(300, 220, 100, 80);

        Assert.Equal(100, rect.X);
        Assert.Equal(80, rect.Y);
        Assert.Equal(200, rect.Width);
        Assert.Equal(140, rect.Height);
    }

    [Fact]
    public void IsTooSmall_Returns_True_When_Size_Is_Below_Minimum()
    {
        var rect = new ScreenRect(10, 10, 4, 8);

        Assert.True(rect.IsTooSmall(8));
    }

    [Fact]
    public void ClipTo_Returns_Intersection_When_Rectangle_Partially_Exceeds_Bounds()
    {
        var rect = new ScreenRect(-20, 10, 100, 120);
        var bounds = new ScreenRect(0, 0, 500, 400);

        var clipped = rect.ClipTo(bounds);

        Assert.Equal(new ScreenRect(0, 10, 80, 120), clipped);
    }

    [Fact]
    public void ClipTo_Returns_Zero_Size_When_Rectangle_Is_Outside_Bounds()
    {
        var rect = new ScreenRect(600, 10, 100, 120);
        var bounds = new ScreenRect(0, 0, 500, 400);

        var clipped = rect.ClipTo(bounds);

        Assert.Equal(new ScreenRect(500, 10, 0, 120), clipped);
    }

    [Fact]
    public void ClipTo_Returns_Original_Rectangle_When_Already_Inside_Bounds()
    {
        var rect = new ScreenRect(10, 20, 100, 120);
        var bounds = new ScreenRect(0, 0, 500, 400);

        var clipped = rect.ClipTo(bounds);

        Assert.Equal(rect, clipped);
    }

    [Fact]
    public void ClipTo_Returns_Intersection_When_Rectangle_Exceeds_Right_And_Bottom_Bounds()
    {
        var rect = new ScreenRect(450, 350, 100, 100);
        var bounds = new ScreenRect(0, 0, 500, 400);

        var clipped = rect.ClipTo(bounds);

        Assert.Equal(new ScreenRect(450, 350, 50, 50), clipped);
    }

    [Fact]
    public void ClipTo_Returns_Zero_Size_When_Rectangle_Is_Outside_Top_Left_Bounds()
    {
        var rect = new ScreenRect(-200, -100, 50, 40);
        var bounds = new ScreenRect(0, 0, 500, 400);

        var clipped = rect.ClipTo(bounds);

        Assert.Equal(new ScreenRect(0, 0, 0, 0), clipped);
    }
}
