using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoSourceDeletionTests
{
    [Fact]
    // 현재·실행 취소·다시 실행의 삭제 원본만 제거하고 다른 영상의 편집은 보존합니다.
    public void ForgetAssets_RemovesAllHistoryReferencesAndKeepsOtherEdits()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var deleted = Guid.NewGuid();
        var kept = Guid.NewGuid();
        editor.Insert(deleted, TimeSpan.FromSeconds(8), TimeSpan.Zero);
        editor.Split(TimeSpan.FromSeconds(3), editor.Project.Clips[0].Id);
        editor.Insert(kept, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));
        editor.Move(editor.Project.Clips[^1].Id, TimeSpan.FromSeconds(4));
        editor.Undo();
        var keptBefore = editor.Project.Clips.Single(clip => clip.AssetId == kept);
        Assert.True(editor.ForgetAssets(new HashSet<Guid> { deleted }));
        Assert.DoesNotContain(deleted, editor.UsedAssetIds);
        Assert.Equal(keptBefore, Assert.Single(editor.Project.Clips));
        Assert.True(editor.Redo());
        Assert.Equal(TimeSpan.FromSeconds(4), Assert.Single(editor.Project.Clips).Start);
        while (editor.Undo()) Assert.DoesNotContain(editor.Project.Clips, clip => clip.AssetId == deleted);
        while (editor.Redo()) Assert.DoesNotContain(editor.Project.Clips, clip => clip.AssetId == deleted);
        Assert.False(editor.ForgetAssets(new HashSet<Guid> { deleted }));
    }

    [Fact]
    // 마지막 캡처를 지우면 현재 시각을 줄이고 빈 트랙·배치를 정리하되 원래 캔버스는 보존합니다.
    public void WithoutAssets_PrunesObjectsAndClampsPlayhead()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var deleted = Guid.NewGuid();
        editor.Insert(deleted, TimeSpan.FromSeconds(5), TimeSpan.Zero, 640, 360);
        editor.SetViewState(TimeSpan.FromSeconds(4), 120);
        var before = editor.Project;
        var cleaned = VideoTimelineEditor.WithoutAssets(before, new HashSet<Guid> { deleted });
        Assert.Empty(cleaned.Clips); Assert.Empty(cleaned.Tracks); Assert.Empty(cleaned.Placements); Assert.Empty(cleaned.LayerOrder);
        Assert.Equal(TimeSpan.Zero, cleaned.Playhead);
        Assert.Equal(before.CanvasBounds, cleaned.RetainedCanvasBounds);
        Assert.Single(before.Clips);
        VideoTimelineEditor.Validate(cleaned);
    }
}
