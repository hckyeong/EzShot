using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using Xunit.Abstractions;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineBoundaryTests
{
    private readonly ITestOutputHelper output;

    // 프레임 경계 및 성능 측정 결과를 테스트 출력에 연결한다.
    public VideoTimelineBoundaryTests(ITestOutputHelper output) => this.output = output;

    // 프레임률과 배속 조합마다 천 회의 분할·이동·트림을 검증한다.
    [Theory]
    [InlineData(30000, 1001, .5)]
    [InlineData(30000, 1001, 1.25)]
    [InlineData(30000, 1001, 2)]
    [InlineData(30, 1, .5)]
    [InlineData(30, 1, 1.25)]
    [InlineData(30, 1, 2)]
    [InlineData(60, 1, .5)]
    [InlineData(60, 1, 1.25)]
    [InlineData(60, 1, 2)]
    public void ThousandMixedEditsPreserveBoundsAndUndo(int numerator, int denominator, double speed)
    {
        var settings = new VideoProjectSettings(FrameRateNumerator: numerator, FrameRateDenominator: denominator, PlaybackSpeed: speed);
        var sourceDuration = TimeSpan.FromHours(1);
        var original = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, sourceDuration);
        var initial = VideoTimelineTestProject.Sequential(settings, [original]);
        original = initial.Clips[0];
        var editor = new VideoTimelineEditor(initial);
        var frameTicks = (decimal)TimeSpan.TicksPerSecond * denominator / numerator;
        var expectedSourceTicks = (decimal)sourceDuration.Ticks;
        var changes = 0;
        for (var i = 0; i < 1000; i++)
        {
            var splittable = editor.Project.Clips.MaxBy(c => (c.SourceOut - c.SourceIn).Ticks)!;
            var center = editor.GetClipStart(splittable.Id).Ticks +
                (long)decimal.Round((splittable.SourceOut - splittable.SourceIn).Ticks / (decimal)speed / 2);
            if (editor.Split(TimeSpan.FromTicks(center))) changes++;

            var movable = editor.Project.Clips[i % editor.Project.Clips.Count];
            var target = editor.Duration;
            if (editor.Move(movable.Id, target)) changes++;

            var trimmable = editor.Project.Clips.MaxBy(c => (c.SourceOut - c.SourceIn).Ticks)!;
            var trimTicks = Math.Max(1, (long)decimal.Round(frameTicks * (decimal)speed));
            var newIn = trimmable.SourceIn + TimeSpan.FromTicks(trimTicks);
            Assert.True(editor.Trim(trimmable.Id, newIn, trimmable.SourceOut, sourceDuration));
            expectedSourceTicks -= trimTicks;
            changes++;
            AssertProjectBounds(editor, sourceDuration);
            Assert.Equal(expectedSourceTicks, editor.Project.Clips.Sum(clip => (decimal)(clip.SourceOut - clip.SourceIn).Ticks));
        }
        var finalClips = editor.Project.Clips.ToArray();
        for (var i = 0; i < changes; i++) Assert.True(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.Equal(new[] { original }, editor.Project.Clips);
        Assert.Equal((long)decimal.Round(sourceDuration.Ticks / (decimal)speed), editor.Duration.Ticks);
        for (var i = 0; i < changes; i++) Assert.True(editor.Redo());
        Assert.False(editor.CanRedo);
        Assert.Equal(finalClips, editor.Project.Clips);
        output.WriteLine($"프레임률={numerator}/{denominator}, 배속={speed}, 명령={changes}, 최종클립={finalClips.Length}, 누적 시간 오차=0틱");
    }

    // 최소 길이 미달 배속 변경이 프로젝트와 취소 이력을 변경하지 않는지 확인한다.
    [Fact]
    public void RejectedSpeedChangePreservesStateAndRedo()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromTicks(333333), TimeSpan.Zero);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.MaxValue);
        editor.Undo();
        var snapshot = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 2 }));
        Assert.Same(snapshot, editor.Project);
        Assert.True(editor.CanRedo);
        Assert.True(editor.Redo());
        Assert.Equal(2, editor.Project.Clips.Count);
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.Empty(editor.Project.Clips);
    }

    // 표현할 수 없는 출력 길이를 기존 편집 상태를 바꾸기 전에 거부하는지 확인한다.
    [Fact]
    public void UnrepresentableDurationIsRejectedBeforeCommit()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: .5)));
        var original = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.Insert(Guid.NewGuid(), TimeSpan.MaxValue, TimeSpan.Zero));
        Assert.Same(original, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 음의 극단적인 탐색 위치도 원본 시작으로 안전하게 제한하는지 확인한다.
    [Fact]
    public void SourceMappingClampsExtremeNegativeTime()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.Zero);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.MaxValue);
        Assert.Equal(TimeSpan.Zero, editor.GetSourceTime(editor.Project.Clips[1].Id, TimeSpan.MinValue));
        Assert.Equal(TimeSpan.FromSeconds(2), editor.GetSourceTime(editor.Project.Clips[1].Id, TimeSpan.MaxValue));
    }

    // 관례적인 배속 범위 밖에서도 실제 출력 시간이 유효하면 허용한다.
    [Theory]
    [InlineData(.001)]
    [InlineData(1000)]
    public void FiniteSpeedOutsideConventionalRangeIsSupported(double speed)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: speed)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(60), TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(60 / speed), editor.Duration);
    }

    // 양의 유한 극단 배속은 실제 클립의 시간 제약으로 안전하게 거부한다.
    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(double.MaxValue)]
    public void ExtremeFiniteSpeedCannotCorruptProject(double speed)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: speed)));
        var original = editor.Project;
        Assert.Equal(TimeSpan.Zero, editor.Duration);
        Assert.Throws<ArgumentException>(() => editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.Zero));
        Assert.Same(original, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 메타데이터 크기와 편집 명령 지연을 클립 수별로 기록한다.
    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    public void MeasureMetadataAndCommandLatency(int count)
    {
        var asset = Guid.NewGuid();
        var clips = Enumerable.Range(0, count).Select(_ => new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.Zero, TimeSpan.FromSeconds(10))).ToArray();
        var project = VideoTimelineTestProject.Sequential(new(), clips);
        var editor = new VideoTimelineEditor(project);
        clips = project.Clips.ToArray();
        var byteCount = JsonSerializer.SerializeToUtf8Bytes(project).Length;
        editor.Move(clips[0].Id, editor.Duration);
        editor.Undo();
        var samples = new double[100];
        var beforeAllocation = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < samples.Length; i++)
        {
            var timestamp = Stopwatch.GetTimestamp();
            Assert.True(editor.Move(clips[0].Id, editor.Duration));
            Assert.True(editor.Undo());
            samples[i] = Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
        }
        var allocation = GC.GetAllocatedBytesForCurrentThread() - beforeAllocation;
        Array.Sort(samples);
        output.WriteLine($"측정 클립={count}, JSON바이트={byteCount}, 이동+취소중앙값ms={samples[50]:F4}, p95ms={samples[94]:F4}, 반복당할당바이트={allocation / samples.Length}");
        Assert.Equal(clips, editor.Project.Clips);
        Assert.InRange(byteCount, 1, count * 650 + 1000);
    }

    // 원본 범위·최소 길이와 빈 구간을 포함한 누적 경계의 일치를 확인한다.
    private static void AssertProjectBounds(VideoTimelineEditor editor, TimeSpan sourceDuration)
    {
        var project = editor.Project;
        var minimum = decimal.Floor((decimal)TimeSpan.TicksPerSecond * project.Settings.FrameRateDenominator *
            (decimal)project.Settings.PlaybackSpeed / project.Settings.FrameRateNumerator);
        var ids = new HashSet<Guid>();
        decimal sourceTicks = 0;
        foreach (var clip in project.Clips)
        {
            Assert.True(ids.Add(clip.Id));
            Assert.InRange(clip.SourceIn, TimeSpan.Zero, sourceDuration);
            Assert.InRange(clip.SourceOut, clip.SourceIn + TimeSpan.FromTicks(1), sourceDuration);
            Assert.True((clip.SourceOut - clip.SourceIn).Ticks >= minimum);
            Assert.True(clip.GapBefore >= TimeSpan.Zero);
            sourceTicks += (decimal)clip.GapBefore.Ticks + (clip.SourceOut - clip.SourceIn).Ticks;
        }
        var rawEnd = project.Clips.Max(c => (decimal)c.Start.Ticks + (c.SourceOut - c.SourceIn).Ticks);
        foreach (var clip in project.Clips)
            Assert.Equal((long)decimal.Round(clip.Start.Ticks / (decimal)project.Settings.PlaybackSpeed), editor.GetClipStart(clip.Id).Ticks);
        Assert.Equal((long)decimal.Round(rawEnd / (decimal)project.Settings.PlaybackSpeed), editor.Duration.Ticks);
    }
}
