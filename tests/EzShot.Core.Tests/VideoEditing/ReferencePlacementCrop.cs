using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;

internal static class ReferencePlacementCrop
{
    // 원본을 기준으로 한 정규화 경계가 유한하고 비어 있지 않은지 확인합니다.
    public static void Validate(VideoSourceCrop? crop)
    {
        if (crop is null) return;
        if (!double.IsFinite(crop.Left) || !double.IsFinite(crop.Top) || !double.IsFinite(crop.Right) || !double.IsFinite(crop.Bottom) ||
            crop.Left < 0 || crop.Top < 0 || crop.Right > 1 || crop.Bottom > 1 || crop.Right <= crop.Left || crop.Bottom <= crop.Top)
            throw new ArgumentException("영상 자르기 영역이 유효하지 않습니다.");
    }

    // 현재 배율을 유지한 원본 전체의 위치와 크기를 복원합니다.
    public static VideoPlacement GetFullBounds(VideoPlacement visible)
    {
        Validate(visible.Crop);
        var crop = visible.Crop ?? new();
        var width = StabilizePixelBoundary(visible.Width / (crop.Right - crop.Left));
        var height = StabilizePixelBoundary(visible.Height / (crop.Bottom - crop.Top));
        var x = StabilizePixelBoundary(visible.X - crop.Left * width);
        var y = StabilizePixelBoundary(visible.Y - crop.Top * height);
        if (!double.IsFinite(width) || !double.IsFinite(height) || !double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(x + width) || !double.IsFinite(y + height) || width <= 0 || height <= 0)
            throw new ArgumentException("영상 자르기 배율이 표현 가능한 범위를 벗어납니다.");
        return visible with { X = x, Y = y, Width = width, Height = height, Crop = null };
    }

    // 비율 역산의 부동소수 오차가 정수 경계를 넘어 자동 캔버스에 한 행을 추가하지 않게 합니다.
    private static double StabilizePixelBoundary(double value)
    {
        var integer = Math.Round(value);
        return Math.Abs(value - integer) < .000000001 ? integer : value;
    }

    // 여덟 손잡이는 영상 배율을 바꾸지 않고 원본 안에서 보이는 경계만 조절합니다.
    public static VideoPlacement Transform(VideoPlacement original, int handle, double dx, double dy, bool centered = false)
    {
        _ = VideoPlacementResize.GetDirection(handle);
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) throw new ArgumentException("자르기 이동량이 유효하지 않습니다.");
        if (dx == 0 && dy == 0) return original;
        var rectangle = VideoPlacementResize.Transform(original with { PreserveAspect = false }, handle, dx, dy, false, centered);
        return FromBounds(original, rectangle);
    }

    // 원본 전체 안으로 경계를 제한하고 위치·가시 크기·원본 자르기 비율을 함께 계산합니다.
    public static VideoPlacement FromBounds(VideoPlacement original, VideoPlacement rectangle)
    {
        var full = GetFullBounds(original);
        var minimumWidth = Math.Min(1, original.Width);
        var minimumHeight = Math.Min(1, original.Height);
        var left = Math.Clamp(rectangle.X, full.X, full.X + full.Width - minimumWidth);
        var top = Math.Clamp(rectangle.Y, full.Y, full.Y + full.Height - minimumHeight);
        var right = Math.Clamp(rectangle.X + rectangle.Width, left + minimumWidth, full.X + full.Width);
        var bottom = Math.Clamp(rectangle.Y + rectangle.Height, top + minimumHeight, full.Y + full.Height);
        var crop = new VideoSourceCrop(Math.Clamp((left - full.X) / full.Width, 0, 1), Math.Clamp((top - full.Y) / full.Height, 0, 1),
            Math.Clamp((right - full.X) / full.Width, 0, 1), Math.Clamp((bottom - full.Y) / full.Height, 0, 1));
        Validate(crop);
        return original with { X = left, Y = top, Width = right - left, Height = bottom - top, Stretch = true,
            Crop = crop == new VideoSourceCrop() ? null : crop };
    }
}
