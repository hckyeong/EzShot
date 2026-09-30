using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineGapTests
{
    // 비어 있는 시간축과 마지막 클립 뒤의 원하는 위치에 실제 여백을 만든다.
    [Fact]
    public void InsertBeyondEndPreservesLeadingAndMiddleGaps()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(8));
        Assert.Equal(new[] { 3d, 8d }, editor.Project.Clips.Select(clip => clip.Start.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(8), editor.GetClipStart(editor.Project.Clips[1].Id));
        Assert.Equal(TimeSpan.FromSeconds(9), editor.Duration);
    }

    // 충분한 빈 구간으로 삽입하면 뒤쪽 클립을 밀지 않는다.
    [Fact]
    public void InsertingIntoGapKeepsFollowingClipsAtTheirTimes()
    {
        var editor = TwoClips();
        var last = editor.Project.Clips[1].Id;
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { 0d, 6d, 3d }, editor.Project.Clips.Select(clip => clip.Start.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.GetClipStart(last));
        Assert.Equal(TimeSpan.FromSeconds(8), editor.Duration);
    }

    // 여백보다 긴 클립도 새 트랙에 넣어 이웃 시작을 보존한다.
    [Fact]
    public void InsertingAcrossGapPreservesAllNeighbors()
    {
        var editor = TwoClips();
        var middle = editor.Project.Clips[1].Id;
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(12));
        var last = editor.Project.Clips[^1].Id;
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.GetClipStart(middle));
        Assert.Equal(TimeSpan.FromSeconds(12), editor.GetClipStart(last));
    }

    // 이동과 삭제가 다른 클립의 절대 위치를 보존하며 실행 취소로 여백까지 복구된다.
    [Fact]
    public void MoveAndRemoveLeaveGapsAndUndoRestoresThem()
    {
        var editor = TwoClips();
        var initial = editor.Project.Clips.ToArray();
        var first = initial[0].Id;
        var last = initial[1].Id;
        Assert.True(editor.Move(first, TimeSpan.FromSeconds(3)));
        Assert.Equal(TimeSpan.FromSeconds(3), editor.GetClipStart(first));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.GetClipStart(last));
        Assert.True(editor.Remove(first));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.Project.Clips.Single().Start);
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.Equal(initial, editor.Project.Clips);
        Assert.True(editor.Redo());
        Assert.Equal(TimeSpan.FromSeconds(3), editor.GetClipStart(first));
    }

    // 자신의 이전 구간 안에서도 클립을 옮겨 앞쪽에 빈 공간을 만들 수 있다.
    [Fact]
    public void MoveInsideFormerRangeUsesRequestedStart()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero);
        Assert.True(editor.Move(editor.Project.Clips[0].Id, TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromSeconds(1), editor.Project.Clips[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(6), editor.Duration);
    }

    // 빈 구간 분할은 무효이며 실제 클립 분할은 여백과 원본 범위를 유지한다.
    [Fact]
    public void SplitIgnoresGapsAndKeepsClipPositions()
    {
        var editor = TwoClips();
        Assert.False(editor.Split(TimeSpan.FromSeconds(4)));
        Assert.True(editor.Split(TimeSpan.FromSeconds(7)));
        Assert.Equal(new[] { 0d, 6d, 7d }, editor.Project.Clips.Select(clip => clip.Start.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(7), editor.GetClipStart(editor.Project.Clips[^1].Id));
        Assert.Equal(TimeSpan.FromSeconds(8), editor.Duration);
    }

    // 트림은 빈 구간을 늘리거나 줄이되 이웃 클립을 침범하지 않는다.
    [Fact]
    public void TrimPreservesNeighborsAndRejectsOverlap()
    {
        var editor = TwoClips();
        var first = editor.Project.Clips[0].Id;
        var last = editor.Project.Clips[1].Id;
        editor.Trim(first, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(.5), editor.GetClipStart(first));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.GetClipStart(last));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.Project.Clips[1].Start);
        editor.Trim(first, TimeSpan.Zero, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.Project.Clips[1].Start);
        Assert.Throws<ArgumentException>(() => editor.Trim(first, TimeSpan.Zero, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(6), editor.GetClipStart(last));
    }

    // 전체 배속은 빈 구간과 영상 길이에 같은 시간 비율로 적용된다.
    [Fact]
    public void SpeedAndSourceMappingIncludeGaps()
    {
        var editor = TwoClips();
        var last = editor.Project.Clips[1].Id;
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 2 });
        Assert.Equal(TimeSpan.FromSeconds(3), editor.GetClipStart(last));
        Assert.Equal(TimeSpan.FromSeconds(4), editor.Duration);
        Assert.Equal(TimeSpan.FromSeconds(1), editor.GetSourceTime(last, TimeSpan.FromSeconds(3.5)));
    }

    // 저장된 음수 여백은 정상 편집 상태로 받아들이지 않는다.
    [Fact]
    public void NegativeGapIsRejected()
    {
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromTicks(-1));
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(), [clip], TimeSpan.Zero, 80);
        Assert.Throws<ArgumentException>(() => new VideoTimelineEditor(project));
    }

    // 두 초짜리 클립 사이에 네 초의 빈 공간이 있는 기준 편집본을 만든다.
    private static VideoTimelineEditor TwoClips()
    {
        return new(VideoTimelineTestProject.Sequential(new(), [
            new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2)),
            new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4))]));
    }
}
