using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // Rust가 계산한 전체 배치·효과 변환을 원본·시간·레이어와 같은 이력에 연결합니다.
    public bool ResizeCanvas(int width, int height)
    {
        if (VideoCanvasResolution.EvenPixels(width) != width || VideoCanvasResolution.EvenPixels(height) != height)
            throw new ArgumentException("캔버스 해상도는 짝수 픽셀이어야 합니다.");
        if (!project.HasContent) return false;
        var bounds = project.CanvasBounds;
        if (bounds.Width == width && bounds.Height == height) return false;
        var transformed = NativeTimelineCanvas.Resize(VideoNativeGeometry.Items(project.Placements),
            project.Effects.Select(e => new NativeCanvasEffect(new(e.X, e.Y, e.Width, e.Height), e.Style.FontSize, e.Style.StrokeWidth, e.Style.Strength)).ToArray(),
            project.Clips.Select(c => c.PlacementId).ToArray(), new(bounds.X, bounds.Y, bounds.Width, bounds.Height), width, height);
        var placements = project.Placements.Select((p, index) => VideoNativeGeometry.Apply(p, transformed.Placements[index])).ToArray();
        var effects = project.Effects.Select((e, index) => e with
        {
            X = transformed.Effects[index].Bounds.X, Y = transformed.Effects[index].Bounds.Y,
            Width = transformed.Effects[index].Bounds.Width, Height = transformed.Effects[index].Bounds.Height,
            Style = e.Style with { FontSize = transformed.Effects[index].FontSize, StrokeWidth = transformed.Effects[index].StrokeWidth,
                Strength = transformed.Effects[index].Strength }
        }).ToArray();
        return Commit(Copy(placements: placements, effects: effects,
            settings: project.Settings with { Width = width, Height = height }, retainedCanvasBounds: new(0, 0, width, height)));
    }
}
