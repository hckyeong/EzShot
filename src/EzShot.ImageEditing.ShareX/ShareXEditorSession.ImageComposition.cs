using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public sealed partial class ShareXEditorSession
{
    // 원본 해상도로 이미지를 삽입하고 캔버스의 좌상단 이동량을 반환합니다.
    public SKPoint InsertImage(byte[] png, SKPoint position)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ValidateCompositionPosition(position);
            ArgumentNullException.ThrowIfNull(png);
            using (var stream = new SKMemoryStream(png))
            using (var codec = SKCodec.Create(stream) ?? throw new ArgumentException("이미지를 해석할 수 없습니다.", nameof(png)))
            {
                ValidatePixelDimensions(codec.Info.Width, codec.Info.Height);
                ValidateComposition(new SKRect(position.X, position.Y, position.X + codec.Info.Width, position.Y + codec.Info.Height),
                    4L * codec.Info.Width * codec.Info.Height);
            }
            var bitmap = DecodeValidatedImage(png);
            ImageAnnotation? image = new();
            image.SetImage(bitmap);
            try
            {
                image.StartPoint = position;
                image.EndPoint = position + new SKPoint(bitmap.Width, bitmap.Height);
                return ComposeImage(image, null);
            }
            finally { image.Dispose(); }
        }
    }

    // 이미지 주석을 지정 좌상단으로 옮기고 필요한 확장을 한 이력으로 기록합니다.
    public SKPoint MoveImage(Guid annotationId, SKPoint position)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ValidateCompositionPosition(position);
            var source = Core.Annotations.FirstOrDefault(annotation => annotation.Id == annotationId) as ImageAnnotation
                ?? throw new ArgumentException("이동할 이미지 주석이 없습니다.", nameof(annotationId));
            var bounds = source.GetBounds();
            var delta = position - new SKPoint(bounds.Left, bounds.Top);
            if (delta == SKPoint.Empty) return SKPoint.Empty;
            var (width, height, _) = ValidateComposition(GetRotatedImageBounds(new SKRect(position.X, position.Y, position.X + bounds.Width, position.Y + bounds.Height), source.RotationAngle),
                source.ImageBitmap?.ByteCount ?? 0, positionOnly: true);
            if (width == Width && height == Height)
            {
                Core.CommitHostImageMove(source, delta);
                _region = null;
                return SKPoint.Empty;
            }
            return ComposeImage(source, annotationId, delta);
        }
    }

    // 유한한 이미지 좌표만 허용하여 정수 변환 전 비정상 입력을 차단합니다.
    private static void ValidateCompositionPosition(SKPoint position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(position), "이미지 위치는 유한한 좌표여야 합니다.");
    }

    // 변경될 캔버스와 주석을 먼저 완성한 뒤 단일 트랜잭션으로 소유권을 전달합니다.
    private SKPoint ComposeImage(ImageAnnotation image, Guid? replacedId, SKPoint imageDelta = default)
    {
        var imageBounds = image.GetBounds();
        imageBounds.Offset(imageDelta);
        var (width, height, offset) = ValidateComposition(GetRotatedImageBounds(imageBounds, image.RotationAngle), image.ImageBitmap?.ByteCount ?? 0);
        SKBitmap? canvas = null;
        List<Annotation>? annotations = new();
        try
        {
            if (width != Width || height != Height)
            {
                canvas = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (canvas.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("확장 캔버스를 할당할 수 없습니다.");
                using var drawing = new SKCanvas(canvas);
                drawing.Clear(SKColors.Transparent);
                drawing.DrawBitmap(Core.SourceImage!, offset);
            }
            foreach (var existing in Core.Annotations)
            {
                var copy = existing.Id == replacedId ? image.Clone() : existing.Clone();
                annotations.Add(copy);
                ValidateCompositionClone(existing.Id == replacedId ? image : existing, copy);
                if (existing.Id == replacedId) OffsetAnnotation(copy, imageDelta);
                OffsetAnnotation(copy, offset);
            }
            if (replacedId == null)
            {
                var copy = image.Clone();
                annotations.Add(copy);
                ValidateCompositionClone(image, copy);
                OffsetAnnotation(copy, offset);
            }
            var ownedCanvas = canvas;
            var ownedAnnotations = annotations;
            canvas = null;
            annotations = null;
            Core.CommitHostImageComposition(ownedCanvas, ownedAnnotations, image.Id);
            _region = null;
            return offset;
        }
        finally
        {
            canvas?.Dispose();
            if (annotations != null)
                foreach (var annotation in annotations) (annotation as IDisposable)?.Dispose();
        }
    }

    // 합집합 크기와 이력·주석 복제의 추가 메모리를 실제 할당 전에 검증합니다.
    private (int Width, int Height, SKPoint Offset) ValidateComposition(SKRect bounds, long imageBytes, bool positionOnly = false)
    {
        double left = Math.Floor(Math.Min(0, bounds.Left));
        double top = Math.Floor(Math.Min(0, bounds.Top));
        double right = Math.Ceiling(Math.Max(Width, bounds.Right));
        double bottom = Math.Ceiling(Math.Max(Height, bounds.Bottom));
        double width = right - left, height = bottom - top;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width > 32768 || height > 32768)
            throw new ArgumentOutOfRangeException(nameof(bounds), "캔버스의 한 변은 최대 32768px입니다.");
        ValidatePixelDimensions((long)width, (long)height);
        if (_pointerActive)
            throw new InvalidOperationException("진행 중인 포인터 입력을 완료하거나 취소한 뒤 이미지를 합성해야 합니다.");

        // 위치만 기록하는 이동에는 신규 비트맵 할당이 없으므로 합성 복제 예산이 필요하지 않습니다.
        if (positionOnly && width == Width && height == Height)
            return ((int)width, (int)height, SKPoint.Empty);

        long sourceBytes = Core.SourceImage?.ByteCount ?? 0;
        long extraBytes = checked(2 * imageBytes);
        if (width != Width || height != Height) extraBytes = checked(extraBytes + sourceBytes + 4L * (int)width * (int)height);
        foreach (var annotation in Core.Annotations)
        {
            if (annotation is ImageAnnotation { ImageBitmap: { } bitmap }) extraBytes = checked(extraBytes + 2L * bitmap.ByteCount);
            if (annotation is BaseEffectAnnotation effect)
            {
                var effectBounds = effect.GetBounds();
                double effectPixels = Math.Ceiling(Math.Abs(effectBounds.Width)) * Math.Ceiling(Math.Abs(effectBounds.Height));
                if (!double.IsFinite(effectPixels) || effectPixels > 64_000_000)
                    throw new ArgumentOutOfRangeException(nameof(bounds), "효과 영역의 메모리 한도를 초과했습니다.");
                extraBytes = checked(extraBytes + 4L * (long)effectPixels + 8L * (int)width * (int)height);
            }
        }
        ValidateCompositionAllocation(extraBytes);
        return ((int)width, (int)height, new SKPoint((float)-left, (float)-top));
    }

    // 신규 합성 한 번의 추가 비트맵 할당은 512MiB 이내로 제한합니다.
    internal static void ValidateCompositionAllocation(long bytes)
    {
        if (bytes < 0 || bytes > 512L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(bytes), "이미지 합성의 추가 메모리는 최대 512MiB까지 지원합니다.");
    }

    // 이미지 중심 회전 후 네 모서리를 포함하는 표시 영역을 구합니다.
    private static SKRect GetRotatedImageBounds(SKRect bounds, float angle)
    {
        if (angle == 0) return bounds;
        double radians = angle * Math.PI / 180;
        double cosine = Math.Abs(Math.Cos(radians)), sine = Math.Abs(Math.Sin(radians));
        float halfWidth = (float)((bounds.Width * cosine + bounds.Height * sine) / 2);
        float halfHeight = (float)((bounds.Width * sine + bounds.Height * cosine) / 2);
        return new SKRect(bounds.MidX - halfWidth, bounds.MidY - halfHeight, bounds.MidX + halfWidth, bounds.MidY + halfHeight);
    }

    // 네이티브 이미지 복제가 실패한 빈 주석은 커밋하기 전에 거부합니다.
    private static void ValidateCompositionClone(Annotation source, Annotation clone)
    {
        if (source is ImageAnnotation { ImageBitmap: not null } && clone is ImageAnnotation { ImageBitmap: null })
            throw new OutOfMemoryException("이미지 주석을 복제할 수 없습니다.");
    }
}
