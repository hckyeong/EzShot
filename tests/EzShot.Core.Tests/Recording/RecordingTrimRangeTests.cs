using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingTrimRangeTests
{
    [Fact]
    public void Full_Covers_Entire_Duration()
    {
        var duration = TimeSpan.FromSeconds(12);

        var range = RecordingTrimRange.Full(duration);

        Assert.Equal(TimeSpan.Zero, range.Start);
        Assert.Equal(duration, range.End);
        Assert.Equal(duration, range.Duration);
        Assert.True(range.IsFullRange);
    }

    [Fact]
    public void Create_Clamps_Start_And_End_To_Total_Duration()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(-2),
            TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.Zero, range.Start);
        Assert.Equal(TimeSpan.FromSeconds(10), range.End);
        Assert.Equal(TimeSpan.FromSeconds(10), range.Duration);
    }

    [Fact]
    public void Create_Maintains_Minimum_Duration_When_End_Is_Before_Start()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(7),
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(7), range.Start);
        Assert.Equal(TimeSpan.FromSeconds(7.1), range.End);
        Assert.Equal(TimeSpan.FromSeconds(0.1), range.Duration);
    }

    [Fact]
    public void Create_Moves_Start_Back_When_Minimum_Duration_Would_Exceed_Total()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(9.98),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(9.9), range.Start);
        Assert.Equal(TimeSpan.FromSeconds(10), range.End);
        Assert.Equal(TimeSpan.FromSeconds(0.1), range.Duration);
    }

    [Fact]
    public void Full_Throws_For_Zero_Duration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTrimRange.Full(TimeSpan.Zero));
    }
}
