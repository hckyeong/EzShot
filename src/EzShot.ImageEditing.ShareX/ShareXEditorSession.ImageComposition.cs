using ShareX.ImageEditor.Core.Annotations;
using EzShot.ImageEditing.ShareX.Rendering;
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

    // 이미지 이동과 현재 사진들의 전체 바운드에 따른 캔버스 맞춤을 한 이력으로 기록합니다.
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
            var (width, height, offset) = ValidateComposition(GetRotatedImageBounds(new SKRect(position.X, position.Y, position.X + bounds.Width, position.Y + bounds.Height), source.RotationAngle),
                source.ImageBitmap?.ByteCount ?? 0, positionOnly: true, replacedId: annotationId);
            if (width == Width && height == Height && offset == SKPoint.Empty)
            {
                Core.CommitHostImageMove(source, delta);
                _region = null;
                return SKPoint.Empty;
            }
            return ComposeImage(source, annotationId, delta);
        }
    }

    // 드래그 미리보기와 확정이 같은 사진 바운드를 사용하며 이동 전 위치는 중복 포함하지 않습니다.
    public SKRect GetImageCompositionBounds(SKRect imageBounds, Guid? replacedId = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return GetCompositionBounds(imageBounds, replacedId);
        }
    }

    // 첫 이미지를 기다리는 기본 바탕은 제외하고 실제 원본과 다른 이미지의 정렬 바운드를 복사합니다.
    public IReadOnlyList<SKRect> GetImageAlignmentBounds(Guid? excludedId = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var targets = new List<SKRect>();
            if (!IsAwaitingFirstImage && !Core.SourceContentBounds.IsEmpty) targets.Add(Core.SourceContentBounds);
            foreach (var image in Core.Annotations.OfType<ImageAnnotation>())
                if (image.Id != excludedId) targets.Add(GetRotatedImageBounds(image.GetBounds(), image.RotationAngle));
            return targets;
        }
    }

    // 미편집 빈 작업의 첫 이미지에만 기본 바탕을 제외하고 편집 이후에는 기존 영역을 보존합니다.
    private SKRect GetCompositionSourceBounds(bool hasImage, Guid? replacedId) =>
        hasImage && replacedId is null && IsAwaitingFirstImage ? SKRect.Empty : Core.SourceContentBounds;

    // 기본 바탕 보존 여부와 이미지·주석의 바운드를 합쳐 자동 여백을 계산합니다.
    private SKRect GetCompositionBounds(SKRect? imageBounds, Guid? replacedId)
    {
        var sourceBounds = GetCompositionSourceBounds(imageBounds.HasValue, replacedId);
        var bounds = sourceBounds;
        foreach (var annotation in Core.Annotations)
        {
            if (annotation.Id == replacedId) continue;
            var visible = annotation switch
            {
                ImageAnnotation or BaseEffectAnnotation => GetRotatedImageBounds(annotation.GetBounds(), annotation.RotationAngle),
                RectangleAnnotation or EllipseAnnotation or LineAnnotation or ArrowAnnotation or FreehandAnnotation =>
                    DrawingPreviewState.VisualBounds(annotation),
                _ => AnnotationPreviewState.VisualBounds(annotation)
            };
            if (annotation is not ImageAnnotation)
                visible = SKRect.Intersect(visible, new SKRect(0, 0, Width, Height));
            if (!visible.IsEmpty) bounds = bounds.IsEmpty ? visible : SKRect.Union(bounds, visible);
        }
        if (imageBounds is { IsEmpty: false } candidate) bounds = bounds.IsEmpty ? candidate : SKRect.Union(bounds, candidate);
        // 마지막 객체를 삭제해도 편집 가능한 투명 화면은 남기되 고정 원본으로 만들지는 않습니다.
        if (bounds.IsEmpty) return new SKRect(0, 0, Width, Height);
        // 빈 작업에는 고정 픽셀 원점이 없으므로 소수점 이동만으로 1픽셀 여백을 추가하지 않습니다.
        if (sourceBounds.IsEmpty)
            return new SKRect(bounds.Left, bounds.Top, bounds.Left + (float)Math.Ceiling(bounds.Width), bounds.Top + (float)Math.Ceiling(bounds.Height));
        return new SKRect((float)Math.Floor(bounds.Left), (float)Math.Floor(bounds.Top),
            (float)Math.Ceiling(bounds.Right), (float)Math.Ceiling(bounds.Bottom));
    }

    // 선택 이미지의 크기·회전 조절을 마칠 때 입력 전 이력과 함께 자동 맞춤을 확정합니다.
    private bool CompleteImageCanvasFit()
    {
        if (Core.SelectedAnnotation is not ImageAnnotation image) return false;
        var bounds = GetCompositionBounds(GetRotatedImageBounds(image.GetBounds(), image.RotationAngle), image.Id);
        if (bounds == new SKRect(0, 0, Width, Height)) return false;
        ComposeImage(image, image.Id);
        return true;
    }

    // 유한한 이미지 좌표만 허용하여 정수 변환 전 비정상 입력을 차단합니다.
    private static void ValidateCompositionPosition(SKPoint position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(position), "이미지 위치는 유한한 좌표여야 합니다.");
    }

    // 첫 이미지 맞춤을 포함한 캔버스·바탕 보존 상태·주석을 단일 이력으로 교체합니다.
    private SKPoint ComposeImage(ImageAnnotation? image, Guid? replacedId, SKPoint imageDelta = default)
    {
        var imageBounds = image?.GetBounds() ?? SKRect.Empty;
        imageBounds.Offset(imageDelta);
        var (width, height, offset) = ValidateComposition(image == null ? null : GetRotatedImageBounds(imageBounds, image.RotationAngle),
            image?.ImageBitmap?.ByteCount ?? 0, replacedId: replacedId);
        var contentBounds = GetCompositionSourceBounds(image != null, replacedId);
        if (!contentBounds.IsEmpty) contentBounds.Offset(offset);
        SKBitmap? canvas = null;
        List<Annotation>? annotations = new();
        try
        {
            if (width != Width || height != Height || offset != SKPoint.Empty || contentBounds != Core.SourceContentBounds)
            {
                canvas = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                if (canvas.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("합성 캔버스를 할당할 수 없습니다.");
                using var drawing = new SKCanvas(canvas);
                drawing.Clear(SKColors.Transparent);
                drawing.DrawBitmap(Core.SourceImage!, offset);
            }
            foreach (var existing in Core.Annotations)
            {
                if (existing.Id == replacedId && image == null) continue;
                var copy = existing.Id == replacedId ? image!.Clone() : existing.Clone();
                annotations.Add(copy);
                ValidateCompositionClone(existing.Id == replacedId ? image! : existing, copy);
                if (existing.Id == replacedId) OffsetAnnotation(copy, imageDelta);
                OffsetAnnotation(copy, offset);
            }
            if (replacedId == null && image != null)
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
            Core.CommitHostImageComposition(ownedCanvas, ownedAnnotations, image?.Id, contentBounds);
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

    // 바탕 보존 상태가 바뀌는 첫 삽입까지 포함해 캔버스와 이력 복제 메모리를 검증합니다.
    private (int Width, int Height, SKPoint Offset) ValidateComposition(SKRect? imageBounds, long imageBytes,
        bool positionOnly = false, Guid? replacedId = null)
    {
        var bounds = GetCompositionBounds(imageBounds, replacedId);
        double width = (double)bounds.Right - bounds.Left, height = (double)bounds.Bottom - bounds.Top;
        var offset = new SKPoint(-bounds.Left, -bounds.Top);
        if (!double.IsFinite(width) || !double.IsFinite(height) || width > 32768 || height > 32768)
            throw new ArgumentOutOfRangeException(nameof(bounds), "캔버스의 한 변은 최대 32768px입니다.");
        ValidatePixelDimensions((long)width, (long)height);
        if (_pointerActive)
            throw new InvalidOperationException("진행 중인 포인터 입력을 완료하거나 취소한 뒤 이미지를 합성해야 합니다.");

        // 위치만 기록하는 이동에는 신규 비트맵 할당이 없으므로 합성 복제 예산이 필요하지 않습니다.
        if (positionOnly && width == Width && height == Height && offset == SKPoint.Empty)
            return ((int)width, (int)height, SKPoint.Empty);

        long sourceBytes = Core.SourceImage?.ByteCount ?? 0;
        long extraBytes = checked(2 * imageBytes);
        if (width != Width || height != Height || offset != SKPoint.Empty || GetCompositionSourceBounds(imageBounds.HasValue, replacedId) != Core.SourceContentBounds)
            extraBytes = checked(extraBytes + sourceBytes + 4L * (int)width * (int)height);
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
        return ((int)width, (int)height, offset);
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
