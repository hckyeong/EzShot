using EzShot.ImageEditing.ShareX;
using EzShot.ImageEditing.ShareX.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using ShareX.ImageEditor.Core.Annotations;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private AnnotationPreviewState? _annotationDisplay;
    private Control? _annotationOptionOwner;
    private Task? _annotationUpdateTask;
    private Point? _annotationDeferredImageMovePoint;
    private readonly Dictionary<(int X, int Y), DrawingPreviewTile> _annotationUnpublishedTiles = new();
    private AnnotationPreviewState? _annotationUpdatingDisplay;
    private AnnotationInteractionSnapshot? _annotationSnapshot;
    private ShareXEditorSession? _annotationSession;
    private bool _annotationDisplayDirty, _annotationRenderingSubscribed;
    private readonly Dictionary<(int X, int Y), (Canvas Host, Image Image, WriteableBitmap Bitmap)> _annotationTiles = new();

    // 주석 생성·이동·크기와 속성 변경을 정지층과 부분 갱신 타일 표시로 연결합니다.
    private bool QueueAnnotationDisplay()
    {
        try { return PrepareAndQueueAnnotationDisplay(); }
        catch (Exception ex)
        {
            HandleAnnotationDisplayFailure(ex);
            return true;
        }
    }

    // 정지층 업로드가 모두 끝난 다음 표시 상태를 게시하고 프레임 갱신을 예약합니다.
    private bool PrepareAndQueueAnnotationDisplay()
    {
        if (_session is not { } session || OriginalViewButton.IsChecked == true) return false;
        var snapshot = session.GetAnnotationInteraction();
        if (snapshot is null) return false;
        if (_annotationDisplay is not null && (!ReferenceEquals(_annotationSession, session) ||
            _annotationSnapshot is null || !session.IsAnnotationInteractionCurrent(_annotationSnapshot))) ClearAnnotationDisplay();
        if (_annotationDisplay is null)
        {
            if (_annotationUpdateTask is not null) { _annotationDisplayDirty = true; return true; }
            ClearImageMoveDisplayCache();
            ClearDrawingDisplay();
            var display = ShareXSceneRenderer.CreateAnnotationPreview(session.Core.SourceImage!, session.Core.Annotations,
                snapshot.ActiveAnnotation.Id, new SKRectI(0, 0, session.Width, session.Height), ImageMovePixelBudget);
            try
            {
                var belowBitmap = display.Below is { } below ? UploadImageMoveBitmap(below) : null;
                var aboveBitmap = display.Above is { } above ? UploadImageMoveBitmap(above) : null;
                _annotationDisplay = display;
                _annotationSnapshot = snapshot;
                _annotationSession = session;
                AnnotationBelowImage.Source = belowBitmap;
                AnnotationAboveImage.Source = aboveBitmap;
            }
            catch
            {
                display.Dispose();
                ClearAnnotationDisplay();
                throw;
            }
            AnnotationDisplayLayer.Visibility = Visibility.Visible;
            SourceImage.Visibility = Visibility.Collapsed;
            UpdateAnnotationDisplayTransform();
        }
        _annotationDisplayDirty = true;
        DrawSelectionHandles();
        if (_annotationUpdateTask is not null) return true;
        if (!_annotationRenderingSubscribed)
        {
            CompositionTarget.Rendering += AnnotationDisplay_Rendering;
            _annotationRenderingSubscribed = true;
        }
        return true;
    }

    // 한 표시 프레임에 누적 입력의 마지막 상태를 한 번만 전송합니다.
    private void AnnotationDisplay_Rendering(object? sender, object e)
    {
        try { FlushPendingAnnotationDisplay(); }
        catch (Exception ex) { HandleAnnotationDisplayFailure(ex); }
    }

    // 표시 실패는 현재 입력을 취소하고 오류를 알리며 프레임 이벤트 밖으로 예외를 보내지 않습니다.
    private void HandleAnnotationDisplayFailure(Exception error)
    {
        ClearAnnotationDisplay();
        try { CancelPointerInteraction(); }
        catch (Exception restoreError)
        {
            // 복원 렌더도 실패하면 입력과 캡처를 해제한 상태에서 두 오류를 함께 알립니다.
            _pointerActive = _isScrollPanning = false;
            EditorStatusText.Text = $"주석 미리보기와 화면 복원에 실패했습니다. {error.Message} {restoreError.Message}";
            ImageSurface.ReleasePointerCaptures();
            return;
        }
        ImageSurface.ReleasePointerCaptures();
        EditorStatusText.Text = $"주석 미리보기를 표시하지 못해 입력을 취소했습니다. {error.Message}";
    }

    // 외부 변경은 즉시 정리하고 유효한 입력의 변경 타일만 갱신한 뒤 프레임 구독을 해제합니다.
    internal void FlushPendingAnnotationDisplay()
    {
        if (_annotationRenderingSubscribed) CompositionTarget.Rendering -= AnnotationDisplay_Rendering;
        _annotationRenderingSubscribed = false;
        bool dirty = _annotationDisplayDirty;
        _annotationDisplayDirty = false;
        if (_annotationDisplay is not { } display) return;
        if (_annotationSnapshot is not { } snapshot ||
            !ReferenceEquals(_annotationSession, _session) || _session?.IsAnnotationInteractionCurrent(snapshot) != true)
        {
            ClearAnnotationDisplay();
            RenderSession();
            return;
        }
        if (!dirty) return;
        if (_annotationUpdateTask is not null) { _annotationDisplayDirty = true; return; }
        if (snapshot.ActiveAnnotation is BaseEffectAnnotation or SpotlightAnnotation)
        {
            var annotation = snapshot.ActiveAnnotation.Clone();
            _annotationUpdatingDisplay = display;
            _annotationUpdateTask = UpdateAnnotationEffectDisplayAsync(display, snapshot, annotation, _session!.Revision);
            return;
        }
        UploadAnnotationTiles(display, display.Update(snapshot.ActiveAnnotation));
    }

    // 소유된 원본으로 효과 하나만 계산하고 최신 입력과 일치하는 결과만 표시합니다.
    private async Task UpdateAnnotationEffectDisplayAsync(AnnotationPreviewState display, AnnotationInteractionSnapshot snapshot, Annotation annotation, long revision)
    {
        await Task.Yield();
        try
        {
            var tiles = await Task.Run(() => display.Update(annotation));
            if (ReferenceEquals(display, _annotationDisplay))
                foreach (var tile in tiles) _annotationUnpublishedTiles[(tile.X, tile.Y)] = tile;
            if (ReferenceEquals(display, _annotationDisplay) && ReferenceEquals(snapshot, _annotationSnapshot) &&
                _session?.IsAnnotationInteractionCurrent(snapshot) == true && _session.Revision == revision)
            {
                UploadAnnotationTiles(display, _annotationUnpublishedTiles.Values.ToArray());
                _annotationUnpublishedTiles.Clear();
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(display, _annotationDisplay))
            {
                if (ReferenceEquals(_annotationSession, _session) && _session?.IsAnnotationInteractionCurrent(snapshot) == true)
                    HandleAnnotationDisplayFailure(ex);
                else ClearAnnotationDisplay();
            }
        }
        finally
        {
            if (annotation is IDisposable disposable) disposable.Dispose();
            if (!ReferenceEquals(display, _annotationDisplay)) display.Dispose();
            _annotationUpdatingDisplay = null;
            _annotationUpdateTask = null;
            if (!_isClosed && _session is not null && (_annotationDisplayDirty || _annotationDisplay is null)) RenderSession();
            if (_annotationDeferredImageMovePoint is { } point)
            {
                _annotationDeferredImageMovePoint = null;
                if (!_isClosed && _pendingImageMove is not null) TryStartPendingImageMove(point);
            }
        }
    }

    // 변경된 작은 타일만 복사하며 정지층은 입력이 유지되는 동안 재전송하지 않습니다.
    private void UploadAnnotationTiles(AnnotationPreviewState display, IReadOnlyList<DrawingPreviewTile> tiles)
    {
        foreach (var tile in tiles)
        {
            var key = (tile.X, tile.Y);
            if (!_annotationTiles.TryGetValue(key, out var visual))
            {
                var bitmap = new WriteableBitmap(tile.Bitmap.Width, tile.Bitmap.Height);
                var image = new Image { Source = bitmap, Stretch = Stretch.Fill, IsHitTestVisible = false };
                var host = new Canvas { IsHitTestVisible = false };
                host.Children.Add(image);
                AnnotationTilesCanvas.Children.Add(host);
                visual = (host, image, bitmap);
                _annotationTiles.Add(key, visual);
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
    private void UpdateAnnotationDisplayTransform()
    {
        if (_annotationDisplay is not { } display) return;
        AnnotationDisplayLayer.Width = _session!.Width * _imageZoom;
        AnnotationDisplayLayer.Height = _session.Height * _imageZoom;
        AnnotationCoordinateLayer.Width = _session.Width;
        AnnotationCoordinateLayer.Height = _session.Height;
        AnnotationCoordinateLayer.RenderTransform = new ScaleTransform { ScaleX = _imageZoom, ScaleY = _imageZoom };
        foreach (var image in new[] { AnnotationBelowImage, AnnotationAboveImage })
        {
            if (image.Source is not WriteableBitmap bitmap) continue;
            Canvas.SetLeft(image, display.Region.Left);
            Canvas.SetTop(image, display.Region.Top);
            var scale = ReferenceEquals(bitmap, _surfaceBitmap) ? 1d : display.PixelScale;
            image.Width = bitmap.PixelWidth / scale;
            image.Height = bitmap.PixelHeight / scale;
        }
        AnnotationDisplayLayer.Clip = new RectangleGeometry { Rect = new Rect(0, 0, AnnotationDisplayLayer.Width, AnnotationDisplayLayer.Height) };
    }

    // 입력 종료와 취소 시 모든 부분 표시 자원과 프레임 구독을 함께 해제합니다.
    private void ClearAnnotationDisplay()
    {
        if (_annotationDisplay is null && !_annotationRenderingSubscribed) return;
        if (_annotationRenderingSubscribed) CompositionTarget.Rendering -= AnnotationDisplay_Rendering;
        _annotationRenderingSubscribed = _annotationDisplayDirty = false;
        AnnotationBelowImage.Source = AnnotationAboveImage.Source = null;
        AnnotationTilesCanvas.Children.Clear();
        _annotationTiles.Clear();
        _annotationUnpublishedTiles.Clear();
        AnnotationDisplayLayer.Visibility = Visibility.Collapsed;
        if (!ReferenceEquals(_annotationDisplay, _annotationUpdatingDisplay)) _annotationDisplay?.Dispose();
        _annotationDisplay = null;
        _annotationSnapshot = null;
        _annotationSession = null;
        SourceImage.Visibility = OriginalViewButton.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
    }
    // 숨겨진 검증 창에서도 프레임 이벤트 없이 최신 효과 표시까지 완료합니다.
    internal async Task FlushAnnotationDisplayAsync()
    {
        do
        {
            FlushPendingAnnotationDisplay();
            if (_annotationUpdateTask is { } pending) await pending;
        } while (_annotationDisplayDirty || _annotationUpdateTask is not null);
    }

    // 속성 입력의 수명만 연결하며 기존 개별 옵션 변경 이력은 유지합니다.
    private void AttachAnnotationOptionInput(Control input)
    {
        input.GotFocus += AnnotationOption_GotFocus;
        input.LostFocus += AnnotationOption_LostFocus;
        input.Unloaded += AnnotationOption_LostFocus;
        input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(AnnotationOption_PointerPressed), true);
        input.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(AnnotationOption_PointerFinished), true);
        input.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(AnnotationOption_PointerFinished), true);
        input.PreviewKeyDown += AnnotationOption_PreviewKeyDown;
    }

    // 속성 포커스 진입은 현재 선택 주석의 정지층을 재사용할 범위를 시작합니다.
    private void AnnotationOption_GotFocus(object sender, RoutedEventArgs e) => BeginAnnotationOptionInput((Control)sender);

    // 드래그가 포커스를 바꾸지 않아도 변경 전에 표시 범위를 시작합니다.
    private void AnnotationOption_PointerPressed(object sender, PointerRoutedEventArgs e) => BeginAnnotationOptionInput((Control)sender);

    // 숫자 드래그와 취소가 끝나면 마지막 유효값을 원본 해상도로 표시합니다.
    private void AnnotationOption_PointerFinished(object sender, PointerRoutedEventArgs e) => EndAnnotationOptionInput(sender);

    // 포커스 이탈과 입력기 제거는 보관한 표시 자원을 해제합니다.
    private void AnnotationOption_LostFocus(object sender, RoutedEventArgs e) => EndAnnotationOptionInput(sender);

    // 속성 입력 확정은 엔진 값을 바꾸지 않고 부분 표시 수명만 종료합니다.
    private void AnnotationOption_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
        var session = _session;
        var snapshot = session?.GetAnnotationInteraction();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(session, _session) && snapshot is { IsPointerInteraction: false } && session!.IsAnnotationInteractionCurrent(snapshot))
                EndAnnotationOptionInput(sender);
        });
    }

    // 텍스트 내용을 확정해 선택을 유지하고 늦은 종료 이벤트를 구분할 속성 입력 소유자를 기록합니다.
    private void BeginAnnotationOptionInput(Control input)
    {
        if (!_synchronizingSelection) CompleteInlineTextForPropertyInput();
        if (_synchronizingSelection || _inlineTextSession is not null || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible) return;
        BeginAnnotationOptionDisplay();
        if (_session?.GetAnnotationInteraction() is { IsPointerInteraction: false }) _annotationOptionOwner = input;
    }

    // 포커스와 언로드 종료는 현재 속성 입력기가 소유한 범위에만 적용합니다.
    private void EndAnnotationOptionInput(object input)
    {
        if (ReferenceEquals(input, _annotationOptionOwner)) EndAnnotationOptionDisplay();
    }

    // 인라인 텍스트 편집과 효과 패널을 제외한 주석 속성 입력만 시작합니다.
    private void BeginAnnotationOptionDisplay()
    {
        if (_synchronizingSelection || _inlineTextSession is not null || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible) return;
        _session?.BeginAnnotationOptionInteraction();
    }

    // 적용한 옵션값과 이력을 유지하면서 최종 표시를 요청합니다.
    private void EndAnnotationOptionDisplay()
    {
        if (_session?.GetAnnotationInteraction() is { IsPointerInteraction: true }) return;
        _annotationOptionOwner = null;
        _session?.EndAnnotationOptionInteraction();
        if (_annotationSnapshot is not { IsPointerInteraction: true }) ClearAnnotationDisplay();
    }
}
