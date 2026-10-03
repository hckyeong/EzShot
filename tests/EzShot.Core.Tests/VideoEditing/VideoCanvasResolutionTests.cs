using System.Text.Json;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoCanvasResolutionTests
{
    // 가로·세로·정사각형 프리셋이 긴 변과 짝수 해상도를 유지하는지 확인합니다.
    [Theory]
    [InlineData(1920, 1080, 1920, 1920, 1080)]
    [InlineData(1920, 1080, 2880, 2880, 1620)]
    [InlineData(1920, 1080, 3840, 3840, 2160)]
    [InlineData(1080, 1920, 3840, 2160, 3840)]
    [InlineData(1000, 1000, 2880, 2880, 2880)]
    [InlineData(3486, 1896, 1920, 1920, 1044)]
    public void PresetsUseLongEdge(double width, double height, int edge, int expectedWidth, int expectedHeight) =>
        Assert.Equal(new(expectedWidth, expectedHeight), VideoCanvasResolution.FromPreset(width, height, edge));

    // 양방향 잠금 변경과 홀수 반올림이 일정한 종횡비를 따르는지 확인합니다.
    [Fact]
    public void LockedDimensionsAndEvenRounding()
    {
        Assert.Equal(new(1280, 720), VideoCanvasResolution.FromDimension(720, false, 16d / 9));
        Assert.Equal(new(1920, 1080), VideoCanvasResolution.FromDimension(1920, true, 16d / 9));
        Assert.Equal(1922, VideoCanvasResolution.EvenPixels(1921));
        Assert.Throws<ArgumentException>(() => VideoCanvasResolution.FromDimension(8192, false, 16d / 9));
    }

    // 숫자가 아니거나 범위를 벗어나는 해상도는 변환 전에 거부합니다.
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(8193)]
    public void InvalidDimensionsAreRejected(double value) => Assert.Throws<ArgumentException>(() => VideoCanvasResolution.EvenPixels(value));

    // 공유 배치를 한 번만 변환하고 잘린 원본·시간·효과 스타일·이력을 함께 보존합니다.
    [Fact]
    public void ResizeScalesWholeCompositionAtomically()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 200, 100, -100, -50);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 200, 100, 100, 50);
        var first = editor.Project.Clips[0];
        editor.Split(TimeSpan.FromSeconds(2), first.Id);
        editor.UpdatePlacement(editor.Project.Placements[0] with { Crop = new(.1, .2, .8, .9) });
        var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text, TimeSpan.Zero, TimeSpan.FromSeconds(4),
            -50, -25, 100, 50, new(StrokeWidth: 4, FontSize: 30, Strength: 16, Text: "예시"), FlipX: true);
        editor.AddEffect(effect);
        editor.SetViewState(TimeSpan.FromSeconds(1), 150);
        var before = editor.Project;
        Assert.True(editor.ResizeCanvas(800, 400));
        var resized = editor.Project;
        Assert.Equal(new(0, 0, 800, 400), resized.CanvasBounds);
        Assert.Equal(800, resized.Settings.Width); Assert.Equal(400, resized.Settings.Height);
        Assert.Equal(before.Clips, resized.Clips); Assert.Equal(before.LayerOrder, resized.LayerOrder);
        Assert.Equal(before.Playhead, resized.Playhead);
        Assert.Equal(before.Placements[0].Crop, resized.Placements[0].Crop);
        Assert.Equal((0d, 0d, 400d, 200d), (resized.Placements[0].X, resized.Placements[0].Y, resized.Placements[0].Width, resized.Placements[0].Height));
        Assert.Equal((400d, 200d), (resized.Placements[1].X, resized.Placements[1].Y));
        Assert.Equal(effect with { X = 100, Y = 50, Width = 200, Height = 100,
            Style = effect.Style with { StrokeWidth = 8, FontSize = 60, Strength = 32 } }, resized.Effects.Single());
        var saved = JsonSerializer.Deserialize<VideoTimelineProject>(JsonSerializer.Serialize(resized))!;
        Assert.Equal(resized.CanvasBounds, saved.CanvasBounds); Assert.Equal(resized.Effects, saved.Effects);
        Assert.True(editor.Undo()); Assert.Equal(before.Placements, editor.Project.Placements); Assert.Equal(before.Effects, editor.Project.Effects);
        Assert.True(editor.Redo()); Assert.Equal(resized.CanvasBounds, editor.Project.CanvasBounds);
        Assert.Equal(resized.Effects, editor.Project.Effects);
        editor.UpdatePlacement(editor.Project.Placements[1] with { X = 800 });
        Assert.Equal(1200, editor.Project.CanvasBounds.Width);
    }

    // 소수 좌표와 반복 확대·축소에서도 입력한 출력 크기가 정확히 계산되는지 확인합니다.
    [Fact]
    public void FractionalBoundsProduceExactTargetDimensions()
    {
        var random = new Random(37);
        for (var i = 0; i < 150; i++)
        {
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
            editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, random.NextDouble() * 1500 + 20, random.NextDouble() * 900 + 20, -random.NextDouble() * 100, random.NextDouble());
            editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, random.NextDouble() * 700 + 20, random.NextDouble() * 900 + 20, random.NextDouble() * 1300, random.NextDouble() * 1200);
            foreach (var size in new[] { new VideoCanvasResolution(3840, 2160), new(1920, 1080), new(600, 1200) })
            {
                Assert.True(editor.ResizeCanvas(size.Width, size.Height));
                Assert.Equal(new(0, 0, size.Width, size.Height), editor.Project.CanvasBounds);
            }
        }
    }

    // 효과만 남은 캔버스도 해상도를 저장하고 빈 작업과 같은 크기 요청은 이력을 만들지 않습니다.
    [Fact]
    public void EffectsOnlyAndNoOpPreserveHistory()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        Assert.False(editor.ResizeCanvas(1920, 1080)); Assert.False(editor.CanUndo);
        editor.AddEffect(new(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Arrow, TimeSpan.Zero, TimeSpan.FromSeconds(1), 100, 100, 200, 100, new()));
        Assert.True(editor.ResizeCanvas(3840, 2160));
        Assert.Equal(new(0, 0, 3840, 2160), editor.Project.CanvasBounds);
        Assert.Equal(200, editor.Project.Effects[0].X);
        Assert.False(editor.ResizeCanvas(3840, 2160));
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.ResizeCanvas(1919, 1080));
        Assert.Same(before, editor.Project);
        Assert.True(editor.Undo()); Assert.Equal(1920, editor.Project.CanvasBounds.Width);
    }
}
