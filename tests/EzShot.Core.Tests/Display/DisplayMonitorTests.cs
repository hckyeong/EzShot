using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.Core.Tests.Display;

public sealed class DisplayMonitorTests
{
    [Fact]
    public void CreateDisplayName_Uses_One_Based_Index()
    {
        Assert.Equal("모니터 1", DisplayMonitor.CreateDisplayName(0));
        Assert.Equal("모니터 2", DisplayMonitor.CreateDisplayName(1));
    }

    [Fact]
    public void CreateDisplayName_Throws_Korean_Message_For_Negative_Index()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => DisplayMonitor.CreateDisplayName(-1));

        Assert.Contains("모니터 인덱스는 0 이상이어야 합니다.", exception.Message);
    }

    [Fact]
    public void Constructor_Stores_Name_Bounds_And_Primary_Flag()
    {
        var rect = new ScreenRect(10, 20, 1920, 1080);

        var monitor = new DisplayMonitor("모니터 1", rect, true);

        Assert.Equal("모니터 1", monitor.Name);
        Assert.Equal(rect, monitor.Bounds);
        Assert.True(monitor.IsPrimary);
    }
}
