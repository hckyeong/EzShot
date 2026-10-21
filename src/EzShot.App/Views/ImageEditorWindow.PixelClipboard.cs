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

    // 현재 클립보드 이미지를 캔버스 중앙에 독립 객체로 붙이고 비동기 읽기 중 바뀐 작업은 덮어쓰지 않습니다.
    private async Task<bool> PasteImageFromAsync(Func<Task<byte[]?>> readImage)
    {
        ArgumentNullException.ThrowIfNull(readImage);
        if (_session is null || _isClosed || OriginalViewButton.IsChecked == true || _pixelSelecting || _pixelTransformDragging ||
            _pointerActive || _dropActive || _canvasResizeSession is not null || !TryBeginOutputAction()) return false;
        var session = _session;
        long version = session.ContentVersion;
        var selection = _pixelSelection;
        var transform = _pixelTransform;
        var bounds = transform?.Bounds;
        var rotation = transform?.Rotation;
        try
        {
            var bytes = await readImage();
            if (_isClosed || !ReferenceEquals(session, _session) || version != session.ContentVersion || _isEffectApplying ||
                !ReferenceEquals(selection, _pixelSelection) || !ReferenceEquals(transform, _pixelTransform) ||
                bounds != _pixelTransform?.Bounds || rotation != _pixelTransform?.Rotation || OriginalViewButton.IsChecked == true ||
                _pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive || _inlineTextSession is not null || _canvasResizeSession is not null)
                return false;
            if (bytes is null)
            {
                EditorStatusText.Text = "클립보드에 붙여넣을 이미지가 없습니다.";
                return false;
            }
            using var stream = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(stream) ?? throw new ArgumentException("클립보드 이미지를 해석할 수 없습니다.");
            var position = new SKPoint(MathF.Floor((session.Width - codec.Info.Width) / 2f), MathF.Floor((session.Height - codec.Info.Height) / 2f));
            CommitPixelTransform();
            session.InsertImage(bytes, position);
            var inserted = session.Core.SelectedAnnotation;
            CancelPixelSelection();
            SelectEditorUiTool("Select");
            if (inserted is not null) session.Core.Select(inserted);
            RenderSession();
            FocusEditorRootForKeyboardShortcuts();
            EditorStatusText.Text = "선택 영역을 이미지 객체로 붙여넣었습니다. 이동·크기 조절과 Ctrl+Z 실행 취소가 가능합니다.";
            return true;
        }
        catch (Exception ex)
        {
            if (!_isClosed && ReferenceEquals(session, _session)) EditorStatusText.Text = $"이미지를 붙여넣지 못했습니다. {ex.Message}";
            return false;
        }
        finally { EndOutputAction(); }
    }
}
