using System.Buffers.Binary;
using System.Text.Json;
using EzShot.ImageEditing.ShareX;
using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;

namespace EzShot.DesktopHost;

internal sealed partial class ImageDocument
{
    private const long PreviewBudget = 48L * 1024 * 1024;
    private DrawingPreviewState? _drawingPreview;
    private AnnotationPreviewState? _annotationPreview;
    private ImageMovePreviewLayers? _movePreview;
    private long _interaction;
    private long _background;
    private long _lastContent = -1;
    private PixelSelectionTransform? _renderedTransform;
    private bool _lastOriginal;
    private int _mode;

    // 세션과 입력 상태에 맞는 전체 프레임 또는 변경된 타일만 바이너리로 반환합니다.
    internal byte[] Frame(bool force, CancellationToken token)
    {
        if (force) InvalidateFrame();
        try
        {
            if (!ShowOriginal && _pixels is { } transform)
            {
                if (_mode == 4 && ReferenceEquals(transform, _renderedTransform))
                    return ImageFrame.Pack(Session.Width, Session.Height, 0, 1, [], token);
                ClearPreview();
                var scale = FitScale((long)transform.Background.Width * transform.Background.Height + (long)transform.Pixels.Width * transform.Pixels.Height);
                using var background = ResizeForDisplay(transform.Background, scale);
                using var pixels = ResizeForDisplay(transform.Pixels, scale);
                var packet = ImageFrame.Pack(Session.Width, Session.Height, 4, scale,
                    [new(0, 0, 0, background ?? transform.Background), new(4, 0, 0, pixels ?? transform.Pixels)], token);
                _mode = 4; _renderedTransform = transform;
                return packet;
            }
            if (!ShowOriginal && _move?.Active == true) return FrameMove(token);
            if (!ShowOriginal && Session.GetDrawingInteraction() is { } drawing) return FrameDrawing(drawing, token);
            if (!ShowOriginal && Session.GetAnnotationInteraction() is { } annotation) return FrameAnnotation(annotation, token);
            if (_mode == 1 && Session.ContentVersion == _lastContent && ShowOriginal == _lastOriginal)
                return ImageFrame.Pack(Session.Width, Session.Height, 0, 1, [], token);
            ClearPreview();
            using var bitmap = ShowOriginal ? SKBitmap.Decode(Original) ?? throw new InvalidDataException("원본을 표시할 수 없습니다.") : Session.Render();
            var frame = BaseFrame(bitmap, token);
            _mode = 1; _lastContent = Session.ContentVersion; _lastOriginal = ShowOriginal;
            return frame;
        }
        catch { InvalidateFrame(); throw; }
    }

    // ShareX의 입력 배경과 그림 타일을 재사용해 펜·선의 변경 영역만 보냅니다.
    private byte[] FrameDrawing(EzShot.ImageEditing.ShareX.DrawingInteractionSnapshot snapshot, CancellationToken token)
    {
        bool reset = _drawingPreview is null || _interaction != snapshot.InteractionId || _background != snapshot.BackgroundVersion;
        if (reset)
        {
            ClearPreview();
            var core = Session.Core;
            _drawingPreview = ShareXSceneRenderer.CreateDrawingPreview(core.SourceImage!, core.Annotations,
                snapshot.PendingAnnotation.Id, new(0, 0, Session.Width, Session.Height), PreviewBudget);
            _interaction = snapshot.InteractionId; _background = snapshot.BackgroundVersion;
        }
        var preview = _drawingPreview!;
        return FrameTiles(reset, preview.PixelScale, preview.Below, preview.Above, preview.Update(snapshot.PendingAnnotation), token);
    }

    // 움직이는 주석과 옵션 조작에는 엔진의 선택 주석 타일을 그대로 제공합니다.
    private byte[] FrameAnnotation(EzShot.ImageEditing.ShareX.AnnotationInteractionSnapshot snapshot, CancellationToken token)
    {
        bool reset = _annotationPreview is null || _interaction != snapshot.InteractionId || _background != snapshot.BackgroundVersion;
        if (reset)
        {
            ClearPreview();
            var core = Session.Core;
            _annotationPreview = ShareXSceneRenderer.CreateAnnotationPreview(core.SourceImage!, core.Annotations,
                snapshot.ActiveAnnotation.Id, new(0, 0, Session.Width, Session.Height), PreviewBudget);
            _interaction = snapshot.InteractionId; _background = snapshot.BackgroundVersion;
        }
        var preview = _annotationPreview!;
        return FrameTiles(reset, preview.PixelScale, preview.Below, preview.Above, preview.Update(snapshot.ActiveAnnotation), token);
    }

    // 새 상호작용에서만 정지층을 전달하고 이후에는 타일의 안쪽 픽셀만 갱신합니다.
    private byte[] FrameTiles(bool reset, float scale, SKBitmap? below, SKBitmap? above,
        IReadOnlyList<DrawingPreviewTile> changes, CancellationToken token)
    {
        var parts = new List<ImageFrame.Part>();
        if (reset && below is not null) parts.Add(new(1, 0, 0, below));
        if (reset && above is not null) parts.Add(new(3, 0, 0, above));
        foreach (var tile in changes)
            parts.Add(new(2, tile.PixelBounds.Left, tile.PixelBounds.Top, tile.Bitmap, tile.Padding, tile.Padding,
                tile.PixelBounds.Width, tile.PixelBounds.Height));
        var packet = ImageFrame.Pack(Session.Width, Session.Height, reset ? 2 : parts.Count > 0 ? 3 : 0, scale, parts, token);
        _mode = 2;
        return packet;
    }

    // 이미지 이동 시작에서 한 번만 세 레이어를 얻고 이후에는 화면 기하만 바꿉니다.
    private byte[] FrameMove(CancellationToken token)
    {
        if (_mode == 5 && _movePreview is not null) return ImageFrame.Pack(Session.Width, Session.Height, 0, _movePreview.PixelScale, [], token);
        ClearPreview();
        var core = Session.Core;
        var preview = _movePreview = ShareXSceneRenderer.CreateImageMovePreview(core.SourceImage!, core.Annotations,
            _move!.Id, new(0, 0, Session.Width, Session.Height), PreviewBudget);
        var parts = new List<ImageFrame.Part>
        {
            new(1, 0, 0, preview.Below),
            new(4, (int)Math.Round(preview.MovingBounds.Left * preview.PixelScale),
                (int)Math.Round(preview.MovingBounds.Top * preview.PixelScale), preview.Moving)
        };
        if (preview.Above is { } above) parts.Add(new(3, 0, 0, above));
        var frame = ImageFrame.Pack(Session.Width, Session.Height, 5, preview.PixelScale, parts, token);
        _mode = 5;
        return frame;
    }

    // 배경·다른 효과의 미리보기는 실제 파일과 편집 이력을 바꾸지 않습니다.
    internal async Task<byte[]> EffectFrameAsync(string id, JsonElement values, CancellationToken token)
    {
        using var image = string.IsNullOrEmpty(id)
            ? await Session.PreviewCommandAsync(Session.ToolId, token)
            : await Session.PreviewEffectAsync(ImageToolOptions.CreateEffect(id, values), token);
        if (image is null) return Frame(true, token);
        InvalidateFrame();
        return BaseFrame(image, token);
    }

    // 실제 배경 명령이나 ShareX 효과만 한 단계 이력으로 적용합니다.
    internal async Task<bool> ApplyEffectAsync(string id, JsonElement values, CancellationToken token)
    {
        CommitPending();
        return string.IsNullOrEmpty(id)
            ? Session.Execute(Session.ToolId)
            : await Session.ApplyEffectAsync(ImageToolOptions.CreateEffect(id, values), token);
    }

    // 합성 픽셀의 저장 크기와 화면 전송 크기를 분리합니다.
    private static byte[] BaseFrame(SKBitmap image, CancellationToken token)
    {
        var scale = FitScale((long)image.Width * image.Height);
        using var display = ResizeForDisplay(image, scale);
        return ImageFrame.Pack(image.Width, image.Height, 1, scale, [new(0, 0, 0, display ?? image)], token);
    }

    // 대형 원본은 바이너리 제한 안에서만 축소한 뒤 화면에서 원래 좌표에 맞춥니다.
    private static float FitScale(long pixels) => (float)Math.Min(1, Math.Sqrt(PreviewBudget / (4d * pixels)));

    // 표시 전용 비트맵은 Skia에서 만들고 원본은 그대로 둡니다.
    private static SKBitmap? ResizeForDisplay(SKBitmap bitmap, float scale)
    {
        if (scale >= 1) return null;
        var info = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)),
            SKColorType.Bgra8888, SKAlphaType.Premul);
        return bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear))
            ?? throw new InvalidOperationException("화면에 표시할 이미지 크기를 조절할 수 없습니다.");
    }

    // 취소·재연결 후에는 클라이언트가 정지층부터 다시 받을 수 있게 합니다.
    private void InvalidateFrame() { ClearPreview(); _mode = 0; _lastContent = -1; }

    // 표시용 타일과 독립 비트맵만 해제하고 편집 세션은 보존합니다.
    private void ClearPreview()
    {
        _drawingPreview?.Dispose(); _drawingPreview = null;
        _annotationPreview?.Dispose(); _annotationPreview = null;
        _movePreview?.Dispose(); _movePreview = null;
        _renderedTransform = null;
    }
}

internal static class ImageFrame
{
    private const uint Magic = 0x4d495a45;
    private const int FrameHeader = 24, PartHeader = 20;
    internal sealed record Part(int Layer, int X, int Y, SKBitmap Bitmap, int SourceX = 0, int SourceY = 0,
        int? Width = null, int? Height = null);

    // Skia에서 곧바로 RGBA 비선곱 알파로 읽어 HTML ImageData에 같은 값을 전달합니다.
    internal static unsafe byte[] Pack(int width, int height, int mode, float scale, IReadOnlyList<Part> parts, CancellationToken token)
    {
        long size = FrameHeader;
        foreach (var part in parts)
        {
            var w = part.Width ?? part.Bitmap.Width;
            var h = part.Height ?? part.Bitmap.Height;
            if (w < 1 || h < 1 || part.SourceX < 0 || part.SourceY < 0 ||
                (long)part.SourceX + w > part.Bitmap.Width || (long)part.SourceY + h > part.Bitmap.Height)
                throw new InvalidDataException("이미지 표시 영역이 올바르지 않습니다.");
            size = checked(size + PartHeader + (long)w * h * 4);
        }
        if (size > HostProtocol.MaximumBinary) throw new InvalidDataException("이미지 표시 레이어의 메모리 한도를 초과했습니다.");
        var bytes = GC.AllocateUninitializedArray<byte>((int)size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Magic);
        Write(bytes, 4, width); Write(bytes, 8, height); Write(bytes, 12, mode);
        Write(bytes, 16, parts.Count); BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(20), scale);
        int offset = FrameHeader;
        using var srgb = SKColorSpace.CreateSrgb();
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            var w = part.Width ?? part.Bitmap.Width;
            var h = part.Height ?? part.Bitmap.Height;
            Write(bytes, offset, part.Layer); Write(bytes, offset + 4, part.X); Write(bytes, offset + 8, part.Y);
            Write(bytes, offset + 12, w); Write(bytes, offset + 16, h);
            offset += PartHeader;
            using var pixels = part.Bitmap.PeekPixels() ?? throw new InvalidDataException("표시 픽셀이 없습니다.");
            var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul, srgb);
            fixed (byte* pointer = &bytes[offset])
                if (!pixels.ReadPixels(info, (nint)pointer, info.RowBytes, part.SourceX, part.SourceY))
                    throw new InvalidDataException("표시 픽셀을 RGBA로 변환할 수 없습니다.");
            offset += checked(w * h * 4);
        }
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    // 바이너리 프레임의 작은 메타데이터는 리틀엔디언으로 고정합니다.
    private static void Write(Span<byte> bytes, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes[offset..], value);
}
