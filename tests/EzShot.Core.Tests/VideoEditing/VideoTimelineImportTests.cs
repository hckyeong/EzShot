using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineImportTests
{
    [Fact]
    // 복수 삽입은 기존 클립·시각을 보존하고 단일 실행 취소와 다시 실행으로 복원된다.
    public void BatchImport_IsOneHistoryEntry()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(10), TimeSpan.Zero);
        editor.SetViewState(TimeSpan.FromSeconds(3), 120);
        var original = editor.Project;
        var candidate = new VideoTimelineEditor(original);
        for (var i = 0; i < 3; i++) candidate.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), original.Playhead, 640, 360, i * 100, 0);
        Assert.True(editor.CommitImport(original, candidate.Project));
        Assert.Equal(4, editor.Project.Clips.Count);
        Assert.Equal(original.Playhead, editor.Project.Playhead);
        editor.Undo();
        Assert.Equal(original.Clips, editor.Project.Clips);
        editor.Redo();
        Assert.Equal(candidate.Project.Clips, editor.Project.Clips);
    }

    [Fact]
    // 프로젝트가 바뀐 뒤 도착한 삽입 후보는 현재 이력을 변경하지 않는다.
    public void StaleImport_IsRejected()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var original = editor.Project;
        var candidate = new VideoTimelineEditor(original);
        candidate.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(3), TimeSpan.Zero);
        var current = editor.Project;
        Assert.Throws<InvalidOperationException>(() => editor.CommitImport(original, candidate.Project));
        Assert.Same(current, editor.Project);
    }
}
