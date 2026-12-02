using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using SkiaSharp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private ShareXEditorSession? _session;
    private WriteableBitmap? _surfaceBitmap;
    private long _presentedContentVersion = -1;
    private BitmapImage? _originalImage;
    private bool _pointerActive;
    private int _dimensionOptionWidth, _dimensionOptionHeight;
    private long _committedHistoryContentVersion;

    // 기록을 바꿀 때 최신 확정 결과를 조회하고 이전 세션 대신 새 편집 세션을 준비합니다.
    private void SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)
    {
        sourceItem = AppServices.History.Items.FirstOrDefault(item => item.Id == sourceItem.Id) ?? sourceItem;
        DisposeSession();
        _sourceItem = sourceItem;
        _hasSourceItem = true;
        _imageZoom = 1;
        ClearImagePresentation();
        ResetEditorUiImageState();
        UpdateOutputActionButtons();
        if (restoreHistorySelection) RestoreHistorySelection(sourceItem.Id);
        QueueLoadSourceImage(sourceItem);
    }

    // 닫힘 또는 기록 교체 시 픽셀 선택·색상 추출·입력·효과 계산을 함께 취소합니다.
    private void DisposeSession()
    {
        CancelPixelSelection();
        InvalidateColorEditors();
        CancelImageDrop();
        CancelCanvasResize();
        CancelInlineTextEdit();
        CancelEffectPreview();
        ClearDrawingDisplay();
        ClearAnnotationDisplay();
        _annotationOptionOwner = null;
        _pointerActive = false;
        if (_session is not null) { _session.Changed -= SessionChanged; _session.Dispose(); _session = null; }
        _surfaceBitmap = null;
        ClearImageMoveDisplayCache();
        _presentedContentVersion = -1;
        _dimensionOptionWidth = _dimensionOptionHeight = 0;
        _displayedSelection = null;
        _displayedSelectionRevision = -1;
    }

    // 빈 기록 화면에서 원본과 렌더 결과 참조를 해제합니다.
    private void ClearCurrentSourceItem()
    {
        DisposeSession();
        _imageLoadVersion++;
        _hasSourceItem = false;
        _sourceItem = null;
        ClearImagePresentation();
        ResetEditorUiImageState();
        UpdateOutputActionButtons();
    }

    // 로딩 중 이전 기록이 남지 않도록 화면과 표시 크기를 즉시 비웁니다.
    private void ClearImagePresentation()
    {
        _sourcePixelWidth = _sourcePixelHeight = 0;
        _originalImage = null;
        SourceImage.Source = OriginalPreviewImage.Source = null;
        SelectionHandlesCanvas.Children.Clear();
        ImageSurface.Width = ImageSurface.Height = 0;
        EmptyCanvasPlaceholder.Visibility = Visibility.Visible;
        ToolSelectionPanel.IsEnabled = ToolPropertiesPanel.IsEnabled = false;
    }

    // 확정 결과와 빈 작업의 원본 구분을 복원하고 원본 보기는 캡처 원본으로 유지합니다.
    private async Task LoadSourceImageAsync(ScreenshotHistoryItem item, int loadVersion)
    {
        try
        {
            var image = await CreateBitmapImageAsync(item.PngBytes);
            if (_isClosed || loadVersion != _imageLoadVersion || _sourceItem?.Id != item.Id) return;
            _originalImage = image;
            _session = new ShareXEditorSession(item.PngBytes, item.EditedPngBytes, item.OriginalIsEmptyCanvas);
            _session.EnableAnnotationPreview();
            _session.SelectTool(_selectedUiToolId);
            foreach (var option in _uiPropertyValues) _session.SetOption(option.Key, option.Value);
            ApplyCommonOptions();
            _committedHistoryContentVersion = _session.ContentVersion;
            _session.Changed += SessionChanged;
            ToolSelectionPanel.IsEnabled = ToolPropertiesPanel.IsEnabled = true;
            EmptyCanvasPlaceholder.Visibility = Visibility.Collapsed;
            RenderSession();
            ApplyInitialFitZoom();
            UpdateOutputActionButtons();
        }
        catch (Exception ex)
        {
            if (_isClosed || loadVersion != _imageLoadVersion || _sourceItem?.Id != item.Id) return;
            DisposeSession();
            ClearImagePresentation();
            UpdateOutputActionButtons();
            EditorStatusText.Text = $"이미지를 열 수 없습니다. {ex.Message}";
        }
    }

    // 확정 이력과 아직 확정하지 않은 픽셀 변형·입력으로 미저장 여부를 판단합니다.
    private bool HasPendingEdit() => _session?.HasChanges == true || _session?.PendingRegion is not null || _pointerActive || _inlineTextSession is not null || _pixelTransform is not null;

    private bool _sessionRenderQueued;
    private Guid? _displayedSelection;
    private long _displayedSelectionRevision = -1;
    private bool _synchronizingSelection;

    // 엔진 변경을 UI 큐에서 합쳐 처리하여 백그라운드 계산도 안전하게 표시합니다.
    private void SessionChanged()
    {
        if (_isClosed || _sessionRenderQueued) return;
        _sessionRenderQueued = true;
        var session = _session;
        DispatcherQueue.TryEnqueue(() =>
        {
            _sessionRenderQueued = false;
            if (_isClosed || !ReferenceEquals(session, _session)) return;
            RenderSession();
            UpdateEditorUiImageState();
            SynchronizeSelectedAnnotation();
            if (EditorEffectPanel.Visibility == Visibility.Visible && !_isEffectApplying) _ = UpdateEffectPreviewAsync();
        });
    }

    // 색상 추출 중 입력기를 유지하고 선택 주석 변경 시 실제 속성값을 동기화합니다.
    private void SynchronizeSelectedAnnotation()
    {
        if (_eyedropperApply is not null) return;
        var selected = _session?.Core.SelectedAnnotation;
        if (_pointerActive || _inlineTextSession is not null || IsUiPropertyInput(FocusManager.GetFocusedElement(IntegratedResultRoot.XamlRoot))) return;
        if (selected?.Id == _displayedSelection && _session?.Revision == _displayedSelectionRevision) return;
        _displayedSelectionRevision = _session?.Revision ?? -1;
        _displayedSelection = selected?.Id;
        if (selected is null || _session is null)
        {
            if (_session?.ToolId == "Select") UpdateEditorUiProperties(ImageEditorUiCatalog.FindTool("Select")!);
            return;
        }
        _session.SyncSelectionOptions();
        var id = _session.GetSelectedToolId();
        if (id is null || ImageEditorUiCatalog.FindTool(id) is not { } definition) return;
        _synchronizingSelection = true;
        try
        {
            foreach (var key in _uiPropertyValues.Keys.Where(key => key.StartsWith(id + ".", StringComparison.Ordinal)).ToArray())
                if (_session.GetOption(key) is { } value) _uiPropertyValues[key] = value;
            _propertyToolId = id;
            _currentColor = selected.StrokeColor;
            SetSelectedComboValue(ColorSelector, selected.StrokeColor, true);
            ThicknessNumberBox.Value = selected.StrokeWidth;
            if (_session.GetOption("fontSize") is double fontSize) TextSizeNumberBox.Value = fontSize;
            UpdateEditorUiProperties(definition);
        }
        finally { _synchronizingSelection = false; }
    }

    // 선택 주석의 기존 값을 손실하지 않도록 공통 선택기에 없는 값도 표시합니다.
    private void SetSelectedComboValue(ComboBox combo, string value, bool useTag = false)
    {
        var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(Convert.ToString(useTag ? item.Tag : item.Content), value, StringComparison.OrdinalIgnoreCase));
        if (item is null) { item = new ComboBoxItem { Content = value, Tag = value }; combo.Items.Add(item); }
        combo.SelectedItem = item;
    }

    // 픽셀 변형은 분리된 표시를 유지하고 확정 내용이 바뀔 때만 전체 이미지를 합성합니다.
    private void RenderSession()
    {
        if (_session is null || _isClosed) return;
        if (_pixelTransform is not null) { UpdatePixelTransformDisplay(); return; }
        if (QueueDrawingDisplay()) return;
        if (QueueAnnotationDisplay()) return;
        ClearDrawingDisplay();
        ClearAnnotationDisplay();
        InvalidateChangedImageMoveDisplay();
        RefreshDimensionOptions();
        if (OriginalViewButton.IsChecked == true) return;
        if (_presentedContentVersion != _session.ContentVersion)
        {
            using var bitmap = _session.Render();
            PresentBitmap(bitmap);
            _presentedContentVersion = _session.ContentVersion;
        }
        if (_sourcePixelWidth != _session.Width || _sourcePixelHeight != _session.Height)
        {
            _sourcePixelWidth = _session.Width;
            _sourcePixelHeight = _session.Height;
            ApplyImageSurfaceZoom(_imageZoom);
        }
        DrawSelectionHandles();
    }

    // 확정된 세션 치수가 바뀌면 이전 크기 입력을 비우고 현재 치수를 기본값으로 표시합니다.
    private void RefreshDimensionOptions()
    {
        if (_session is not { } session || (_dimensionOptionWidth == session.Width && _dimensionOptionHeight == session.Height)) return;
        _dimensionOptionWidth = session.Width;
        _dimensionOptionHeight = session.Height;
        foreach (var key in new[] { "Resize.width", "Resize.height", "CanvasSize.width", "CanvasSize.height" }) _uiPropertyValues.Remove(key);
        if (_propertyToolId is "Resize" or "CanvasSize") UpdateEditorUiProperties(ImageEditorUiCatalog.FindTool(_propertyToolId)!);
    }

    // 픽셀 선택 경계 또는 일반 객체의 손잡이를 현재 배율에 맞춰 표시합니다.
    private void DrawSelectionHandles()
    {
        SelectionHandlesCanvas.Children.Clear();
        if (OriginalViewButton.IsChecked == true || _session is null || _dropMovingId is not null) return;
        if (DrawPixelSelection()) return;
        if (_session.PreviewSelectionRegion is { Width: > 0, Height: > 0 } region)
        {
            var outline = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = region.Width * _imageZoom, Height = region.Height * _imageZoom, Stroke = CreateBrush("#38BDF8"), StrokeThickness = 2 };
            Canvas.SetLeft(outline, region.Left * _imageZoom);
            Canvas.SetTop(outline, region.Top * _imageZoom);
            SelectionHandlesCanvas.Children.Add(outline);
        }
        foreach (var point in _session.Core.GetSelectionHandles())
        {
            const double size = 10;
            var handle = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = size, Height = size, Fill = CreateBrush("#FFFFFF"), Stroke = CreateBrush("#0284C7"), StrokeThickness = 1 };
            Canvas.SetLeft(handle, point.X * _imageZoom - size / 2);
            Canvas.SetTop(handle, point.Y * _imageZoom - size / 2);
            SelectionHandlesCanvas.Children.Add(handle);
        }
    }

    // 행 간격과 미리 곱한 알파를 맞춰 WinUI 픽셀 버퍼에 복사합니다.
    private void PresentBitmap(SKBitmap bitmap)
    {
        _presentedContentVersion = -1;
        if (_surfaceBitmap is null || _surfaceBitmap.PixelWidth != bitmap.Width || _surfaceBitmap.PixelHeight != bitmap.Height)
            _surfaceBitmap = new WriteableBitmap(bitmap.Width, bitmap.Height);
        CopyBitmapPixels(bitmap, _surfaceBitmap);
        SourceImage.Source = _surfaceBitmap;
        _sourcePixelWidth = bitmap.Width;
        _sourcePixelHeight = bitmap.Height;
        ApplyImageSurfaceZoom(_imageZoom);
    }

    // 이미 호환되는 픽셀은 변환 없이 복사하고 다른 형식만 미리 곱한 BGRA로 변환합니다.
    private static void CopyBitmapPixels(SKBitmap bitmap, WriteableBitmap target)
    {
        SKBitmap? converted = null;
        try
        {
            var pixels = bitmap;
            if (bitmap.ColorType != SKColorType.Bgra8888 || bitmap.AlphaType != SKAlphaType.Premul)
            {
                converted = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var canvas = new SKCanvas(converted);
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(bitmap, 0, 0);
                canvas.Flush();
                pixels = converted;
            }
            using var stream = target.PixelBuffer.AsStream();
            var row = new byte[checked(pixels.Width * 4)];
            for (var y = 0; y < pixels.Height; y++)
            {
                Marshal.Copy(pixels.GetPixels() + checked(y * pixels.RowBytes), row, 0, row.Length);
                stream.Write(row, 0, row.Length);
            }
            target.Invalidate();
        }
        finally { converted?.Dispose(); }
    }

    // 출력 전에 진행 중인 포인터 입력을 확정합니다.
    private void CommitPendingEditInteractions()
    {
        if (_pointerActive) { _session?.PointerReleased(_lastPointerPoint); _pointerActive = false; ClearDrawingDisplay(); ClearAnnotationDisplay(); RenderSession(); }
    }

    // 저장·복사·기록 전환 전에 텍스트·포인터·픽셀 변형을 차례로 확정합니다.
    private void CommitInlineTextEdit()
    {
        CompleteInlineTextEdit();
        EndAnnotationOptionDisplay();
        CommitPendingEditInteractions();
        if (_pixelSelecting || _pixelTransformDragging) CompletePixelPointer(_pixelPointerPoint);
        CommitPixelTransform();
    }

    private SKPoint _lastPointerPoint;
    // 화면 좌표를 원본 픽셀 좌표로 변환합니다.
    private SKPoint MapPointerToImagePoint(Point point) => new((float)(point.X / _imageZoom), (float)(point.Y / _imageZoom));

    // 픽셀 경계·변형을 먼저 갱신하고 일반 캔버스 입력은 기존 도구에 전달합니다.
    private void ImageSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pixelSelecting || _pixelTransformDragging) { UpdatePixelPointer(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position)); e.Handled = true; return; }
        if (TryUpdatePendingImageMove(e)) { e.Handled = true; return; }
        if (_dropActive) { if (e.Pointer.PointerId == _captureDragPointer) UpdateImageDrop(e.GetCurrentPoint(EditorScrollViewer).Position); e.Handled = true; return; }
        if (_isScrollPanning) { MoveScrollPan(e); e.Handled = true; return; }
        if (!_pointerActive) return;
        _lastPointerPoint = MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position);
        SyncDrawingModifiers();
        _session?.PointerMoved(_lastPointerPoint);
        e.Handled = true;
    }

    // 픽셀 조작은 확정 대기로 남기고 일반 입력은 하나의 실행 취소 항목으로 완료합니다.
    private void ImageSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pixelSelecting || _pixelTransformDragging)
        {
            CompletePixelPointer(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position));
            ImageSurface.ReleasePointerCapture(e.Pointer); e.Handled = true; return;
        }
        if (TryCompleteDeferredImageMove(e)) { e.Handled = true; return; }
        if (_pendingImageMove is not null && e.Pointer.PointerId == _captureDragPointer) { CancelImageDrop(); e.Handled = true; return; }
        if (_dropActive) { if (e.Pointer.PointerId == _captureDragPointer) { UpdateImageDrop(e.GetCurrentPoint(EditorScrollViewer).Position); CompleteImageDrop(); } e.Handled = true; return; }
        if (_isScrollPanning) { EndScrollPan(e); return; }
        if (!_pointerActive) return;
        _pointerActive = false;
        SyncDrawingModifiers();
        _session?.PointerReleased(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position));
        ClearDrawingDisplay();
        ClearAnnotationDisplay();
        RenderSession();
        ImageSurface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    // 포인터 취소는 미완성 주석을 엔진에서 되돌립니다.
    private void ImageSurface_PointerCanceled(object sender, PointerRoutedEventArgs e) => CancelPointerInteraction();
    // 포인터 캡처를 잃으면 픽셀 드래그를 포함한 진행 중 작업만 취소합니다.
    private void ImageSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_pixelSelecting || _pixelTransformDragging || _dropActive || _pendingImageMove is not null || _pointerActive || _isScrollPanning) CancelPointerInteraction();
    }
    // 픽셀 선택·색상 추출·캔버스 확장·미완성 입력을 취소하고 확정된 편집 결과를 복원합니다.
    private void CancelPointerInteraction()
    {
        CancelPixelSelection();
        CancelEyedropper();
        CancelImageDrop();
        CancelCanvasResize();
        CancelInlineTextEdit();
        _session?.CancelInteraction();
        _pointerActive = _isScrollPanning = false;
        RenderSession();
    }
    // 캔버스 크기 변화 뒤 표시 정보만 갱신합니다.
    private void ImageSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateEditorUiImageState();
    // 도구 전환·확정·패널 배치로 표시 영역이 바뀌어도 현재 배율을 유지합니다.
    private void EditorScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateEditorUiImageState();
    }

    // 최초 배치를 제외한 창 크기 변경만 모아 최종 배치의 화면 맞춤을 예약합니다.
    private void IntegratedResultRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isWindowInitialized || _isClosed || e.PreviousSize.Width <= 0 || e.PreviousSize.Height <= 0 ||
            e.NewSize.Width <= 0 || e.NewSize.Height <= 0 ||
            e.NewSize == e.PreviousSize) return;
        if (_imageWindowFitTimer is null)
        {
            _imageWindowFitTimer = DispatcherQueue.CreateTimer();
            _imageWindowFitTimer.Interval = TimeSpan.FromMilliseconds(120);
            _imageWindowFitTimer.IsRepeating = false;
            _imageWindowFitTimer.Tick += ImageWindowFitTimer_Tick;
        }
        _imageWindowFitTimer.Stop();
        _imageWindowFitTimer.Start();
    }

    // 최소화 중에는 맞춤을 건너뛰고 진행 중 드래그가 끝난 뒤 변경된 창에 맞춥니다.
    private void ImageWindowFitTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_isClosed || _session is null || EditorScrollViewer.ActualWidth <= 24 || EditorScrollViewer.ActualHeight <= 24 ||
            AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized }) return;
        if (_pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive || _pendingImageMove is not null || _canvasResizeSession is not null || _isScrollPanning)
        {
            sender.Start();
            return;
        }
        ApplyInitialFitZoom();
    }
    // 선택 색상을 현재 주석과 새 주석 설정에 전달합니다.
    private void ColorSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isEditorUiInitialized) BeginAnnotationOptionInput(ColorSelector);
        ApplySelectedColor();
        RememberImageOption("color", _currentColor);
    }
    // 공통 색상 설정을 세션에 반영합니다.
    private void ApplySelectedColor()
    {
        if (ColorSelector?.SelectedItem is ComboBoxItem { Tag: string color }) _currentColor = color;
        if (!_synchronizingSelection && !_isEffectApplying)
        {
            _session?.SetOption("color", _currentColor);
            if (_isEditorUiInitialized && EditorEffectPanel.Visibility == Visibility.Visible && _selectedEffect is null) _ = UpdateEffectPreviewAsync();
        }
    }
    // 공통 선 굵기와 글자 크기를 세션에 반영합니다.
    private void ApplyCommonOptions()
    {
        if (_synchronizingSelection || _isEffectApplying) return;
        ApplySelectedColor();
        _session?.SetOption("thickness", GetSelectedThickness());
        _session?.SetOption("fontSize", GetSelectedTextSize());
    }

    // 직접 입력·드래그로 바뀐 공통 숫자만 반영하며 선택 동기화와 빈 입력은 건너뜁니다.
    private void CommonNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (!_isEditorUiInitialized || _synchronizingSelection || _isEffectApplying || !double.IsFinite(e.NewValue)) return;
        BeginAnnotationOptionInput(sender);
        _session?.SetOption(ReferenceEquals(sender, ThicknessNumberBox) ? "thickness" : "fontSize", e.NewValue);
        RememberImageOption(ReferenceEquals(sender, ThicknessNumberBox) ? "thickness" : "fontSize", e.NewValue);
    }
    // 선택한 속성값을 보관하고 엔진에도 즉시 전달합니다.
    private void SetEditorOption(string key, object value)
    {
        _uiPropertyValues[key] = value;
        if (!_synchronizingSelection && !_isEffectApplying)
        {
            _session?.SetOption(key, value);
            if (EditorEffectPanel.Visibility == Visibility.Visible && _selectedEffect is null) _ = UpdateEffectPreviewAsync();
        }
    }
    // 미확정 픽셀 변형은 취소하고 확정된 편집만 엔진 이력에서 한 단계 되돌립니다.
    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (HandlePixelSelectionKey(VirtualKey.Z, true, false)) return;
        CancelPointerInteraction(); _session?.Undo();
    }
    // 엔진의 단일 이력을 한 단계 다시 적용합니다.
    private void RedoButton_Click(object sender, RoutedEventArgs e) { CancelPointerInteraction(); _session?.Redo(); }
    // 원본 바이트를 보존한 채 세션 변경만 초기화합니다.
    private void ResetEditButton_Click(object sender, RoutedEventArgs e) { CancelPointerInteraction(); CloseEditorEffectPanel(); _session?.Reset(); }
}


