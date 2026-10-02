using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoEffectTimingTests
{
    // 격자 사이의 정확한 효과 시작은 다음 프레임부터 캐시와 활성 목록에 함께 반영된다.
    [Fact]
    public void NonAlignedBoundaryUsesNextFrame()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240)));
        var effect = Effect(TimeSpan.FromSeconds(1.01), TimeSpan.FromSeconds(2.01));
        editor.AddEffect(effect);
        Assert.Equal(31, VideoEffectTiming.GetBoundaryFrame(effect.Start, 30, 1));
        Assert.Equal(61, VideoEffectTiming.GetBoundaryFrame(effect.End, 30, 1));
        var before = Plan(editor.Project);
        Assert.Equal(61, before.TotalFrames);
        Assert.Single(VideoTimelineLayout.GetActiveEffects(editor.Project, before.PositionAt(60)));
        Assert.Empty(VideoTimelineLayout.GetActiveEffects(editor.Project, before.PositionAt(30)));
        Assert.Single(VideoTimelineLayout.GetActiveEffects(editor.Project, before.PositionAt(31)));
        editor.UpdateEffect(effect with { Style = effect.Style with { FillColor = "#FFFFFFFF" } });
        var after = Plan(editor.Project);
        Assert.True(after.IsValid(before.GetKey(30)));
        Assert.False(after.IsValid(before.GetKey(31)));
    }

    // 한 틱의 표시 시각 반올림 차이로 한 프레임 효과가 사라지지 않는다.
    [Theory]
    [InlineData(30, 1)] [InlineData(60, 1)] [InlineData(30000, 1001)]
    public void OneFrameEffectSurvivesRoundedGrid(int numerator, int denominator)
    {
        var start = TimeSpan.FromTicks((long)decimal.Round(2m * denominator * TimeSpan.TicksPerSecond / numerator));
        var end = TimeSpan.FromTicks((long)decimal.Round(3m * denominator * TimeSpan.TicksPerSecond / numerator));
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240, numerator, denominator)));
        editor.AddEffect(Effect(start, end));
        var plan = Plan(editor.Project);
        Assert.Equal(2, VideoEffectTiming.GetBoundaryFrame(start, numerator, denominator));
        Assert.Equal(3, VideoEffectTiming.GetBoundaryFrame(end, numerator, denominator));
        Assert.Single(VideoTimelineLayout.GetActiveEffects(editor.Project, plan.PositionAt(2)));
        Assert.Empty(VideoTimelineLayout.GetActiveEffects(editor.Project, plan.PositionAt(1)));
        Assert.Empty(VideoTimelineLayout.GetActiveEffects(editor.Project, plan.PositionAt(3)));
    }

    // 정확한 시작과 끝 및 분할 시각은 프레임 경계 해석과 별개로 원본 틱을 보존한다.
    [Theory]
    [InlineData(30, 1)] [InlineData(60, 1)] [InlineData(30000, 1001)]
    public void PreserveTimeKeepsExactTicks(int numerator, int denominator)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240, numerator, denominator)));
        var effect = Effect(TimeSpan.Zero, TimeSpan.FromSeconds(4));
        editor.AddEffect(effect);
        var start = TimeSpan.FromSeconds(1.01);
        var end = TimeSpan.FromSeconds(3.0123456);
        editor.TrimEffect(effect.Id, start, end, true);
        Assert.Equal(start, editor.Project.Effects[0].Start);
        Assert.Equal(end, editor.Project.Effects[0].End);
        var split = TimeSpan.FromSeconds(2.0234567);
        editor.SplitEffect(effect.Id, split, true);
        Assert.Equal(split, editor.Project.Effects.Single(e => e.Id == effect.Id).End);
        Assert.Equal(split, editor.Project.Effects.Single(e => e.Id != effect.Id).Start);
        var move = TimeSpan.FromSeconds(0.1234567);
        editor.MoveEffect(effect.Id, move, preserveTime: true);
        Assert.Equal(move, editor.Project.Effects.Single(e => e.Id == effect.Id).Start);
    }

    // 회귀 검사에 필요한 효과를 만든다.
    private static VideoEffect Effect(TimeSpan start, TimeSpan end) => new(Guid.NewGuid(), Guid.NewGuid(),
        VideoEffectKind.Rectangle, start, end, 0, 0, 20, 20, new());

    // 효과만 있는 프로젝트의 미리보기 계획을 생성한다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject project) => new(project, 320, 240, 1, new Dictionary<Guid, string>());
}

