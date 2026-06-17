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
}
