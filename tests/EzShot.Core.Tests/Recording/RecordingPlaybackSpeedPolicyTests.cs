using System.Globalization;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingPlaybackSpeedPolicyTests
{
    // 문화권과 무관한 소수 입력 및 왕복 변환 정밀도를 확인합니다.
    [Theory]
    [InlineData("ko-KR")]
    [InlineData("de-DE")]
    public void ParseAndFormatPreservePrecision(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            const string value = "1.2345678901234567";
            Assert.Equal(value, RecordingPlaybackSpeedPolicy.Format(RecordingPlaybackSpeedPolicy.Parse(value)));
            Assert.Equal(0.3, RecordingPlaybackSpeedPolicy.Parse("0.3"));
            Assert.Throws<ArgumentException>(() => RecordingPlaybackSpeedPolicy.Parse("1,37"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // 비어 있거나 양의 유한수가 아닌 입력을 거부합니다.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e999")]
    public void ParseRejectsInvalidValues(string value)
    {
        Assert.ThrowsAny<ArgumentException>(() => RecordingPlaybackSpeedPolicy.Parse(value));
    }

    // 배속 자체에는 임의 상한이나 하한을 두지 않습니다.
    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(double.MaxValue)]
    [InlineData(1.37)]
    public void ValidateAcceptsEveryPositiveFiniteValue(double speed)
    {
        RecordingPlaybackSpeedPolicy.Validate(speed);
        Assert.Equal(speed, RecordingPlaybackSpeedPolicy.Parse(RecordingPlaybackSpeedPolicy.Format(speed)));
    }

    // 최소 길이와 한 프레임 기준의 경계에서 계산 결과를 검증합니다.
    [Fact]
    public void DurationHonorsBothMinimums()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(100), RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 10, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 10.01, 30));
        Assert.Equal(TimeSpan.FromMilliseconds(200), RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 5.01, 5));
        Assert.Equal(TimeSpan.MaxValue, RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.MaxValue, 1, 30));
    }

    // 과도한 가감속 및 잘못된 원본 길이나 프레임률을 거부합니다.
    [Fact]
    public void DurationRejectsUnrepresentableResults()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), double.Epsilon, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.MaxValue, 0.5, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), double.MaxValue, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.Zero, 1, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 1, 0));
    }
}
