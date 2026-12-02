using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineTimeTests
{
    // 원본·출력·길이와 실패 유형을 기존 소수 계산과 같은 입력으로 대조합니다.
    [Fact]
    public void ClipTimesAndDurationMatchExistingDecimalCalculations()
    {
        var random = new Random(7812);
        double[] speeds = [.0625, .1, .5, 1, 1.13, 1.37, 3d / 7, 16, 1e-28, 1e-29, 1e29, 0, -1, double.NaN, double.PositiveInfinity];
        long[] ticks = [long.MinValue, long.MinValue + 1, -10000001, -1, 0, 1, 333333, 10000001, long.MaxValue - 1, long.MaxValue];
        for (var index = 0; index < 600; index++)
        {
            var global = speeds[index % speeds.Length];
            var speed = speeds[(index / speeds.Length) % speeds.Length];
            var start = index < 100 ? ticks[index % ticks.Length] : random.NextInt64(-1000000000, 1000000000);
            var sourceIn = index < 100 ? ticks[(index + 3) % ticks.Length] : random.NextInt64(0, 1000000000);
            var sourceOut = index < 100 ? ticks[(index + 7) % ticks.Length] : sourceIn + random.NextInt64(1, 1000000000);
            var position = index < 100 ? ticks[(index + 5) % ticks.Length] : random.NextInt64(-1000000000, 2000000000);
            var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromTicks(sourceIn), TimeSpan.FromTicks(sourceOut),
                Start: TimeSpan.FromTicks(start), PlaybackSpeed: speed);
            var project = new VideoTimelineProject(Guid.NewGuid(), 1, new(100, 100, PlaybackSpeed: global), [clip], TimeSpan.Zero, 80);
            Compare(() => ReferenceTimelineLayout.GetClipStart(project, clip), () => VideoTimelineLayout.GetClipStart(project, clip));
            Compare(() => ReferenceTimelineLayout.GetClipEnd(project, clip), () => VideoTimelineLayout.GetClipEnd(project, clip));
            Compare(() => ReferenceTimelineLayout.GetClipBaseDuration(clip), () => VideoTimelineLayout.GetClipBaseDuration(clip));
            Compare(() => ReferenceTimelineLayout.GetClipDuration(project, clip), () => VideoTimelineLayout.GetClipDuration(project, clip));
            Compare(() => ReferenceTimelineLayout.GetSourceTime(project, clip, TimeSpan.FromTicks(position)),
                () => VideoTimelineLayout.GetSourceTime(project, clip, TimeSpan.FromTicks(position)));
            Compare(() => ReferenceTimelineLayout.RawDuration(project), () => project.RawDuration);
            Compare(() => ReferenceTimelineLayout.GetDuration(project), () => VideoTimelineLayout.GetDuration(project));
            Compare(() => ReferenceTimelineLayout.GetEffectiveSpeed(project, clip), () => VideoTimelineLayout.GetEffectiveSpeed(project, clip));
            Compare(() => ReferencePreviewCanonicalizer.SourceOriginTicks(clip), () => VideoPreviewCanonicalizer.SourceOriginTicks(clip));
        }
    }

    // 일반 편집 구간 안의 역변환과 절반 틱 경계를 집중 비교합니다.
    [Theory]
    [InlineData(.1, 1.37)] [InlineData(1.13, .25)] [InlineData(3, 2)] [InlineData(1, 1)]
    public void InteriorSourceSamplingAndDecimalOutputMatch(double global, double speed)
    {
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromTicks(12345), TimeSpan.FromTicks(100012345),
            Start: TimeSpan.FromTicks(333333), PlaybackSpeed: speed);
        var project = new VideoTimelineProject(Guid.NewGuid(), 1, new(100, 100, PlaybackSpeed: global), [clip], TimeSpan.Zero, 80);
        var start = ReferenceTimelineLayout.GetClipStart(project, clip).Ticks;
        var end = ReferenceTimelineLayout.GetClipEnd(project, clip).Ticks;
        for (var i = 0; i <= 100; i++)
        {
            var time = TimeSpan.FromTicks(start + (end - start) * i / 100);
            Assert.Equal(ReferenceTimelineLayout.GetSourceTime(project, clip, time), VideoTimelineLayout.GetSourceTime(project, clip, time));
        }
        foreach (var value in new[] { -12345.5m, -1.5m, -.5m, 0m, .5m, 1.5m, 12345.5m, decimal.MaxValue, decimal.MinValue })
            Compare(() => ReferenceTimelineLayout.OutputTime(value, speed).Ticks, () => NativeTimelineTime.OutputTime(value, speed));
        Assert.Equal(decimal.GetBits(ReferencePreviewCanonicalizer.SourceOriginTicks(clip)), decimal.GetBits(VideoPreviewCanonicalizer.SourceOriginTicks(clip)));
    }

    // 0 길이와 효과 끝 시각의 전체 길이 합성 규칙을 보존합니다.
    [Fact]
    public void EmptyAndEffectOnlyDurationsMatch()
    {
        var track = new VideoEffectTrack(Guid.NewGuid(), "효과");
        var effect = new VideoEffect(Guid.NewGuid(), track.Id, VideoEffectKind.Blur, TimeSpan.Zero, TimeSpan.FromTicks(123456789), 0, 0, 1, 1, new());
        foreach (var speed in new[] { 0d, 1, double.Epsilon, double.MaxValue })
        {
            var project = new VideoTimelineProject(Guid.NewGuid(), 1, new(100, 100, PlaybackSpeed: speed), [], TimeSpan.Zero, 80,
                effects: [effect], effectTracks: [track]);
            Compare(() => ReferenceTimelineLayout.GetDuration(project), () => VideoTimelineLayout.GetDuration(project));
        }
    }

    // 정상 결과와 오버플로·0 나누기의 내부 예외까지 함께 비교합니다.
    private static void Compare<T>(Func<T> reference, Func<T> native)
    {
        T? expected = default, actual = default;
        var before = Record.Exception(() => expected = reference());
        var after = Record.Exception(() => actual = native());
        Assert.Equal(before?.GetType(), after?.GetType());
        Assert.Equal(before?.InnerException?.GetType(), after?.InnerException?.GetType());
        if (before is null) Assert.Equal(expected, actual);
    }
}
