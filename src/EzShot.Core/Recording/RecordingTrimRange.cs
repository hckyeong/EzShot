using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public readonly record struct RecordingTrimRange
{
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMilliseconds(100);
    public TimeSpan Start { get; }
    public TimeSpan End { get; }
    public TimeSpan TotalDuration { get; }
    public TimeSpan Duration => End - Start;
    public bool IsFullRange => TotalDuration >= MinimumDuration && Start == TimeSpan.Zero && End == TotalDuration;

    // Rust의 정규화된 결과를 기존 공개 구간 데이터로 변환합니다.
    private RecordingTrimRange(NativeRecordingTrimRange value)
    {
        Start = TimeSpan.FromTicks(value.Start);
        End = TimeSpan.FromTicks(value.End);
        TotalDuration = TimeSpan.FromTicks(value.Total);
    }

    // 공개 분해 연산의 시작·끝·전체 시간 순서를 유지합니다.
    public void Deconstruct(out TimeSpan start, out TimeSpan end, out TimeSpan totalDuration) =>
        (start, end, totalDuration) = (Start, End, TotalDuration);

    // 전체 구간의 최소 길이 검증을 Rust에서 수행합니다.
    public static RecordingTrimRange Full(TimeSpan totalDuration) =>
        new(NativeRecordingPolicy.Trim(0, totalDuration.Ticks, totalDuration.Ticks));

    // 지정 구간의 경계·최소 길이 정규화를 Rust에서 수행합니다.
    public static RecordingTrimRange Create(TimeSpan start, TimeSpan end, TimeSpan totalDuration) =>
        new(NativeRecordingPolicy.Trim(start.Ticks, end.Ticks, totalDuration.Ticks));
}
