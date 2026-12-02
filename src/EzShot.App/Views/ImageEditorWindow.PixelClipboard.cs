using SkiaSharp;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    // Ctrl+C는 선택 픽셀을 우선 복사하고 선택이 없거나 전체 복사 요청이면 기존 출력 경로를 사용합니다.
    private async Task CopyImageFromShortcutToAsync(bool entireImage, Func<byte[], Task<bool>> receivePng)
    {
        ArgumentNullException.ThrowIfNull(receivePng);
        if (entireImage || OriginalViewButton.IsChecked == true ||
            (_pixelTransform is null && _pixelSelection is not { Count: >= 3 }))
        {
            await CopyCurrentEditToAsync(receivePng);
            return;
        }
        if (_session is null || _isClosed || _pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive || !TryBeginOutputAction()) return;
        var session = _session;
        try
        {
            var bytes = _pixelTransform is { } transform ? transform.CopyPixelsPng() : session.CopyPixelSelection(_pixelSelection!);
            bool copied = await receivePng(bytes);
            if (!_isClosed && ReferenceEquals(session, _session))
                EditorStatusText.Text = copied ? "선택 영역을 복사했습니다. Ctrl+V로 이미지 객체를 붙여넣으세요." : "선택 영역 복사에 실패했습니다.";
        }
        catch (Exception ex)
        {
            if (!_isClosed && ReferenceEquals(session, _session)) EditorStatusText.Text = $"선택 영역을 복사하지 못했습니다. {ex.Message}";
        }
        finally { EndOutputAction(); }
    }

    // 기존 단일 이미지 붙여넣기 호출을 공통 이미지 묶음 경로로 전달합니다.
    private Task<bool> PasteImageFromAsync(Func<Task<byte[]?>> readImage)
    {
        ArgumentNullException.ThrowIfNull(readImage);
        return PasteImagesFromAsync(async () => await readImage() is { } bytes ? new[] { bytes } : Array.Empty<byte[]>());
    }

    // 미편집 빈 캔버스는 첫 이미지에 맞추고 편집된 화면에는 중앙부터 객체를 추가합니다.
    private async Task<bool> PasteImagesFromAsync(Func<Task<IReadOnlyList<byte[]>>> readImages)
    {
        ArgumentNullException.ThrowIfNull(readImages);
        if (_isClosed || _isSwitchingHistoryItem || OriginalViewButton.IsChecked == true || _pixelSelecting || _pixelTransformDragging ||
            _pointerActive || _dropActive || _canvasResizeSession is not null || !TryBeginOutputAction()) return false;
        var session = _session;
        long? version = session?.ContentVersion;
        int loadVersion = _imageLoadVersion;
        var selection = _pixelSelection;
        var transform = _pixelTransform;
        var bounds = transform?.Bounds;
        var rotation = transform?.Rotation;
        int insertedCount = 0;
        try
        {
            var images = await readImages();
            if (_isClosed || loadVersion != _imageLoadVersion || !ReferenceEquals(session, _session) || version != session?.ContentVersion || _isEffectApplying ||
                !ReferenceEquals(selection, _pixelSelection) || !ReferenceEquals(transform, _pixelTransform) ||
                bounds != _pixelTransform?.Bounds || rotation != _pixelTransform?.Rotation || OriginalViewButton.IsChecked == true ||
                _pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive || _inlineTextSession is not null || _canvasResizeSession is not null)
                return false;
            if (images.Count == 0)
            {
                EditorStatusText.Text = "클립보드에 붙여넣을 이미지가 없습니다.";
                return false;
            }
            var positions = new List<SKPoint>();
            bool fitFirstImage = session?.IsAwaitingFirstImage == true;
            int canvasWidth = fitFirstImage ? 0 : session?.Width ?? 0, canvasHeight = fitFirstImage ? 0 : session?.Height ?? 0;
            foreach (var bytes in images)
            {
                using var stream = new SKMemoryStream(bytes);
                using var codec = SKCodec.Create(stream) ?? throw new ArgumentException("클립보드 이미지를 해석할 수 없습니다.");
                if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || codec.Info.Width > 32768 || codec.Info.Height > 32768 ||
                    (long)codec.Info.Width * codec.Info.Height > 64_000_000)
                    throw new ArgumentException("붙여넣을 이미지가 지원 크기를 초과합니다.");
                if (canvasWidth == 0) { canvasWidth = codec.Info.Width; canvasHeight = codec.Info.Height; }
                float offset = (float)(positions.Count * 24 / (session is null ? 1 : _imageZoom));
                positions.Add(new SKPoint(MathF.Floor((canvasWidth - codec.Info.Width) / 2f) + offset,
                    MathF.Floor((canvasHeight - codec.Info.Height) / 2f) + offset));
            }
            bool createdCanvas = session is null;
            if (createdCanvas)
            {
                if (!await InitializeBlankCanvasAsync(canvasWidth, canvasHeight)) return false;
                session = _session!;
            }
            CommitPixelTransform();
            var canvasOffset = SKPoint.Empty;
            for (int index = 0; index < images.Count; index++)
            {
                canvasOffset += session!.InsertImage(images[index], positions[index] + canvasOffset);
                insertedCount++;
            }
            var inserted = session!.Core.SelectedAnnotation;
            CancelPixelSelection();
            SelectEditorUiTool("Select");
            if (inserted is not null) session.Core.Select(inserted);
            RenderSession();
            if (createdCanvas || fitFirstImage) ApplyInitialFitZoom();
            FocusEditorRootForKeyboardShortcuts();
            EditorStatusText.Text = $"이미지 {insertedCount}개를 붙여넣었습니다. 이동·크기 조절과 Ctrl+Z 실행 취소가 가능합니다.";
            return true;
        }
        catch (Exception ex)
        {
            if (!_isClosed && ReferenceEquals(session, _session))
                EditorStatusText.Text = insertedCount == 0 ? $"이미지를 붙여넣지 못했습니다. {ex.Message}" :
                    $"이미지 {insertedCount}개를 붙여넣었지만 나머지는 적용하지 못했습니다. Ctrl+Z로 되돌릴 수 있습니다. {ex.Message}";
            return false;
        }
        finally { EndOutputAction(); }
    }
}
