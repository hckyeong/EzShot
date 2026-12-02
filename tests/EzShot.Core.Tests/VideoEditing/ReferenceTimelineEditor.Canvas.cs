using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 전체 배치·효과를 지정 해상도로 변환하고 원본·시간·레이어 순서를 보존한 단일 이력을 만듭니다.
    public bool ResizeCanvas(int width, int height)
    {
        if (VideoCanvasResolution.EvenPixels(width) != width || VideoCanvasResolution.EvenPixels(height) != height)
            throw new ArgumentException("캔버스 해상도는 짝수 픽셀이어야 합니다.");
        if (!project.HasContent) return false;
        var bounds = project.CanvasBounds;
        if (bounds.Width == width && bounds.Height == height) return false;
        var referenced = project.Clips.Select(c => c.PlacementId).ToHashSet();
        var visible = project.Placements.Where(p => referenced.Contains(p.Id)).ToArray();
        // 정수 출력 패딩을 제외한 영상 합집합을 사용해 소수 좌표에서도 요청한 크기를 정확히 만듭니다.
        var left = visible.Length == 0 ? bounds.X : visible.Min(p => p.X);
        var top = visible.Length == 0 ? bounds.Y : visible.Min(p => p.Y);
        var sourceWidth = visible.Length == 0 ? bounds.Width : visible.Max(p => p.X + p.Width) - left;
        var sourceHeight = visible.Length == 0 ? bounds.Height : visible.Max(p => p.Y + p.Height) - top;
        var sx = width / sourceWidth;
        var sy = height / sourceHeight;
        var styleScale = Math.Sqrt(sx * sy);
        var placements = project.Placements.Select(p =>
        {
            var x = (p.X - left) / sourceWidth * width;
            var y = (p.Y - top) / sourceHeight * height;
            var right = (p.X + p.Width - left) / sourceWidth * width;
            var bottom = (p.Y + p.Height - top) / sourceHeight * height;
            return p with { X = x, Y = y, Width = ExtentInside(x, right), Height = ExtentInside(y, bottom) };
        }).ToArray();
        var effects = project.Effects.Select(e => e with
        {
            X = (e.X - left) * sx, Y = (e.Y - top) * sy, Width = e.Width * sx, Height = e.Height * sy,
            Style = e.Style with { FontSize = e.Style.FontSize * sy, StrokeWidth = e.Style.StrokeWidth * styleScale,
                Strength = e.Style.Strength * styleScale }
        }).ToArray();
        return Commit(Copy(placements: placements, effects: effects,
            settings: project.Settings with { Width = width, Height = height }, retainedCanvasBounds: new(0, 0, width, height)));
    }

    // 부동소수점 덧셈이 끝 경계를 넘어서 출력 크기를 두 픽셀 늘리지 않도록 길이를 계산합니다.
    private static double ExtentInside(double start, double end)
    {
        var length = end - start;
        return start + length > end ? Math.BitDecrement(length) : length;
    }
}
