using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingTrimRangeTests
{
    [Fact]
    public void RecordingTrimRange_Does_Not_Expose_Public_TimeSpan_Constructor()
    {
        var constructor = typeof(RecordingTrimRange).GetConstructor(new[]
        {
            typeof(TimeSpan),
            typeof(TimeSpan),
            typeof(TimeSpan)
        });

        Assert.Null(constructor);
    }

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
    public void Deconstruct_Returns_Start_End_And_Total_Duration()
    {
        var range = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(10));

        var (start, end, totalDuration) = range;

        Assert.Equal(TimeSpan.FromSeconds(1), start);
        Assert.Equal(TimeSpan.FromSeconds(4), end);
        Assert.Equal(TimeSpan.FromSeconds(10), totalDuration);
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
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => RecordingTrimRange.Full(TimeSpan.Zero));

        Assert.Equal("totalDuration", exception.ParamName);
        Assert.Contains("전체 녹화 시간은 0보다 커야 합니다.", exception.Message);
    }

    [Fact]
    public void Full_Throws_For_Duration_Shorter_Than_Minimum()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingTrimRange.Full(TimeSpan.FromMilliseconds(99)));

        Assert.Equal("totalDuration", exception.ParamName);
        Assert.Contains("전체 녹화 시간은 최소 100ms 이상이어야 합니다.", exception.Message);
    }

    [Fact]
    public void Create_Throws_For_Invalid_Total_Duration()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingTrimRange.Create(
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(50)));

        Assert.Equal("totalDuration", exception.ParamName);
        Assert.Contains("전체 녹화 시간은 최소 100ms 이상이어야 합니다.", exception.Message);
    }

    [Fact]
    public void Default_Range_Is_Not_Full_And_Has_Zero_Duration()
    {
        var range = default(RecordingTrimRange);

        Assert.Equal(TimeSpan.Zero, range.Duration);
        Assert.False(range.IsFullRange);
    }
}
