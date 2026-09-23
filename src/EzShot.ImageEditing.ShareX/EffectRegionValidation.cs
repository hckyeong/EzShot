using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

internal static class EffectRegionValidation
{
    /// <summary>원본 효과가 정수 크기 비트맵을 만들 수 있는 유한한 영역인지 검사합니다.</summary>
    internal static bool HasRenderablePixels(SKRect bounds)
    {
        return float.IsFinite(bounds.Left) && float.IsFinite(bounds.Top)
            && float.IsFinite(bounds.Right) && float.IsFinite(bounds.Bottom)
            && float.IsFinite(bounds.Width) && float.IsFinite(bounds.Height)
            && bounds.Width >= 1 && bounds.Height >= 1;
    }
}
