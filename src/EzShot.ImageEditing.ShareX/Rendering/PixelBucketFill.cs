using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

// 기존 Skia 선택 마스크를 만들고 동일 픽셀 형식의 Rust 채우기 연산에 연결합니다.
internal static class PixelBucketFill
{


    // Skia 영역 마스크와 합성 비트맵을 복사 없이 전달하여 변경된 픽셀 수를 반환합니다.
    internal static long Apply(SKBitmap bitmap, SKPoint point, SKColor color, int tolerance, double opacity,
        bool contiguous, IReadOnlyList<SKPoint>? selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int width = bitmap.Width, height = bitmap.Height;
        int x = (int)MathF.Floor(point.X), y = (int)MathF.Floor(point.Y);
        if (x < 0 || y < 0 || x >= width || y >= height) return 0;
        byte alpha = (byte)Math.Round(color.Alpha * opacity / 100);
        if (alpha == 0) return 0;
        using var mask = new SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        if (mask.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("채우기 영역을 할당할 수 없습니다.");
        using (var canvas = new SKCanvas(mask))
        {
            canvas.Clear(selection is null ? SKColors.White : SKColors.Transparent);
            if (selection is not null)
            {
                using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
                path.AddPoly(selection.ToArray(), true);
                using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
                canvas.DrawPath(path, paint);
            }
        }
        uint bgra = color.Blue | ((uint)color.Green << 8) | ((uint)color.Red << 16) | ((uint)alpha << 24);
        return EzShot.NativeBridge.NativeBackend.BucketFill(bitmap.GetPixelSpan(), mask.GetPixelSpan(), width, height,
            bitmap.RowBytes, mask.RowBytes, x, y, bgra, tolerance, contiguous, token);
    }
}