using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineHistoryTests
{
    // 보기 변경과 무변경 명령은 이력 식별자를 유지하고 편집만 새 식별자를 발급한다.
    [Fact]
    public void ViewChangesPreserveHistoryIdentity()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var original = editor.CurrentHistoryId;
        editor.SetViewState(TimeSpan.Zero, 160);
        editor.SetCompositionView(new(2, 10, 20));
        Assert.False(editor.SetSettings(editor.Project.Settings));
        Assert.Equal(original, editor.CurrentHistoryId);
        Assert.Equal(new[] { original }, editor.RetainedHistoryIds);
        editor.SetBackgroundColor("#FF123456");
        Assert.NotEqual(original, editor.CurrentHistoryId);
        var edited = editor.CurrentHistoryId;
        editor.Undo();
        Assert.Equal(original, editor.CurrentHistoryId);
        editor.Redo();
        Assert.Equal(edited, editor.CurrentHistoryId);
    }

    // 실행 취소 후 새 분기는 폐기된 다시 실행 식별자를 보유 목록에서 제거한다.
    [Fact]
    public void BranchingDropsAbandonedHistoryIds()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var original = editor.CurrentHistoryId;
        var discarded = new HashSet<long>();
        for (var index = 1; index <= 30; index++)
        {
            editor.SetBackgroundColor($"#FF{index:X6}");
            var edited = editor.CurrentHistoryId;
            Assert.Equal(2, editor.RetainedHistoryIds.Count);
            Assert.Empty(discarded.Intersect(editor.RetainedHistoryIds));
            Assert.True(editor.Undo());
            Assert.Equal(original, editor.CurrentHistoryId);
            Assert.Contains(edited, editor.RetainedHistoryIds);
            discarded.Add(edited);
        }
        editor.SetBackgroundColor("#FFABCDEF");
        Assert.Empty(discarded.Intersect(editor.RetainedHistoryIds));
        Assert.Equal(2, editor.RetainedHistoryIds.Count);
        Assert.False(editor.CanRedo);
    }

    // 조각 내용이 같은 배치 편집도 독립 이력으로 남아 각 선택과 범위 기준을 복원한다.
    [Fact]
    public void PlacementOnlyEditsRestoreDistinctSelectionSnapshots()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero);
        var order = editor.Project.Clips.Select(c => new TimelineSelectionItem(c.Id, false)).ToArray();
        var selection = new TimelineSelectionState();
        selection.Select(order[1], order);
        selection.Select(order[0], order, extend: true);
        var first = editor.CurrentHistoryId;
        var saved = new Dictionary<long, TimelineSelectionSnapshot> { [first] = selection.Capture() };
        editor.UpdatePlacement(editor.Project.Placements[0] with { X = 20 });
        selection.Select(order[0], order);
        saved[editor.CurrentHistoryId] = selection.Capture();
        editor.Undo();
        selection.Restore(saved[editor.CurrentHistoryId]);
        Assert.Equal(order[1], selection.Anchor);
        Assert.Equal(order[0], selection.Primary);
        Assert.Equal(2, selection.SelectedClipIds.Count);
        editor.Redo();
        selection.Restore(saved[editor.CurrentHistoryId]);
        Assert.Equal(order[0], selection.Anchor);
        Assert.Single(selection.SelectedClipIds);
    }

    // 편집기를 교체하면 같은 프로젝트라도 이전 창 기록과 다른 식별자를 사용한다.
    [Fact]
    public void DifferentEditorsNeverReuseHistoryIdentity()
    {
        var project = VideoTimelineProject.Create();
        var first = new VideoTimelineEditor(project);
        var second = new VideoTimelineEditor(project);
        Assert.NotEqual(first.CurrentHistoryId, second.CurrentHistoryId);
        Assert.DoesNotContain(first.CurrentHistoryId, second.RetainedHistoryIds);
    }
}
