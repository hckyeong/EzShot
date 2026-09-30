using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPlayheadSplitTests
{
    // 프레임 사이 재생 시각도 배속 변환의 한 틱 오차 안에서 분할하고 실행 취소로 복구한다.
    [Theory]
    [InlineData(1)]
    [InlineData(.5)]
    [InlineData(1.37)]
    [InlineData(2)]
    public void ExactPlayheadSplitPreservesTimeAndUndo(double speed)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(PlaybackSpeed: speed)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(8), TimeSpan.Zero);
        var before = editor.Project;
        var clip = before.Clips.Single();
        var time = TimeSpan.FromTicks(12345678);
        Assert.True(editor.Split(time, clip.Id, preserveTime: true));
        var left = editor.Project.Clips[0];
        var right = editor.Project.Clips[1];
        Assert.InRange(Math.Abs((editor.GetClipEnd(left.Id) - time).Ticks), 0, 1);
        Assert.Equal(editor.GetClipEnd(left.Id), editor.GetClipStart(right.Id));
        Assert.Equal(left.SourceOut, right.SourceIn);
        Assert.Equal(clip.SourceOut, right.SourceOut);
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.True(editor.Redo());
        Assert.Equal(right, editor.Project.Clips[1]);
    }

    // 정확한 분할에서도 한 프레임 미만 조각이나 클립 밖의 시각은 만들지 않는다.
    [Theory]
    [InlineData(0)]
    [InlineData(.001)]
    [InlineData(4.999)]
    [InlineData(5)]
    [InlineData(6)]
    public void ExactSplitRejectsInvalidPieces(double seconds)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero);
        var before = editor.Project;
        Assert.False(editor.Split(TimeSpan.FromSeconds(seconds), before.Clips[0].Id, preserveTime: true));
        Assert.Same(before, editor.Project);
    }

    // 스냅하지 않은 기존 분할 호출은 출력 프레임에 맞추는 동작을 유지한다.
    [Fact]
    public void OrdinarySplitStillUsesFrameGrid()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(FrameRateNumerator: 30)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero);
        Assert.True(editor.Split(TimeSpan.FromTicks(12345678), editor.Project.Clips[0].Id));
        Assert.Equal(TimeSpan.FromTicks(12333333), editor.GetClipStart(editor.Project.Clips[1].Id));
    }
}
