using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

// 재귀 대신 가로 구간을 순회하여 연결 영역을 채우고 선택 마스크를 방문 표식으로 재사용합니다.
internal static class ManagedBucketFillReference
{
    private readonly record struct Run(int Left, int Right, int Y);

    // 독립된 합성 비트맵만 수정하고 실제로 바뀐 픽셀 수를 반환합니다.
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
        var pixels = bitmap.GetPixelSpan();
        var allowed = mask.GetPixelSpan();
        int stride = bitmap.RowBytes, maskStride = mask.RowBytes;
        var seed = ReadColor(pixels, y * stride + x * 4);
        if (allowed[y * maskStride + x] == 0) return 0;
        long changed = 0;
        var fill = color.WithAlpha(alpha);
        if (!contiguous)
        {
            for (int row = 0; row < height; row++)
            {
                token.ThrowIfCancellationRequested();
                for (int column = 0; column < width; column++)
                    if (Matches(pixels, allowed, stride, maskStride, column, row, seed, tolerance))
                        changed += Paint(pixels, row * stride + column * 4, fill);
            }
            return changed;
        }
        var pending = new Stack<Run>();
        pending.Push(VisitRun(pixels, allowed, width, stride, maskStride, x, y, seed, tolerance, fill, ref changed));
        while (pending.TryPop(out var run))
        {
            token.ThrowIfCancellationRequested();
            for (int direction = -1; direction <= 1; direction += 2)
            {
                int row = run.Y + direction;
                if (row < 0 || row >= height) continue;
                int column = run.Left;
                while (column <= run.Right)
                {
                    if (!Matches(pixels, allowed, stride, maskStride, column, row, seed, tolerance)) { column++; continue; }
                    var next = VisitRun(pixels, allowed, width, stride, maskStride, column, row, seed, tolerance, fill, ref changed);
                    // 분기 구간이 많은 이미지도 목록 성장 전에 작업 메모리 상한을 검사합니다.
                    ShareXEditorSession.ValidateCompositionAllocation(12L * width * height + 24L * (pending.Count + 1));
                    pending.Push(next);
                    column = next.Right + 1;
                }
            }
        }
        return changed;
    }

    // 한 가로 구간을 즉시 방문 처리하여 같은 픽셀이 중복 채워지지 않게 합니다.
    private static Run VisitRun(Span<byte> pixels, Span<byte> allowed, int width, int stride, int maskStride,
        int x, int y, SKColor seed, int tolerance, SKColor fill, ref long changed)
    {
        int left = x, right = x;
        while (left > 0 && Matches(pixels, allowed, stride, maskStride, left - 1, y, seed, tolerance)) left--;
        while (right + 1 < width && Matches(pixels, allowed, stride, maskStride, right + 1, y, seed, tolerance)) right++;
        for (int column = left; column <= right; column++)
        {
            allowed[y * maskStride + column] = 0;
            changed += Paint(pixels, y * stride + column * 4, fill);
        }
        return new Run(left, right, y);
    }

    // 원래 클릭 색과 채널별 차이를 비교하고 완전 투명 영역은 불투명 영역과 구분합니다.
    private static bool Matches(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> allowed, int stride, int maskStride,
        int x, int y, SKColor seed, int tolerance)
    {
        if (allowed[y * maskStride + x] == 0) return false;
        int offset = y * stride + x * 4;
        byte alpha = pixels[offset + 3];
        if (seed.Alpha == 0 || alpha == 0) return seed.Alpha == alpha;
        if (Math.Abs(alpha - seed.Alpha) > tolerance) return false;
        var candidate = ReadColor(pixels, offset);
        return Math.Abs(candidate.Red - seed.Red) <= tolerance && Math.Abs(candidate.Green - seed.Green) <= tolerance && Math.Abs(candidate.Blue - seed.Blue) <= tolerance;
    }

    // 미리 곱한 BGRA를 원래 색으로 복원해 반투명 픽셀도 같은 기준으로 비교합니다.
    private static SKColor ReadColor(ReadOnlySpan<byte> pixels, int offset)
    {
        byte alpha = pixels[offset + 3];
        return alpha == 0 ? SKColors.Transparent : new SKColor(
            (byte)Math.Min(255, (pixels[offset + 2] * 255 + alpha / 2) / alpha),
            (byte)Math.Min(255, (pixels[offset + 1] * 255 + alpha / 2) / alpha),
            (byte)Math.Min(255, (pixels[offset] * 255 + alpha / 2) / alpha), alpha);
    }

    // 채우기 색을 원래 픽셀 위에 알파 합성하고 동일한 결과는 변경 수에서 제외합니다.
    private static int Paint(Span<byte> pixels, int offset, SKColor fill)
    {
        int alpha = fill.Alpha, inverse = 255 - alpha;
        byte blue = (byte)((fill.Blue * alpha + pixels[offset] * inverse + 127) / 255);
        byte green = (byte)((fill.Green * alpha + pixels[offset + 1] * inverse + 127) / 255);
        byte red = (byte)((fill.Red * alpha + pixels[offset + 2] * inverse + 127) / 255);
        byte resultAlpha = (byte)(alpha + (pixels[offset + 3] * inverse + 127) / 255);
        bool changed = pixels[offset] != blue || pixels[offset + 1] != green || pixels[offset + 2] != red || pixels[offset + 3] != resultAlpha;
        pixels[offset] = blue; pixels[offset + 1] = green; pixels[offset + 2] = red; pixels[offset + 3] = resultAlpha;
        return changed ? 1 : 0;
    }
}
