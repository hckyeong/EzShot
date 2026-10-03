using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoClipPlaybackSpeedTests
{
    // 목표 초로 역산한 배속도 원본·간격·다른 트랙을 보존하고 한 번에 복원합니다.
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3.125)]
    [InlineData(.5, 6)]
    public void TargetDurationUsesOutputSecondsAndSingleUndo(double globalSpeed, double seconds)
    {
        var editor = Create();
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = globalSpeed });
        var before = editor.Project;
        var clip = before.Clips[0];
        Assert.True(editor.SetClipDuration(clip.Id, seconds));
        var after = editor.Project;
        Assert.Equal(seconds, VideoTimelineLayout.GetClipDuration(after, after.Clips[0]).TotalSeconds, 6);
        Assert.Equal(clip.SourceIn, after.Clips[0].SourceIn);
        Assert.Equal(clip.SourceOut, after.Clips[0].SourceOut);
        Assert.Equal(clip.Start, after.Clips[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(1), after.Clips[1].Start - after.Clips[0].Start - VideoTimelineLayout.GetClipBaseDuration(after.Clips[0]));
        Assert.Equal(before.Clips[2], after.Clips[2]);
        Assert.False(editor.SetClipDuration(clip.Id, seconds));
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
    }

    // 한 프레임보다 짧거나 표현할 수 없는 길이는 이력과 전체 편집 상태를 바꾸지 않습니다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(.001)]
    public void InvalidTargetDurationIsAtomic(double seconds)
    {
        var editor = Create();
        var before = editor.Project;
        Assert.ThrowsAny<ArgumentException>(() => editor.SetClipDuration(before.Clips[0].Id, seconds));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 같은 트랙의 뒤쪽 간격과 다른 트랙을 보존하며 백 회 왕복해도 누적 오차가 없는지 확인한다.
    [Theory]
    [InlineData(.5)]
    [InlineData(1.37)]
    [InlineData(2)]
    public void SpeedRoundTripsPreserveGapsAndOtherTracks(double speed)
    {
        var editor = Create();
        var before = editor.Project;
        var selected = before.Clips[0];
        for (var i = 0; i < 100; i++)
        {
            Assert.True(editor.SetClipPlaybackSpeed(selected.Id, speed));
            var clips = editor.Project.Clips;
            Assert.Equal(selected.Start, clips[0].Start);
            Assert.Equal(selected.SourceIn, clips[0].SourceIn);
            Assert.Equal(selected.SourceOut, clips[0].SourceOut);
            Assert.Equal(TimeSpan.FromSeconds(1), clips[1].Start - clips[0].Start - VideoTimelineLayout.GetClipBaseDuration(clips[0]));
            Assert.Equal(before.Clips[2], clips[2]);
            Assert.True(editor.SetClipPlaybackSpeed(selected.Id, 1));
            Assert.Equal(before.Clips, editor.Project.Clips);
        }
        for (var i = 0; i < 200; i++) Assert.True(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.Equal(before.Clips, editor.Project.Clips);
        for (var i = 0; i < 200; i++) Assert.True(editor.Redo());
        Assert.Equal(before.Clips, editor.Project.Clips);
    }

    // 전체 배속과 클립 배속을 함께 적용한 원본 매핑 및 분할·트림을 확인한다.
    [Fact]
    public void MappingSplitAndTrimUseBothSpeeds()
    {
        var editor = Create();
        var id = editor.Project.Clips[0].Id;
        editor.SetClipPlaybackSpeed(id, 2);
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 2 });
        Assert.Equal(TimeSpan.FromSeconds(1), editor.GetClipStart(id));
        Assert.Equal(TimeSpan.FromSeconds(2), editor.GetClipEnd(id));
        Assert.Equal(TimeSpan.FromSeconds(3), editor.GetSourceTime(id, TimeSpan.FromSeconds(1.5)));
        Assert.True(editor.Split(TimeSpan.FromSeconds(1.5), id, true));
        var first = editor.Project.Clips[0];
        var second = editor.Project.Clips[1];
        Assert.Equal(2, first.PlaybackSpeed);
        Assert.Equal(2, second.PlaybackSpeed);
        Assert.Equal(first.SourceOut, second.SourceIn);
        Assert.Equal(editor.GetClipEnd(first.Id), editor.GetClipStart(second.Id));
        editor.Trim(second.Id, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(1.75), editor.GetClipStart(second.Id));
    }

    // 소수 배속의 연속 분할에서도 조각 경계가 서로 겹치지 않는지 확인한다.
    [Theory]
    [InlineData(.37)]
    [InlineData(.71)]
    [InlineData(1.37)]
    [InlineData(2.71)]
    public void FractionalSpeedRepeatedSplitsKeepAdjacentClipsValid(double speed)
    {
        var editor = Create();
        var id = editor.Project.Clips[0].Id;
        editor.SetClipPlaybackSpeed(id, speed);
        var original = editor.Project.Clips.ToArray();
        var changes = 0;
        for (var index = 1; index < 30; index++)
        {
            var clip = editor.Project.Clips.Where(c => c.TrackId == editor.Project.Clips[0].TrackId).MaxBy(c => VideoTimelineLayout.GetClipBaseDuration(c))!;
            var at = editor.GetClipStart(clip.Id) + VideoTimelineLayout.GetClipDuration(editor.Project, clip) / 2;
            if (!editor.Split(at, clip.Id, true)) break;
            changes++;
            VideoTimelineEditor.Validate(editor.Project);
            Assert.Equal(original[2], editor.Project.Clips.Single(c => c.Id == original[2].Id));
            Assert.Equal(original.Sum(c => (decimal)(c.SourceOut - c.SourceIn).Ticks),
                editor.Project.Clips.Sum(c => (decimal)(c.SourceOut - c.SourceIn).Ticks));
        }
        for (var index = 0; index < changes; index++) Assert.True(editor.Undo());
        Assert.Equal(original, editor.Project.Clips);
    }

    // 잘못된 배속과 변경 없는 명령은 프로젝트와 재실행 이력을 보존한다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.Epsilon)]
    [InlineData(double.MaxValue)]
    [InlineData(1000)]
    public void InvalidSpeedIsAtomic(double speed)
    {
        var editor = Create();
        var id = editor.Project.Clips[0].Id;
        editor.SetClipPlaybackSpeed(id, 2);
        editor.Undo();
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.SetClipPlaybackSpeed(id, speed));
        Assert.Same(before, editor.Project);
        Assert.False(editor.SetClipPlaybackSpeed(id, 1));
        Assert.True(editor.CanRedo);
        Assert.False(editor.CanUndo);
    }

    // 배속으로 줄어든 마지막 시각에 재생 선을 제한하고 한 번에 실행 취소한다.
    [Fact]
    public void PlayheadClampsAndBatchPlacementsAreAtomic()
    {
        var editor = Create();
        var placements = editor.Project.Placements.ToArray();
        editor.UpdatePlacements(placements.Select(p => p with { X = p.X + 5 }).ToArray());
        Assert.True(editor.Undo());
        Assert.Equal(placements, editor.Project.Placements);
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.UpdatePlacements([placements[0], placements[0]]));
        Assert.Throws<ArgumentException>(() => editor.UpdatePlacements([placements[0] with { X = 3 }, placements[1] with { Width = -1 }]));
        Assert.Same(before, editor.Project);
        Assert.True(editor.CanRedo);
        var last = editor.Project.Clips[1];
        editor.SetViewState(editor.Duration, 80);
        editor.SetClipPlaybackSpeed(last.Id, 2);
        Assert.Equal(editor.Duration, editor.Project.Playhead);
    }

    // 일정한 간격의 한 트랙과 독립 트랙을 구성한다.
    private static VideoTimelineEditor Create()
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "첫 트랙");
        var other = new VideoTimelineTrack(Guid.NewGuid(), "다른 트랙");
        var placements = new[] { new VideoPlacement(Guid.NewGuid(), 0, 0, 100, 100), new VideoPlacement(Guid.NewGuid(), 100, 0, 100, 100) };
        VideoTimelineClip[] clips = [
            new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TrackId: track.Id, PlacementId: placements[0].Id, Start: TimeSpan.FromSeconds(2)),
            new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(4), TrackId: track.Id, PlacementId: placements[0].Id, Start: TimeSpan.FromSeconds(7)),
            new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2), TrackId: other.Id, PlacementId: placements[1].Id)];
        return new(new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(), clips, TimeSpan.Zero, 80, [track, other], placements));
    }
}
