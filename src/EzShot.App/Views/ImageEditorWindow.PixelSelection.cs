using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.Foundation;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private List<SKPoint>? _pixelSelection;
    private PixelSelectionTransform? _pixelTransform;
    private bool _pixelSelecting;
    private bool _pixelTransformDragging;
    private SKPoint _pixelSelectionStart, _pixelPointerPoint;
    private bool IsPixelSelectionTool => _selectedUiToolId is "MarqueeSelection" or "LassoSelection";

    // 영역 도구 또는 이동 도구의 픽셀 선택 입력을 일반 객체 조작보다 먼저 처리합니다.
    private bool TryBeginPixelPointer(SKPoint point)
    {
        if (_session is null || OriginalViewButton.IsChecked == true) return false;
        if (_pixelTransform is not null)
        {
            _pixelTransformDragging = _pixelTransform.BeginDrag(point, _imageZoom);
            _pixelPointerPoint = point;
            return true;
        }
        if (_selectedUiToolId == "Select" && _pixelSelection is { Count: >= 3 })
        {
            _pixelPointerPoint = point;
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            path.AddPoly(_pixelSelection.ToArray(), true);
            if (path.Contains(point.X, point.Y) && BeginPixelTransform())
                _pixelTransformDragging = _pixelTransform!.BeginDrag(point, _imageZoom);
            else { CancelPixelSelection(); DrawSelectionHandles(); }
            return true;
        }
        if (!IsPixelSelectionTool) return false;
        EndAnnotationOptionDisplay();
        _session.Core.Deselect();
        _pixelSelectionStart = ClampPixelPoint(point);
        _pixelPointerPoint = point;
        _pixelSelection = [_pixelSelectionStart];
        _pixelSelecting = true;
        DrawSelectionHandles();
        return true;
    }

    // 사각형·올가미는 경계만 갱신하고 변형은 비트맵을 재생성하지 않고 표시 기하만 바꿉니다.
    private void UpdatePixelPointer(SKPoint point)
    {
        _pixelPointerPoint = point;
        bool shift = (GetAsyncKeyState(0x10) & KeyStatePressed) != 0;
        bool alt = (GetAsyncKeyState(0x12) & KeyStatePressed) != 0;
        if (_pixelTransformDragging && _pixelTransform is not null)
        {
            try { _pixelTransform.UpdateDrag(point, shift, alt); }
            catch (ArgumentOutOfRangeException ex) { EditorStatusText.Text = ex.Message; }
            UpdatePixelTransformDisplay();
        }
        else if (_pixelSelecting && _pixelSelection is not null)
        {
            point = ClampPixelPoint(point);
            if (_selectedUiToolId == "MarqueeSelection")
            {
                var start = _pixelSelectionStart;
                var delta = point - start;
                if (shift)
                {
                    float edge = Math.Min(Math.Abs(delta.X), Math.Abs(delta.Y));
                    delta = new SKPoint(Math.Sign(delta.X)*edge, Math.Sign(delta.Y)*edge);
                }
                if (alt) start = ClampPixelPoint(start-delta);
                var end = ClampPixelPoint(_pixelSelectionStart+delta);
                _pixelSelection = [start, new SKPoint(end.X,start.Y), end, new SKPoint(start.X,end.Y)];
            }
            else if (_pixelSelection.Count < 65535 && (point-_pixelSelection[^1]).Length >= 1/_imageZoom) _pixelSelection.Add(point);
            DrawSelectionHandles();
        }
    }

    // 영역은 마우스를 놓으면 닫고 자유 변형은 Enter로 확정할 때까지 유지합니다.
    private void CompletePixelPointer(SKPoint point)
    {
        UpdatePixelPointer(point);
        if (_pixelSelecting && _pixelSelection?.Count < 3) _pixelSelection = null;
        _pixelSelecting = _pixelTransformDragging = false;
        _pixelTransform?.EndDrag();
        ImageSurface.ReleasePointerCaptures();
        DrawSelectionHandles(); UpdatePixelSelectionActions();
    }

    // 선택 좌표만 현재 캔버스로 제한하고 변형 좌표는 바깥 이동도 허용합니다.
    private SKPoint ClampPixelPoint(SKPoint point) => new(Math.Clamp(point.X, 0, _session?.Width ?? 0), Math.Clamp(point.Y, 0, _session?.Height ?? 0));

    // 현재 합성 결과에서 선택 픽셀을 한 번 분리해 고정 배경과 움직이는 전경으로 표시합니다.
    private bool BeginPixelTransform()
    {
        if (_pixelTransform is not null) return true;
        if (_session is null || _pixelSelecting || _pointerActive || _dropActive || _canvasResizeSession is not null || _pixelSelection is not { Count: >= 3 })
        {
            EditorStatusText.Text = "사각형 선택(M) 또는 올가미(L)로 영역을 먼저 선택하세요.";
            return false;
        }
        try
        {
            CompleteInlineTextEdit(); EndAnnotationOptionDisplay();
            ClearDrawingDisplay(); ClearAnnotationDisplay(); ClearImageMoveDisplayCache();
            _pixelTransform = _session.BeginPixelTransform(_pixelSelection);
            PresentBitmap(_pixelTransform.Background);
            var bitmap = new WriteableBitmap(_pixelTransform.Pixels.Width, _pixelTransform.Pixels.Height);
            CopyBitmapPixels(_pixelTransform.Pixels, bitmap);
            PixelTransformImage.Source = bitmap;
            PixelTransformLayer.Visibility = Visibility.Visible;
            UpdatePixelTransformDisplay(); UpdatePixelSelectionActions();
            EditorStatusText.Text = "드래그 이동 · 모서리 비율 유지(Shift 해제) · Alt 중앙 크기 · 바깥쪽 회전 · Enter 확정 · Delete 삭제 · Esc 취소";
            return true;
        }
        catch (Exception ex)
        {
            CancelPixelSelection(); RenderSession();
            EditorStatusText.Text = $"픽셀 변형을 시작할 수 없습니다. {ex.Message}";
            return false;
        }
    }

    // 변경된 픽셀만 한 이력으로 확정하며 실패 시 작업을 유지해 다시 시도하거나 취소할 수 있게 합니다.
    private void CommitPixelTransform()
    {
        if (_pixelTransform is not { } transform || _session is null) return;
        _session.CommitPixelTransform(transform);
        CancelPixelSelection(); RenderSession();
        EditorStatusText.Text = "픽셀 변형을 확정했습니다. Ctrl+Z로 이전 편집 상태를 복원할 수 있습니다.";
    }

    // 선택만 했거나 자유 변형 중이어도 Delete는 선택 픽셀을 삭제하고 한 번에 되돌릴 수 있게 합니다.
    private void DeleteSelectedPixels()
    {
        if (_session is null || _pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive || _isOutputActionInProgress) return;
        try
        {
            if (_pixelTransform is { } transform) _session.DeletePixelTransform(transform);
            else if (_pixelSelection is { Count: >= 3 } selection) _session.DeletePixelSelection(selection);
            else return;
            CancelPixelSelection(); RenderSession();
            EditorStatusText.Text = "선택한 픽셀을 삭제했습니다. Ctrl+Z로 복원할 수 있습니다.";
        }
        catch (Exception ex) { EditorStatusText.Text = $"선택 픽셀을 삭제하지 못했습니다. {ex.Message}"; }
    }

    // 선택·임시 픽셀·화면 참조를 함께 해제하고 원본 문서에는 손대지 않습니다.
    private void CancelPixelSelection()
    {
        bool wasDragging = _pixelSelecting || _pixelTransformDragging;
        _pixelSelecting = _pixelTransformDragging = false;
        if (wasDragging) ImageSurface.ReleasePointerCaptures();
        _pixelSelection = null;
        PixelTransformImage.Source = null;
        PixelTransformLayer.Visibility = Visibility.Collapsed;
        if (_pixelTransform is not null)
        {
            _pixelTransform.Dispose(); _pixelTransform = null;
            _presentedContentVersion = -1;
        }
        UpdatePixelSelectionActions();
    }

    // 줌과 변형 기하만 전경에 적용해 드래그 중 전체 이미지 렌더를 방지합니다.
    private void UpdatePixelTransformDisplay()
    {
        if (_pixelTransform is not { } transform) return;
        var bounds = transform.Bounds;
        PixelTransformImage.Width = bounds.Width*_imageZoom;
        PixelTransformImage.Height = bounds.Height*_imageZoom;
        Canvas.SetLeft(PixelTransformImage, bounds.Left*_imageZoom);
        Canvas.SetTop(PixelTransformImage, bounds.Top*_imageZoom);
        PixelTransformImage.RenderTransform = new RotateTransform { Angle = transform.Rotation };
        PixelTransformLayer.Clip = new RectangleGeometry { Rect = new Rect(0,0,_sourcePixelWidth*_imageZoom,_sourcePixelHeight*_imageZoom) };
        DrawSelectionHandles();
    }

    // 선택은 흑백 점선으로, 자유 변형은 회전된 사각형과 일정한 크기의 손잡이로 표시합니다.
    private bool DrawPixelSelection()
    {
        if (_pixelTransform is { } transform)
        {
            var handles = transform.GetHandles(_imageZoom);
            AddPixelOutline([handles[0].Point,handles[2].Point,handles[4].Point,handles[6].Point], false);
            var top = handles[1].Point; var rotate = handles[8].Point;
            SelectionHandlesCanvas.Children.Add(new Line { X1=top.X*_imageZoom,Y1=top.Y*_imageZoom,X2=rotate.X*_imageZoom,Y2=rotate.Y*_imageZoom,Stroke=CreateBrush("#38BDF8"),StrokeThickness=1 });
            foreach (var handle in handles)
            {
                var box = new Rectangle { Width=9,Height=9,Fill=CreateBrush("#FFFFFF"),Stroke=CreateBrush("#0284C7"),StrokeThickness=1 };
                Canvas.SetLeft(box,handle.Point.X*_imageZoom-4.5); Canvas.SetTop(box,handle.Point.Y*_imageZoom-4.5);
                SelectionHandlesCanvas.Children.Add(box);
            }
            return true;
        }
        if (_pixelSelection is not { Count: > 0 }) return false;
        AddPixelOutline(_pixelSelection, true);
        return true;
    }

    // 배율에 관계없이 읽기 쉬운 선택 경계를 화면 좌표로 그립니다.
    private void AddPixelOutline(IReadOnlyList<SKPoint> points, bool dashed)
    {
        var outline = new Polygon { Stroke=CreateBrush(dashed ? "#FFFFFF" : "#38BDF8"),StrokeThickness=1.5 };
        foreach (var point in points) outline.Points.Add(new Point(point.X*_imageZoom,point.Y*_imageZoom));
        SelectionHandlesCanvas.Children.Add(outline);
        if (!dashed) return;
        var contrast = new Polygon { Stroke=CreateBrush("#000000"),StrokeThickness=1.5,StrokeDashArray=new DoubleCollection { 4,4 } };
        foreach (var point in outline.Points) contrast.Points.Add(point);
        SelectionHandlesCanvas.Children.Add(contrast);
    }

    // 선택 존재 여부와 변형 단계에 맞춰 명시적인 시작·확정·취소 버튼을 표시합니다.
    private void UpdatePixelSelectionActions()
    {
        if (PixelSelectionActionPanel is null) return;
        PixelSelectionActionPanel.Visibility = ToUiVisibility(_pixelSelection is { Count: >= 3 });
        PixelTransformStartButton.Visibility = ToUiVisibility(_pixelTransform is null);
        PixelTransformApplyButton.Visibility = ToUiVisibility(_pixelTransform is not null);
        UpdateEditorUiImageState();
    }

    // 버튼에서도 키보드와 동일한 자유 변형을 시작합니다.
    private void PixelTransformStartButton_Click(object sender, RoutedEventArgs e) { BeginPixelTransform(); FocusEditorRootForKeyboardShortcuts(); }

    // 확정 실패는 상태를 보존하며 메시지로 전달합니다.
    private void PixelTransformApplyButton_Click(object sender, RoutedEventArgs e)
    {
        try { CommitPixelTransform(); }
        catch (Exception ex) { EditorStatusText.Text = $"픽셀 변형을 확정할 수 없습니다. {ex.Message}"; }
        FocusEditorRootForKeyboardShortcuts();
    }

    // 취소 버튼은 원본 표시를 복원하고 편집창을 닫지 않습니다.
    private void PixelTransformCancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelPixelSelection(); RenderSession(); FocusEditorRootForKeyboardShortcuts();
    }

    // 입력 컨트롤을 제외한 캔버스에서 선택·변형·픽셀 삭제·채우기 단축키를 처리합니다.
    private bool HandlePixelSelectionKey(VirtualKey key, bool control, bool shift)
    {
        if (_session is null || OriginalViewButton.IsChecked == true) return false;
        if (key == VirtualKey.Escape && (_pixelSelection is not null || _pixelTransform is not null))
        {
            CancelPixelSelection(); RenderSession(); return true;
        }
        if (control && key == VirtualKey.T) { BeginPixelTransform(); return true; }
        if (control && key == VirtualKey.Z && _pixelTransform is not null) { CancelPixelSelection(); RenderSession(); return true; }
        if (control && key == VirtualKey.Y && _pixelTransform is not null) return true;
        if (control && key == VirtualKey.D && _pixelSelection is not null) { CancelPixelSelection(); RenderSession(); return true; }
        if (key == VirtualKey.Enter && _pixelTransform is not null) { PixelTransformApplyButton_Click(this, new RoutedEventArgs()); return true; }
        if (key == VirtualKey.Delete && (_pixelTransform is not null || _pixelSelection is { Count: >= 3 })) { DeleteSelectedPixels(); return true; }
        if (_pixelTransform is not null && key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            int step = shift ? 10 : 1;
            try { _pixelTransform.Nudge(key switch { VirtualKey.Left => new(-step,0), VirtualKey.Right => new(step,0), VirtualKey.Up => new(0,-step), _ => new(0,step) }); }
            catch (ArgumentOutOfRangeException ex) { EditorStatusText.Text = ex.Message; }
            UpdatePixelTransformDisplay(); return true;
        }
        if (!control && key is VirtualKey.M or VirtualKey.L or VirtualKey.V or VirtualKey.G)
        {
            SelectEditorUiTool(key switch { VirtualKey.M => "MarqueeSelection", VirtualKey.L => "LassoSelection", VirtualKey.G => "BucketFill", _ => "Select" });
            return true;
        }
        return false;
    }
}
