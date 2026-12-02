using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private ScreenshotHistoryItem? _dropItem;
    private ShareXEditorSession? _dropSession;
    private Guid? _dropMovingId;
    private ImageAnnotation? _pendingImageMove;
    private long _pendingImageMoveRevision;
    private int _dropPresentationVersion;
    private long _dropRevision;
    private int _dropLoadVersion;
    private SKPoint _dropHotSpot, _dropPosition;
    private double _dropWidth, _dropHeight, _dropRotation;
    private bool _dropActive, _dropInside;
    private string _dropPreviousStatus = "";
    private Point _dropViewportPoint, _capturePressPoint;
    private FrameworkElement? _captureDragOwner;
    private RecentCaptureEntry? _capturePressEntry;
    private uint _captureDragPointer;
    private VirtualKeyModifiers _capturePressModifiers;
    private int _captureSelectionAnchor = -1;
    private DispatcherTimer? _dropScrollTimer;
    private readonly Image _dropGhost = new() { Opacity = .55, Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Border _dropOutline = new() { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248)), IsHitTestVisible = false };

    // 누른 순간의 조합키를 보관하고 확정 이미지의 잡은 위치를 드래그에 전달합니다.
    private void CaptureItem_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.DataContext is not RecentCaptureEntry entry || !e.GetCurrentPoint(owner).Properties.IsLeftButtonPressed) return;
        if (_dropActive || _captureDragOwner is not null || _historyNativeDragActive || _isOutputActionInProgress) return;
        _capturePressEntry = entry;
        _capturePressModifiers = e.KeyModifiers;
        _capturePressPoint = e.GetCurrentPoint(EditorScrollViewer).Position;
        _captureDragPointer = e.Pointer.PointerId;
        _captureDragOwner = owner;
        if (!owner.CapturePointer(e.Pointer)) { _captureDragOwner = null; _capturePressEntry = null; return; }
        var thumbnail = FindCaptureThumbnail(owner);
        using var sourceData = SKData.CreateCopy(entry.Item.DisplayPngBytes);
        using var bitmap = SKCodec.Create(sourceData);
        if (bitmap is not null && thumbnail is not null)
        {
            var point = e.GetCurrentPoint(thumbnail).Position;
            var scale = Math.Min(thumbnail.ActualWidth / bitmap.Info.Width, thumbnail.ActualHeight / bitmap.Info.Height);
            _dropHotSpot = scale > 0 ? new SKPoint((float)Math.Clamp((point.X - (thumbnail.ActualWidth - bitmap.Info.Width * scale) / 2) / scale, 0, bitmap.Info.Width), (float)Math.Clamp((point.Y - (thumbnail.ActualHeight - bitmap.Info.Height * scale) / 2) / scale, 0, bitmap.Info.Height)) : new SKPoint(bitmap.Info.Width / 2f, bitmap.Info.Height / 2f);
        }
        e.Handled = true;
    }

    // 템플릿 내부의 축소 이미지를 찾아 실제 표시 영역을 계산합니다.
    private static Image? FindCaptureThumbnail(DependencyObject root)
    {
        if (root is Image image) return image;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindCaptureThumbnail(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    // 이동 임계값을 넘은 목록 입력은 선택 묶음을 유지한 운영체제 드래그로 전환합니다.
    private async void CaptureItem_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_captureDragOwner is null || e.Pointer.PointerId != _captureDragPointer || _capturePressEntry is null) return;
        var point = e.GetCurrentPoint(EditorScrollViewer).Position;
        e.Handled = true;
        if (Math.Abs(point.X - _capturePressPoint.X) + Math.Abs(point.Y - _capturePressPoint.Y) >= 6)
            await StartCaptureNativeDragAsync(_captureDragOwner, e, _capturePressEntry);
    }

    // 클릭은 확장 선택 규칙대로 처리하고 드래그는 놓은 위치에서만 확정합니다.
    private void CaptureItem_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_captureDragOwner is null || e.Pointer.PointerId != _captureDragPointer) return;
        var entry = _capturePressEntry;
        if (_dropActive) { UpdateImageDrop(e.GetCurrentPoint(EditorScrollViewer).Position); CompleteImageDrop(); }
        else if (entry is not null && Math.Abs(e.GetCurrentPoint(EditorScrollViewer).Position.X - _capturePressPoint.X) + Math.Abs(e.GetCurrentPoint(EditorScrollViewer).Position.Y - _capturePressPoint.Y) < 6)
            SelectCaptureClick(entry, _capturePressModifiers);
        CancelImageDrop();
        e.Handled = true;
    }

    // 누른 순간의 조합키로 선택하여 마우스보다 키를 먼저 떼어도 복수 선택을 유지합니다.
    private void SelectCaptureClick(RecentCaptureEntry entry, VirtualKeyModifiers modifiers)
    {
        ApplyCaptureSelection(entry, modifiers.HasFlag(VirtualKeyModifiers.Control), modifiers.HasFlag(VirtualKeyModifiers.Shift));
    }

    // 선택 조합을 한 번에 반영하여 Ctrl·Shift 입력 중 편집 대상이 반복해서 바뀌지 않게 합니다.
    private void ApplyCaptureSelection(RecentCaptureEntry entry, bool control, bool shift)
    {
        var index = _recentCaptures.IndexOf(entry);
        if (_isClosed || index < 0 || _historyNativeDragActive || _isOutputActionInProgress) return;
        _isHistorySelectionInternal = true;
        try
        {
        if (shift && _captureSelectionAnchor >= 0)
        {
            if (!control) RecentCaptureListView.SelectedItems.Clear();
            for (var i = Math.Min(index, _captureSelectionAnchor); i <= Math.Max(index, _captureSelectionAnchor) && i < _recentCaptures.Count; i++)
                if (!RecentCaptureListView.SelectedItems.Contains(_recentCaptures[i])) RecentCaptureListView.SelectedItems.Add(_recentCaptures[i]);
        }
        else if (control)
        {
            if (RecentCaptureListView.SelectedItems.Contains(entry)) RecentCaptureListView.SelectedItems.Remove(entry);
            else RecentCaptureListView.SelectedItems.Add(entry);
            _captureSelectionAnchor = index;
        }
        else
        {
            RecentCaptureListView.SelectedItems.Clear();
            RecentCaptureListView.SelectedItems.Add(entry);
            _captureSelectionAnchor = index;
        }
        }
        finally { _isHistorySelectionInternal = false; }
        UpdateHistorySelectionActions();
        if (!control && !shift && RecentCaptureListView.SelectedItems.Count == 1 && RecentCaptureListView.SelectedItem is RecentCaptureEntry selected && selected.Item.Id != _sourceItem?.Id)
            RecentCaptureListView_SelectionChanged(RecentCaptureListView, null!);
        RecentCaptureListView.Focus(FocusState.Programmatic);
    }

    // 취소 또는 포인터 캡처 상실 시 미확정 복사를 폐기합니다.
    private void CaptureItem_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _captureDragOwner)) CancelImageDrop();
    }

    // 픽셀 변형 완료 후에만 새 사진을 배치하고 텍스트를 별도 이력으로 먼저 확정합니다.
    private bool BeginImageDrop(ScreenshotHistoryItem item, SKPoint hotSpot)
    {
        if (_pixelTransform is not null) { EditorStatusText.Text = "픽셀 변형을 Enter로 확정하거나 Esc로 취소한 뒤 사진을 배치하세요."; return false; }
        if (_dropActive || _pointerActive || _isScrollPanning || _canvasResizeSession is not null || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible || OriginalViewButton.IsChecked == true || _isSwitchingHistoryItem || _isClosed || !_recentCaptures.Any(entry => entry.Item.Id == item.Id)) { EditorStatusText.Text = "진행 중인 편집을 마친 뒤 이미지를 배치해 주세요."; return false; }
        if (_hasSourceItem && _session is null) return false;
        using var sourceData = SKData.CreateCopy(item.DisplayPngBytes);
        using var bitmap = SKCodec.Create(sourceData);
        if (bitmap is null || bitmap.Info.Width > 32768 || bitmap.Info.Height > 32768 || (long)bitmap.Info.Width * bitmap.Info.Height > 64_000_000) { EditorStatusText.Text = "배치할 이미지가 올바르지 않거나 지원 크기를 초과합니다."; return false; }
        CompleteInlineTextEdit();
        CancelPixelSelection();
        _dropItem = item;
        _dropHotSpot = hotSpot;
        _dropWidth = bitmap.Info.Width; _dropHeight = bitmap.Info.Height; _dropRotation = 0;
        _dropGhost.Source = _recentCaptures.First(entry => entry.Item.Id == item.Id).Thumbnail;
        StartImageDropPresentation();
        _ = LoadCaptureGhostAsync(item, _dropPresentationVersion);
        return true;
    }

    // 확정 PNG로 미리보기를 교체하고 취소된 비동기 결과는 폐기합니다.
    private async Task LoadCaptureGhostAsync(ScreenshotHistoryItem item, int version)
    {
        try
        {
            var image = await CreateBitmapImageAsync(item.DisplayPngBytes);
            if (_dropActive && version == _dropPresentationVersion && ReferenceEquals(_dropItem, item)) _dropGhost.Source = image;
        }
        catch (Exception ex)
        {
            if (_dropActive && version == _dropPresentationVersion && ReferenceEquals(_dropItem, item)) { CancelImageDrop(); EditorStatusText.Text = $"이미지 미리보기를 준비하지 못했습니다. {ex.Message}"; }
        }
    }
    // 실제 문서를 바꾸지 않고 정렬 대상·작업 여백·미리보기 타이머를 준비합니다.
    private void StartImageDropPresentation()
    {
        _dropSession = _session; _dropRevision = _session?.Revision ?? 0; _dropLoadVersion = _imageLoadVersion;
        _dropPreviousStatus = EditorStatusText.Text;
        _dropActive = true;
        _dropPresentationVersion++;
        var origin = ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point());
        ImageSurface.Margin = new Thickness(512);
        EditorScrollViewer.UpdateLayout();
        PreserveDropOrigin(origin);
        if (_dropMovingId is not null) AttachImageMoveDisplay();
        else ImageDropOverlay.Children.Add(_dropGhost);
        ImageDropOverlay.Children.Add(_dropOutline);
        BeginImageSnap();
        _dropScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _dropScrollTimer.Tick += ImageDropScroll_Tick;
        _dropScrollTimer.Start();
    }

    // 화면 좌표를 정렬한 뒤 확정과 같은 이미지 바운드로 맞춤 예정 영역을 표시합니다.
    private void UpdateImageDrop(Point viewportPoint)
    {
        if (!_dropActive) return;
        if (!IsImageDropValid()) { CancelImageDrop(); return; }
        ImageDropOverlay.Clip = new RectangleGeometry { Rect = new Rect(0, 0, EditorScrollViewer.ActualWidth, EditorScrollViewer.ActualHeight) };
        _dropViewportPoint = viewportPoint;
        _dropInside = viewportPoint.X >= 0 && viewportPoint.Y >= 0 && viewportPoint.X < EditorScrollViewer.ActualWidth && viewportPoint.Y < EditorScrollViewer.ActualHeight;
        _dropGhost.Visibility = _dropOutline.Visibility = _dropInside ? Visibility.Visible : Visibility.Collapsed;
        if (_dropMovingId is not null) _moveMovingImage.Visibility = _dropInside ? Visibility.Visible : Visibility.Collapsed;
        if (!_dropInside) { HideImageSnapGuides(); return; }
        var local = EditorScrollViewer.TransformToVisual(ImageSurface).TransformPoint(viewportPoint);
        var x = local.X / _imageZoom - _dropHotSpot.X; var y = local.Y / _imageZoom - _dropHotSpot.Y;
        _dropPosition = _dropMovingId is null ? new SKPoint((float)Math.Round(x), (float)Math.Round(y)) : new SKPoint((float)x, (float)y);
        var allowX = true; var allowY = true;
        if (_dropMovingId != null && (GetAsyncKeyState(0x10) & KeyStatePressed) != 0)
        {
            var delta = _dropPosition - _modifierMoveOrigin;
            allowX = Math.Abs(delta.X) >= Math.Abs(delta.Y); allowY = !allowX;
            _dropPosition = _modifierMoveOrigin + (allowX ? new SKPoint(delta.X, 0) : new SKPoint(0, delta.Y));
        }
        var origin = ImageSurface.TransformToVisual(ImageDropOverlay).TransformPoint(new Point());
        var angle = _dropRotation * Math.PI / 180;
        var rotatedWidth = Math.Abs(_dropWidth * Math.Cos(angle)) + Math.Abs(_dropHeight * Math.Sin(angle));
        var rotatedHeight = Math.Abs(_dropWidth * Math.Sin(angle)) + Math.Abs(_dropHeight * Math.Cos(angle));
        var imageBounds = new SKRect((float)(_dropPosition.X + (_dropWidth - rotatedWidth) / 2),
            (float)(_dropPosition.Y + (_dropHeight - rotatedHeight) / 2),
            (float)(_dropPosition.X + (_dropWidth + rotatedWidth) / 2),
            (float)(_dropPosition.Y + (_dropHeight + rotatedHeight) / 2));
        imageBounds = SnapImageDrop(imageBounds, origin, allowX, allowY, (GetAsyncKeyState(VirtualKeyControl) & KeyStatePressed) != 0);
        var canvasBounds = _session?.GetImageCompositionBounds(imageBounds, _dropMovingId) ??
            new SKRect((float)Math.Min(0, Math.Floor(imageBounds.Left)), (float)Math.Min(0, Math.Floor(imageBounds.Top)),
                (float)Math.Ceiling(imageBounds.Right), (float)Math.Ceiling(imageBounds.Bottom));
        var left = canvasBounds.Left; var top = canvasBounds.Top;
        var right = canvasBounds.Right; var bottom = canvasBounds.Bottom;
        _dropGhost.RenderTransformOrigin = new Point(.5, .5);
        _dropGhost.RenderTransform = new RotateTransform { Angle = _dropRotation };
        Canvas.SetLeft(_dropGhost, origin.X + _dropPosition.X * _imageZoom); Canvas.SetTop(_dropGhost, origin.Y + _dropPosition.Y * _imageZoom);
        _dropGhost.Width = _dropWidth * _imageZoom; _dropGhost.Height = _dropHeight * _imageZoom;
        if (_dropMovingId is not null) UpdateImageMoveDisplay(origin);
        Canvas.SetLeft(_dropOutline, origin.X + left * _imageZoom); Canvas.SetTop(_dropOutline, origin.Y + top * _imageZoom);
        _dropOutline.Width = (right - left) * _imageZoom; _dropOutline.Height = (bottom - top) * _imageZoom;
        EditorStatusText.Text = $"{right - left} × {bottom - top} px · 놓으면 배치, Ctrl로 스냅 해제, Esc로 취소";
    }

    // 기록·세션·이력 변경과 원본 보기·효과 진입 뒤에는 이전 드래그를 적용하지 않습니다.
    private bool IsImageDropValid() => !_isClosed && !_isEffectApplying && OriginalViewButton.IsChecked != true && EditorEffectPanel.Visibility != Visibility.Visible && ReferenceEquals(_dropSession, _session) && (_session?.Revision ?? 0) == _dropRevision && _imageLoadVersion == _dropLoadVersion && (_dropItem is null || _recentCaptures.Any(entry => entry.Item.Id == _dropItem.Id));

    // 경계에 머물면 네 방향으로 자동 스크롤하고 필요한 임시 여백을 늘립니다.
    private void ImageDropScroll_Tick(object? sender, object e)
    {
        if (!_dropActive) return;
        if (!IsImageDropValid()) { CancelImageDrop(); return; }
        if (!_dropInside) return;
        var dx = _dropViewportPoint.X < 36 ? -18 : _dropViewportPoint.X > EditorScrollViewer.ActualWidth - 36 ? 18 : 0;
        var dy = _dropViewportPoint.Y < 36 ? -18 : _dropViewportPoint.Y > EditorScrollViewer.ActualHeight - 36 ? 18 : 0;
        if (dx == 0 && dy == 0) { UpdateImageDrop(_dropViewportPoint); return; }
        var margin = ImageSurface.Margin;
        var origin = ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point());
        ImageSurface.Margin = new Thickness(margin.Left + (dx < 0 && EditorScrollViewer.HorizontalOffset < 24 ? 256 : 0), margin.Top + (dy < 0 && EditorScrollViewer.VerticalOffset < 24 ? 256 : 0), margin.Right + (dx > 0 && EditorScrollViewer.HorizontalOffset > EditorScrollViewer.ScrollableWidth - 24 ? 256 : 0), margin.Bottom + (dy > 0 && EditorScrollViewer.VerticalOffset > EditorScrollViewer.ScrollableHeight - 24 ? 256 : 0));
        EditorScrollViewer.UpdateLayout();
        PreserveDropOrigin(origin);
        EditorScrollViewer.ChangeView(EditorScrollViewer.HorizontalOffset + dx, EditorScrollViewer.VerticalOffset + dy, null, true);
        UpdateImageDrop(_dropViewportPoint);
    }

    // 여백이나 원점 변경 후 같은 이미지 지점의 화면 위치를 유지합니다.
    private void PreserveDropOrigin(Point previousOrigin)
    {
        var current = ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point());
        EditorScrollViewer.ChangeView(EditorScrollViewer.HorizontalOffset + current.X - previousOrigin.X, EditorScrollViewer.VerticalOffset + current.Y - previousOrigin.Y, null, true);
    }

    // 유효한 놓기만 엔진의 단일 삽입 또는 이동 이력으로 확정합니다.
    private void CompleteImageDrop()
    {
        if (!_dropActive || !_dropInside || !IsImageDropValid()) { CancelImageDrop(); return; }
        var item = _dropItem; var moving = _dropMovingId; var position = _dropPosition; var session = _session;
        var origin = ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point());
        CancelImageDrop();
        try
        {
            if (session is null && item is not null) { SetSourceItem(item); return; }
            if (session is null) return;
            var contentVersion = session.ContentVersion;
            var offset = moving is { } id ? session.MoveImage(id, position) : session.InsertImage(item!.DisplayPngBytes, position);
            if (moving == _moveDisplayImageId && ReferenceEquals(session, _moveDisplaySession) &&
                _moveDisplayContentVersion == contentVersion && offset == SKPoint.Empty &&
                session.Width == _moveDisplayRegion.Width && session.Height == _moveDisplayRegion.Height)
                _moveDisplayContentVersion = session.ContentVersion;
            var selectedImage = session.Core.SelectedAnnotation;
            SelectEditorUiTool("Select");
            session.Core.Select(selectedImage);
            RenderSession();
            EditorScrollViewer.UpdateLayout();
            PreserveDropOrigin(new Point(origin.X - offset.X * _imageZoom, origin.Y - offset.Y * _imageZoom));
        }
        catch (Exception ex) { EditorStatusText.Text = $"이미지를 배치하지 못했습니다. {ex.Message}"; }
    }

    // 모든 종료 경로에서 정렬선·여백·미리보기·캡처를 제거하며 문서는 건드리지 않습니다.
    private void CancelImageDrop()
    {
        var active = _dropActive;
        var origin = active ? ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point()) : new Point();
        _dropPresentationVersion++;
        _pendingImageMove = null;
        _annotationDeferredImageMovePoint = null;
        _dropActive = _dropInside = false; _dropItem = null; _dropSession = null; _dropMovingId = null;
        _imageSnapTargets = [];
        HideImageSnapGuides();
        DetachImageMoveDisplay();
        _dropScrollTimer?.Stop();
        if (_dropScrollTimer is not null) _dropScrollTimer.Tick -= ImageDropScroll_Tick;
        _dropScrollTimer = null;
        ImageDropOverlay.Children.Clear(); _dropGhost.Source = null;
        if (active) EditorStatusText.Text = _dropPreviousStatus;
        if (active) { ImageSurface.Margin = new Thickness(0); EditorScrollViewer.UpdateLayout(); PreserveDropOrigin(origin); }
        var owner = _captureDragOwner; _captureDragOwner = null; _capturePressEntry = null;
        owner?.ReleasePointerCaptures();
    }

    // 이미지 본문은 같은 선택 판정을 사용하고 임계값 전에는 문서와 표시 자원을 바꾸지 않습니다.
    private bool TryBeginImageMove(PointerRoutedEventArgs e, SKPoint point)
    {
        if (!TryPrepareImageMoveAt(point)) return false;
        _captureDragOwner = ImageSurface;
        _captureDragPointer = e.Pointer.PointerId;
        if (!ImageSurface.CapturePointer(e.Pointer)) { CancelImageDrop(); return true; }
        return true;
    }

    // 실제 선택 판정과 누른 원본 좌표를 보관하여 입력 캡처와 독립적으로 이동 후보를 준비합니다.
    private bool TryPrepareImageMoveAt(SKPoint point)
    {
        if (_session?.ToolId != "Select" || _dropActive || _captureDragOwner is not null ||
            _session.Core.GetImageMoveTarget(point) is not { } annotation) return false;
        _session.Core.Select(annotation);
        _pendingImageMove = annotation;
        _pendingImageMoveRevision = _session.Revision;
        _capturePressPoint = ImageSurface.TransformToVisual(EditorScrollViewer).TransformPoint(new Point(point.X * _imageZoom, point.Y * _imageZoom));
        var bounds = annotation.GetBounds();
        _dropHotSpot = new SKPoint(point.X - bounds.Left, point.Y - bounds.Top);
        DrawSelectionHandles();
        return true;
    }

    // 클릭 임계값을 넘긴 이미지 입력만 실제 이동 미리보기로 전환합니다.
    private bool TryUpdatePendingImageMove(PointerRoutedEventArgs e)
    {
        if (_pendingImageMove is null) return false;
        if (e.Pointer.PointerId != _captureDragPointer) return true;
        return TryStartPendingImageMove(e.GetCurrentPoint(EditorScrollViewer).Position);
    }

    // 뷰포트 이동 임계값과 세션 유효성을 검사한 뒤 준비한 이미지 이동을 시작합니다.
    private bool TryStartPendingImageMove(Point point)
    {
        if (_pendingImageMove is not { } annotation) return false;
        if (_session is null || _session.Revision != _pendingImageMoveRevision || _isClosed)
        {
            CancelImageDrop();
            return true;
        }
        if (Math.Abs(point.X - _capturePressPoint.X) + Math.Abs(point.Y - _capturePressPoint.Y) < 6) return true;
        if (_annotationUpdateTask is not null)
        {
            ClearAnnotationDisplay();
            _annotationDeferredImageMovePoint = point;
            return true;
        }
        _pendingImageMove = null;
        try
        {
            if (!BeginImageMove(annotation.Id, _dropHotSpot)) CancelImageDrop();
            else UpdateImageDrop(point);
        }
        catch (Exception ex)
        {
            CancelImageDrop();
            EditorStatusText.Text = $"이미지 미리보기를 준비하지 못했습니다. {ex.Message}";
        }
        return true;
    }

    // 표시 준비를 기다리다 놓은 이동도 마지막 좌표를 기존 단일 이력 경로로 확정합니다.
    private bool TryCompleteDeferredImageMove(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _captureDragPointer) return false;
        return CompleteDeferredImageMove(e.GetCurrentPoint(EditorScrollViewer).Position);
    }

    // 실제 포인터 없이도 대기 중인 이동의 마지막 위치와 단일 확정을 검증할 수 있게 분리합니다.
    private bool CompleteDeferredImageMove(Point viewportPoint)
    {
        if (_annotationDeferredImageMovePoint is null || _pendingImageMove is not { } annotation) return false;
        _annotationDeferredImageMovePoint = null;
        if (_session is null || _session.Revision != _pendingImageMoveRevision) { CancelImageDrop(); return true; }
        _pendingImageMove = null;
        try
        {
            if (!BeginImageMovePresentation(annotation.Id, _dropHotSpot, prepareDisplay: false)) { CancelImageDrop(); return true; }
            UpdateImageDrop(viewportPoint);
            CompleteImageDrop();
        }
        catch (Exception ex)
        {
            CancelImageDrop();
            EditorStatusText.Text = $"이미지를 이동하지 못했습니다. {ex.Message}";
        }
        return true;
    }

    // 기존 이미지 이동 진입점은 준비된 세 층 표시를 그대로 사용합니다.
    private bool BeginImageMove(Guid annotationId, SKPoint hotSpot) => BeginImageMovePresentation(annotationId, hotSpot, true);

    // 선택 이미지를 준비하며 이미 놓은 이동은 표시 할당 없이 같은 확정 경로를 사용합니다.
    private bool BeginImageMovePresentation(Guid annotationId, SKPoint hotSpot, bool prepareDisplay)
    {
        if (_dropActive || _pointerActive || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible || OriginalViewButton.IsChecked == true || _session?.Core.SelectedAnnotation is not ImageAnnotation annotation || annotation.Id != annotationId || annotation.ImageBitmap is null) return false;
        if (prepareDisplay) PrepareImageMoveDisplay(annotation);
        var bounds = annotation.GetBounds();
        _dropHotSpot = hotSpot;
        _modifierMoveOrigin = new SKPoint(bounds.Left, bounds.Top);
        _dropWidth = bounds.Width; _dropHeight = bounds.Height; _dropMovingId = annotation.Id; _dropRotation = annotation.RotationAngle;
        StartImageDropPresentation();
        return true;
    }
}
