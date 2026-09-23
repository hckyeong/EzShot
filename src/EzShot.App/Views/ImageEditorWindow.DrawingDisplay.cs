using EzShot.ImageEditing.ShareX;
using EzShot.ImageEditing.ShareX.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private DrawingPreviewState? _drawingDisplay;
    private DrawingInteractionSnapshot? _drawingSnapshot;
    private ShareXEditorSession? _drawingSession;
    private bool _drawingDisplayDirty, _drawingRenderingSubscribed;
    private readonly Dictionary<(int X, int Y), (Canvas Host, Image Image, WriteableBitmap Bitmap)> _drawingTiles = new();

    // 실제 새 주석 입력만 정지층과 부분 갱신 타일 표시로 연결합니다.
    private bool QueueDrawingDisplay()
    {
        try { return PrepareAndQueueDrawingDisplay(); }
        catch (Exception ex)
        {
            HandleDrawingDisplayFailure(ex);
            return true;
        }
    }

    // 정지층 업로드가 모두 끝난 다음 표시 상태를 게시하고 프레임 갱신을 예약합니다.
    private bool PrepareAndQueueDrawingDisplay()
    {
        if (!_pointerActive || _session is not { } session || OriginalViewButton.IsChecked == true) return false;
        var snapshot = session.GetDrawingInteraction();
        if (snapshot is null) return false;
        if (_drawingDisplay is not null && (!ReferenceEquals(_drawingSession, session) ||
            _drawingSnapshot is null || !session.IsDrawingInteractionCurrent(_drawingSnapshot))) ClearDrawingDisplay();
        if (_drawingDisplay is null)
        {
            if (_annotationUpdateTask is not null) { ClearAnnotationDisplay(); return true; }
            ClearAnnotationDisplay();
            ClearImageMoveDisplayCache();
            var reuseBelow = _surfaceBitmap is not null && _presentedContentVersion == snapshot.BackgroundVersion &&
                session.Core.Annotations.OrderBy(annotation => annotation.ZIndex).LastOrDefault()?.Id == snapshot.PendingAnnotation.Id;
            // 정지층·타일·작업 버퍼의 원시 예산이며 기존 화면·이력·WinUI 및 GPU 사본은 제외합니다.
            var display = ShareXSceneRenderer.CreateDrawingPreview(session.Core.SourceImage!, session.Core.Annotations,
                snapshot.PendingAnnotation.Id, new SKRectI(0, 0, session.Width, session.Height), ImageMovePixelBudget,
                reuseBelow: reuseBelow);
            try
            {
                var belowBitmap = display.Below is { } below ? UploadImageMoveBitmap(below) : reuseBelow ? _surfaceBitmap : null;
                var aboveBitmap = display.Above is { } above ? UploadImageMoveBitmap(above) : null;
                _drawingDisplay = display;
                _drawingSnapshot = snapshot;
                _drawingSession = session;
                DrawingBelowImage.Source = belowBitmap;
                DrawingAboveImage.Source = aboveBitmap;
            }
            catch
            {
                display.Dispose();
                ClearDrawingDisplay();
                throw;
            }
            DrawingDisplayLayer.Visibility = Visibility.Visible;
            SourceImage.Visibility = Visibility.Collapsed;
            UpdateDrawingDisplayTransform();
        }
        _drawingDisplayDirty = true;
        if (!_drawingRenderingSubscribed)
        {
            CompositionTarget.Rendering += DrawingDisplay_Rendering;
            _drawingRenderingSubscribed = true;
        }
        return true;
    }

    // 한 표시 프레임에 누적 입력의 마지막 상태를 한 번만 전송합니다.
    private void DrawingDisplay_Rendering(object? sender, object e)
    {
        try { FlushPendingDrawingDisplay(); }
        catch (Exception ex) { HandleDrawingDisplayFailure(ex); }
    }

    // 표시 실패는 현재 입력을 취소하고 오류를 알리며 프레임 이벤트 밖으로 예외를 보내지 않습니다.
    private void HandleDrawingDisplayFailure(Exception error)
    {
        ClearDrawingDisplay();
        try { CancelPointerInteraction(); }
        catch (Exception restoreError)
        {
            // 복원 렌더도 실패하면 입력과 캡처를 해제한 상태에서 두 오류를 함께 알립니다.
            _pointerActive = _isScrollPanning = false;
            EditorStatusText.Text = $"그리기 미리보기와 화면 복원에 실패했습니다. {error.Message} {restoreError.Message}";
            ImageSurface.ReleasePointerCaptures();
            return;
        }
        ImageSurface.ReleasePointerCaptures();
        EditorStatusText.Text = $"그리기 미리보기를 표시하지 못해 입력을 취소했습니다. {error.Message}";
    }

    // 외부 변경은 즉시 정리하고 유효한 입력의 변경 타일만 갱신한 뒤 프레임 구독을 해제합니다.
    private void FlushPendingDrawingDisplay()
    {
        if (_drawingRenderingSubscribed) CompositionTarget.Rendering -= DrawingDisplay_Rendering;
        _drawingRenderingSubscribed = false;
        bool dirty = _drawingDisplayDirty;
        _drawingDisplayDirty = false;
        if (_drawingDisplay is not { } display) return;
        if (_drawingSnapshot is not { } snapshot ||
            !ReferenceEquals(_drawingSession, _session) || _session?.IsDrawingInteractionCurrent(snapshot) != true)
        {
            ClearDrawingDisplay();
            RenderSession();
            return;
        }
        if (!dirty) return;
        foreach (var tile in display.Update(snapshot.PendingAnnotation))
        {
            var key = (tile.X, tile.Y);
            if (!_drawingTiles.TryGetValue(key, out var visual))
            {
                var bitmap = new WriteableBitmap(tile.Bitmap.Width, tile.Bitmap.Height);
                var image = new Image { Source = bitmap, Stretch = Stretch.Fill, IsHitTestVisible = false };
                var host = new Canvas { IsHitTestVisible = false };
                host.Children.Add(image);
                DrawingTilesCanvas.Children.Add(host);
                visual = (host, image, bitmap);
                _drawingTiles.Add(key, visual);
                var scale = 1d / display.PixelScale;
                var bounds = tile.PixelBounds;
                Canvas.SetLeft(host, display.Region.Left + bounds.Left * scale);
                Canvas.SetTop(host, display.Region.Top + bounds.Top * scale);
                host.Width = bounds.Width * scale;
                host.Height = bounds.Height * scale;
                host.Clip = new RectangleGeometry { Rect = new Rect(0, 0, host.Width, host.Height) };
                Canvas.SetLeft(image, -tile.Padding * scale);
                Canvas.SetTop(image, -tile.Padding * scale);
                image.Width = tile.Bitmap.Width * scale;
                image.Height = tile.Bitmap.Height * scale;
            }
            CopyBitmapPixels(tile.Bitmap, visual.Bitmap);
        }
        DrawSelectionHandles();
    }

    // 줌은 원본 좌표 계층의 변환만 바꾸어 타일을 다시 만들지 않습니다.
    private void UpdateDrawingDisplayTransform()
    {
        if (_drawingDisplay is not { } display) return;
        DrawingDisplayLayer.Width = _session!.Width * _imageZoom;
        DrawingDisplayLayer.Height = _session.Height * _imageZoom;
        DrawingCoordinateLayer.Width = _session.Width;
        DrawingCoordinateLayer.Height = _session.Height;
        DrawingCoordinateLayer.RenderTransform = new ScaleTransform { ScaleX = _imageZoom, ScaleY = _imageZoom };
        foreach (var image in new[] { DrawingBelowImage, DrawingAboveImage })
        {
            if (image.Source is not WriteableBitmap bitmap) continue;
            Canvas.SetLeft(image, display.Region.Left);
            Canvas.SetTop(image, display.Region.Top);
            var scale = ReferenceEquals(bitmap, _surfaceBitmap) ? 1d : display.PixelScale;
            image.Width = bitmap.PixelWidth / scale;
            image.Height = bitmap.PixelHeight / scale;
        }
        DrawingDisplayLayer.Clip = new RectangleGeometry { Rect = new Rect(0, 0, DrawingDisplayLayer.Width, DrawingDisplayLayer.Height) };
    }

    // 입력 종료와 취소 시 모든 부분 표시 자원과 프레임 구독을 함께 해제합니다.
    private void ClearDrawingDisplay()
    {
        if (_drawingDisplay is null && !_drawingRenderingSubscribed) return;
        if (_drawingRenderingSubscribed) CompositionTarget.Rendering -= DrawingDisplay_Rendering;
        _drawingRenderingSubscribed = _drawingDisplayDirty = false;
        DrawingBelowImage.Source = DrawingAboveImage.Source = null;
        DrawingTilesCanvas.Children.Clear();
        _drawingTiles.Clear();
        DrawingDisplayLayer.Visibility = Visibility.Collapsed;
        _drawingDisplay?.Dispose();
        _drawingDisplay = null;
        _drawingSnapshot = null;
        _drawingSession = null;
        SourceImage.Visibility = OriginalViewButton.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
    }
}
