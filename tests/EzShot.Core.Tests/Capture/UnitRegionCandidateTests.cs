using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class UnitRegionCandidateTests
{
    [Fact]
    public void TryCreate_Accepts_Candidate_Larger_Than_One_Pixel()
    {
        var virtualScreen = new ScreenRect(0, 0, 1920, 1080);
        var bounds = new ScreenRect(100, 120, 320, 240);

        var accepted = UnitRegionCandidate.TryCreate(
            bounds,
            UnitRegionSource.AutomationElement,
            "버튼",
            virtualScreen,
            out var candidate);

        Assert.True(accepted);
        Assert.NotNull(candidate);
        Assert.Equal(bounds, candidate.Bounds);
        Assert.Equal(UnitRegionSource.AutomationElement, candidate.Source);
        Assert.Equal("버튼", candidate.Name);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 10)]
    [InlineData(10, 0)]
    [InlineData(10, 1)]
    public void TryCreate_Rejects_Candidate_That_Is_Not_Larger_Than_One_Pixel(int width, int height)
    {
        var virtualScreen = new ScreenRect(0, 0, 1920, 1080);

        var accepted = UnitRegionCandidate.TryCreate(
            new ScreenRect(10, 10, width, height),
            UnitRegionSource.Window,
            null,
            virtualScreen,
            out var candidate);

        Assert.False(accepted);
        Assert.Null(candidate);
    }

    [Fact]
    public void TryCreate_Clips_Candidate_To_Virtual_Screen()
    {
        var virtualScreen = new ScreenRect(0, 0, 500, 400);

        var accepted = UnitRegionCandidate.TryCreate(
            new ScreenRect(-20, 10, 100, 120),
            UnitRegionSource.Window,
            "창",
            virtualScreen,
            out var candidate);

        Assert.True(accepted);
        Assert.NotNull(candidate);
        Assert.Equal(new ScreenRect(0, 10, 80, 120), candidate.Bounds);
    }

    [Fact]
    public void TryCreate_Rejects_Candidate_Outside_Virtual_Screen()
    {
        var virtualScreen = new ScreenRect(0, 0, 500, 400);

        var accepted = UnitRegionCandidate.TryCreate(
            new ScreenRect(600, 10, 100, 120),
            UnitRegionSource.Fallback,
            null,
            virtualScreen,
            out var candidate);

        Assert.False(accepted);
        Assert.Null(candidate);
    }
}
