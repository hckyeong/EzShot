// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
using System.Globalization;

namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RecordingPlaybackSpeedPolicy
{
    // 문화권에 관계없이 소수점으로 입력한 양의 유한 배속을 읽습니다.
    public static double Parse(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
        {
            throw new ArgumentException("배속은 소수점(.)을 사용하는 양수로 입력해 주세요.", nameof(text));
        }

        Validate(speed);
        return speed;
    }

    // 범위를 임의로 제한하거나 반올림하지 않고 유효한 배속인지 검사합니다.
    public static void Validate(double playbackSpeed)
    {
        if (!double.IsFinite(playbackSpeed) || playbackSpeed <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(playbackSpeed), "배속은 0보다 큰 유한한 수여야 합니다.");
        }
    }

    // 배속 적용 길이를 계산하고 시간 표현 범위와 최소 출력 길이를 검사합니다.
    public static TimeSpan CalculateOutputDuration(TimeSpan sourceDuration, double playbackSpeed, int outputFrameRate)
    {
        Validate(playbackSpeed);
        if (sourceDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceDuration), "원본 길이는 0보다 커야 합니다.");
        }

        if (outputFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputFrameRate), "출력 프레임률은 0보다 커야 합니다.");
        }

        var ticks = sourceDuration.Ticks / playbackSpeed;
        var minimumTicks = Math.Max(RecordingTrimRange.MinimumDuration.Ticks,
            Math.Ceiling((double)TimeSpan.TicksPerSecond / outputFrameRate));
        if (playbackSpeed == 1 && sourceDuration.Ticks >= minimumTicks)
        {
            return sourceDuration;
        }

        if (!double.IsFinite(ticks) || ticks >= (double)long.MaxValue || ticks < minimumTicks)
        {
            throw new ArgumentOutOfRangeException(nameof(playbackSpeed),
                "배속 적용 길이는 표현 가능한 시간 범위 안이며 최소 100ms 및 출력 한 프레임 이상이어야 합니다.");
        }

        return TimeSpan.FromTicks((long)Math.Round(ticks));
    }

    // 저장과 화면 표시에서 배속의 왕복 변환 정밀도를 보존합니다.
    public static string Format(double playbackSpeed)
    {
        Validate(playbackSpeed);
        return playbackSpeed.ToString("R", CultureInfo.InvariantCulture);
    }
}
