using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineEditorTests
{
    // 중간 삽입이 독립 트랙에서 겹쳐 재생되고 기존 길이를 보존하는지 확인한다.
    [Fact]
    public void InsertInMiddleCreatesIndependentTrack()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        editor.Insert(a, TimeSpan.FromSeconds(10), TimeSpan.Zero);
        editor.Insert(b, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4));
        Assert.Equal(new[] { a, b }, editor.Project.Clips.Select(c => c.AssetId));
        Assert.Equal(new[] { 10d, 3d }, editor.Project.Clips.Select(c => (c.SourceOut - c.SourceIn).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(10), editor.Duration);
        Assert.Equal(2, editor.Project.Clips.Select(c => c.Id).Distinct().Count());
    }

    // 같은 시작 위치 이동과 경계 분할이 실행 취소 이력을 늘리지 않는지 확인한다.
    [Fact]
    public void NoOpDoesNotAddHistory()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(10), TimeSpan.Zero);
        Assert.False(editor.Move(editor.Project.Clips[0].Id, TimeSpan.Zero));
        Assert.False(editor.Split(TimeSpan.Zero));
        Assert.False(editor.Split(TimeSpan.FromSeconds(10)));
        editor.Undo();
        Assert.Empty(editor.Project.Clips);
        Assert.False(editor.CanUndo);
    }

    // 뒤로 이동할 때 원래 위치를 비워두고 목표의 절대 시각을 유지하는지 확인한다.
    [Fact]
    public void MoveUsesCoordinatesBeforeRemoval()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        editor.Insert(a, TimeSpan.FromSeconds(2), TimeSpan.Zero);
        editor.Insert(b, TimeSpan.FromSeconds(6), TimeSpan.MaxValue);
        editor.Move(editor.Project.Clips[0].Id, TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { a, b }, editor.Project.Clips.Select(c => c.AssetId));
        Assert.Equal(new[] { 2d, 6d }, editor.Project.Clips.Select(c => (c.SourceOut - c.SourceIn).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(5), editor.GetClipStart(editor.Project.Clips[0].Id));
        Assert.Equal(TimeSpan.FromSeconds(2), editor.Project.Clips[1].Start);
    }

    // 배속과 유리수 프레임률에서 반복 분할해도 원본 틱 합이 변하지 않는지 확인한다.
    [Fact]
    public void RepeatedFractionalFrameSplitsPreserveDuration()
    {
        var settings = new VideoProjectSettings(FrameRateNumerator: 30000, FrameRateDenominator: 1001, PlaybackSpeed: 1.5);
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(settings));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(90), TimeSpan.Zero);
        for (var i = 1; i < 1000; i++) editor.Split(TimeSpan.FromTicks((long)decimal.Round(i * 1001m * TimeSpan.TicksPerSecond / 30000)));
        Assert.Equal(TimeSpan.FromSeconds(60), editor.Duration);
        Assert.Equal(TimeSpan.FromSeconds(90).Ticks, editor.Project.Clips.Sum(c => (c.SourceOut - c.SourceIn).Ticks));
        for (var i = 1; i < editor.Project.Clips.Count; i++)
            Assert.Equal(editor.Project.Clips[i - 1].SourceOut, editor.Project.Clips[i].SourceIn);
    }

    // 트림의 원본 범위·최소 길이와 앞쪽 빈 구간을 포함한 배속 시간 매핑을 확인한다.
    [Fact]
    public void TrimRejectsNegativeAndSubFrameRanges()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: 2)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(10), TimeSpan.Zero);
        var id = editor.Project.Clips[0].Id;
        Assert.Throws<ArgumentException>(() => editor.Trim(id, TimeSpan.FromTicks(-1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)));
        Assert.Throws<ArgumentException>(() => editor.Trim(id, TimeSpan.Zero, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10)));
        Assert.Throws<ArgumentException>(() => editor.Trim(id, TimeSpan.Zero, TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(10)));
        editor.Trim(id, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(3), editor.Duration);
        Assert.Equal(TimeSpan.FromSeconds(1), editor.GetClipStart(id));
        Assert.Equal(TimeSpan.FromSeconds(4), editor.GetSourceTime(id, TimeSpan.FromSeconds(2)));
    }

    // 탐색 상태가 실행 취소를 오염시키지 않고 원본 참조가 이력에 남는지 확인한다.
    [Fact]
    public void ViewStateAndAssetReferencesSurviveHistory()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var asset = Guid.NewGuid();
        editor.Insert(asset, TimeSpan.FromSeconds(10), TimeSpan.Zero);
        var snapshot = editor.Project;
        editor.SetViewState(TimeSpan.FromSeconds(2), 150);
        editor.Remove(editor.Project.Clips[0].Id);
        Assert.Contains(asset, editor.UsedAssetIds);
        editor.Undo();
        Assert.Equal(150, editor.Project.PixelsPerSecond);
        Assert.Single(snapshot.Clips);
        Assert.Single(editor.Project.Clips);
        editor.Undo();
        Assert.Contains(asset, editor.UsedAssetIds);
        Assert.Empty(editor.Project.Clips);
        editor.Redo();
        Assert.Single(editor.Project.Clips);
    }

    // 스냅샷이 생성 이후 호출자의 목록 변경에 영향받지 않는지 확인한다.
    [Fact]
    public void SnapshotCopiesCallerList()
    {
        var list = new List<VideoTimelineClip> { new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1)) };
        var snapshot = new VideoTimelineProject(Guid.NewGuid(), 1, new(), list, TimeSpan.Zero, 80);
        list.Clear();
        Assert.Single(snapshot.Clips);
        Assert.Throws<NotSupportedException>(() => ((IList<VideoTimelineClip>)snapshot.Clips).Clear());
    }

    // 29.97 프레임률의 한 프레임 길이와 그보다 짧은 입력을 구분한다.
    [Fact]
    public void RationalMinimumFrameAcceptsRoundedTick()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(FrameRateNumerator: 30000, FrameRateDenominator: 1001)));
        Assert.Throws<ArgumentException>(() => editor.Insert(Guid.NewGuid(), TimeSpan.FromTicks(333665), TimeSpan.Zero));
        Assert.True(editor.Insert(Guid.NewGuid(), TimeSpan.FromTicks(333666), TimeSpan.Zero));
        Assert.False(editor.Split(TimeSpan.FromTicks(200000)));
    }
}
