using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTrackInsertionTests
{
    // 기존 트랙의 끝에 독립 클립을 추가하고 저장 대상 데이터와 단일 실행 취소를 보존합니다.
    [Fact]
    public void AppendKeepsTrackAndCreatesIndependentPlacementWithUndoRedo()
    {
        var editor = CreateEditor();
        var track = editor.Project.Tracks.Single();
        editor.SetTrackMuted(track.Id, true);
        var before = editor.Project;
        Assert.True(editor.InsertIntoTrack(before.Clips[0].AssetId, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2), track.Id, 320, 180));
        var inserted = editor.Project.Clips[^1];
        Assert.Equal(track.Id, inserted.TrackId);
        Assert.Equal(TimeSpan.FromSeconds(2), editor.GetClipStart(inserted.Id));
        Assert.NotEqual(before.Clips[0].PlacementId, inserted.PlacementId);
        Assert.Equal(before.Tracks, editor.Project.Tracks);
        Assert.Equal(before.LayerOrder, editor.Project.LayerOrder);
        Assert.Equal(before.Clips[0], editor.Project.Clips[0]);
        Assert.True(editor.Project.Tracks.Single().IsMuted);
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.Equal(before.Placements, editor.Project.Placements);
        Assert.True(editor.Redo());
        Assert.Equal(inserted, editor.Project.Clips[^1]);
    }

    // 빈 구간·기존 클립 위·너무 짧은 간격에서 가장 가까운 비중첩 위치를 선택합니다.
    [Theory]
    [InlineData(4, 3, 4)]
    [InlineData(1, 3, 2)]
    [InlineData(9, 3, 7)]
    [InlineData(6, 9, 12)]
    public void FitsGapWithoutMovingExistingClips(double requested, double duration, double expected)
    {
        var editor = CreateEditor();
        var track = editor.Project.Tracks.Single().Id;
        editor.InsertIntoTrack(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), track, 320, 180);
        var before = editor.Project;
        var preview = VideoTimelineInsertion.GetPreviewTime(before, track, TimeSpan.FromSeconds(duration), TimeSpan.FromSeconds(requested));
        Assert.Equal(TimeSpan.FromSeconds(expected), preview);
        editor.InsertIntoTrack(Guid.NewGuid(), TimeSpan.FromSeconds(duration), preview, track, 320, 180);
        Assert.Equal(preview, editor.GetClipStart(editor.Project.Clips[^1].Id));
        Assert.Equal(before.Clips, editor.Project.Clips.Take(before.Clips.Count));
        Assert.Equal(before.Tracks, editor.Project.Tracks);
    }

    // 전체 배속이 비정수여도 미리보기 왕복 반올림으로 클립이 겹치지 않습니다.
    [Theory]
    [InlineData(0.5)]
    [InlineData(1.3)]
    [InlineData(2)]
    public void FractionalSpeedKeepsInsertionOutsidePreviousClip(double speed)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: speed)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5) + TimeSpan.FromTicks(13), TimeSpan.Zero, 640, 360);
        var original = editor.Project.Clips.Single();
        var duration = TimeSpan.FromSeconds(3);
        var preview = VideoTimelineInsertion.GetPreviewTime(editor.Project, original.TrackId, duration, TimeSpan.Zero);
        editor.InsertIntoTrack(Guid.NewGuid(), duration, preview, original.TrackId, 320, 180);
        var added = editor.Project.Clips[^1];
        var end = original.Start + VideoTimelineLayout.GetClipBaseDuration(original);
        Assert.InRange(added.Start.Ticks - end.Ticks, 0, 1);
        VideoTimelineEditor.Validate(editor.Project);
    }

    // 잘못된 트랙과 원본 길이는 프로젝트나 실행 취소 이력을 변경하지 않습니다.
    [Fact]
    public void InvalidInsertionDoesNotChangeProjectOrHistory()
    {
        var editor = new VideoTimelineEditor(CreateEditor().Project);
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.InsertIntoTrack(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.Zero, Guid.NewGuid(), 320, 180));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.InsertIntoTrack(Guid.NewGuid(), TimeSpan.Zero, TimeSpan.Zero, before.Tracks[0].Id, 320, 180));
        Assert.Throws<ArgumentException>(() => editor.InsertIntoTrack(Guid.NewGuid(), TimeSpan.FromTicks(1), TimeSpan.Zero, before.Tracks[0].Id, 320, 180));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 앞부분에 2초 영상이 있는 단일 트랙 시험 편집기를 만듭니다.
    private static VideoTimelineEditor CreateEditor()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 640, 360);
        return editor;
    }
}
