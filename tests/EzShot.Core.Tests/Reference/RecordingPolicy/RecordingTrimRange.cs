// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public readonly record struct RecordingTrimRange
{
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMilliseconds(100);

    public TimeSpan Start { get; }

    public TimeSpan End { get; }

    public TimeSpan TotalDuration { get; }

    public TimeSpan Duration => End - Start;

    public bool IsFullRange => TotalDuration >= MinimumDuration && Start == TimeSpan.Zero && End == TotalDuration;

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private RecordingTrimRange(TimeSpan start, TimeSpan end, TimeSpan totalDuration)
    {
        Start = start;
        End = end;
        TotalDuration = totalDuration;
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public void Deconstruct(out TimeSpan start, out TimeSpan end, out TimeSpan totalDuration)
    {
        start = Start;
        end = End;
        totalDuration = TotalDuration;
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static RecordingTrimRange Full(TimeSpan totalDuration)
    {
        ValidateTotalDuration(totalDuration);
        return new RecordingTrimRange(TimeSpan.Zero, totalDuration, totalDuration);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static RecordingTrimRange Create(TimeSpan start, TimeSpan end, TimeSpan totalDuration)
    {
        ValidateTotalDuration(totalDuration);

        var normalizedStart = Clamp(start, TimeSpan.Zero, totalDuration);
        var normalizedEnd = Clamp(end, TimeSpan.Zero, totalDuration);

        if (normalizedEnd - normalizedStart < MinimumDuration)
        {
            normalizedEnd = normalizedStart + MinimumDuration;
            if (normalizedEnd > totalDuration)
            {
                normalizedEnd = totalDuration;
                normalizedStart = totalDuration - MinimumDuration;
            }
        }

        return new RecordingTrimRange(normalizedStart, normalizedEnd, totalDuration);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static void ValidateTotalDuration(TimeSpan totalDuration)
    {
        if (totalDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(totalDuration), "전체 녹화 시간은 0보다 커야 합니다.");
        }

        if (totalDuration < MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(totalDuration), "전체 녹화 시간은 최소 100ms 이상이어야 합니다.");
        }
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min)
        {
            return min;
        }

        if (value > max)
        {
            return max;
        }

        return value;
    }
}
