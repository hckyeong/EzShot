using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public readonly record struct ImageAlignmentGuide(float Coordinate, float Start, float End);
public readonly record struct ImageAlignmentResult(SKPoint Offset, ImageAlignmentGuide? Vertical, ImageAlignmentGuide? Horizontal);

public static class ImageAlignmentSnap
{
    // 화면상 8픽셀 안의 가장자리·중앙 정렬을 구하고 이동 후 바운드에 맞는 안내선을 반환합니다.
    public static ImageAlignmentResult Snap(SKRect moving, IReadOnlyList<SKRect> targets, double zoom,
        bool horizontal = true, bool vertical = true)
    {
        if (!double.IsFinite(zoom) || zoom <= 0) throw new ArgumentOutOfRangeException(nameof(zoom));
        var threshold = (float)(8 / zoom);
        var dx = 0f; var dy = 0f;
        var bestX = float.PositiveInfinity; var bestY = float.PositiveInfinity;
        SKRect? targetX = null, targetY = null;
        var lineX = 0f; var lineY = 0f;
        foreach (var target in targets)
        {
            if (target.IsEmpty) continue;
            if (horizontal) FindAxis(moving.Left, moving.MidX, moving.Right, target.Left, target.MidX, target.Right,
                threshold, target, ref bestX, ref dx, ref lineX, ref targetX);
            if (vertical) FindAxis(moving.Top, moving.MidY, moving.Bottom, target.Top, target.MidY, target.Bottom,
                threshold, target, ref bestY, ref dy, ref lineY, ref targetY);
        }
        moving.Offset(dx, dy);
        return new(new SKPoint(dx, dy),
            targetX is { } tx ? new(lineX, Math.Min(moving.Top, tx.Top), Math.Max(moving.Bottom, tx.Bottom)) : null,
            targetY is { } ty ? new(lineY, Math.Min(moving.Left, ty.Left), Math.Max(moving.Right, ty.Right)) : null);
    }

    // 가장자리는 가장자리끼리, 중앙은 중앙끼리 비교해 가장 가까운 정렬 한 곳을 선택합니다.
    private static void FindAxis(float start, float middle, float end, float targetStart, float targetMiddle, float targetEnd,
        float threshold, SKRect target, ref float best, ref float offset, ref float line, ref SKRect? matched)
    {
        ReadOnlySpan<float> positions = [start, middle, end];
        ReadOnlySpan<float> targets = [targetStart, targetMiddle, targetEnd];
        for (var i = 0; i < positions.Length; i++)
            for (var j = 0; j < targets.Length; j++)
            {
                if ((i == 1) != (j == 1)) continue;
                var delta = targets[j] - positions[i];
                var distance = Math.Abs(delta);
                if (distance > threshold || distance >= best) continue;
                best = distance; offset = delta; line = targets[j]; matched = target;
            }
    }
}
