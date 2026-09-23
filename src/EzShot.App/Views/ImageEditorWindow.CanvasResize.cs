using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private ShareXEditorSession? _canvasResizeSession;
    private FrameworkElement? _canvasResizeHandle;
    private uint _canvasResizePointer;
    private string _canvasResizeAxis = "";
    private double _canvasResizeX, _canvasResizeY, _canvasResizeZoom;
    private int _canvasResizeWidth, _canvasResizeHeight, _canvasTargetWidth, _canvasTargetHeight;
    private int _canvasExtendLeft, _canvasExtendTop, _canvasExtendRight, _canvasExtendBottom;
    private long _canvasResizeRevision;

    // 캔버스 크기 도구에서만 이미지 경계의 확장 손잡이를 표시합니다.
    private void UpdateCanvasResizeVisibility()
    {
        CanvasResizeLayer.Visibility = _selectedUiToolId == "CanvasSize" && _session is not null
            && !_isEffectApplying && OriginalViewButton.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        if (CanvasResizeLayer.Visibility != Visibility.Visible) CancelCanvasResize();
    }

    // 여덟 방향 중 선택한 경계와 시작 배율을 고정해 확장 드래그를 준비합니다.
    private void BeginCanvasResize(string axis, double x, double y)
    {
        CancelCanvasResize();
        if (axis is not ("left" or "right" or "top" or "bottom" or "top-left" or "top-right" or "bottom-left" or "bottom-right")) return;
        if (_session is not { } session || _selectedUiToolId != "CanvasSize" || _isEffectApplying || OriginalViewButton.IsChecked == true) return;
        _canvasResizeSession = session;
        _canvasResizeRevision = session.Revision;
        _canvasResizeAxis = axis;
        _canvasResizeX = x; _canvasResizeY = y; _canvasResizeZoom = _imageZoom;
        _canvasTargetWidth = _canvasResizeWidth = session.Width;
        _canvasTargetHeight = _canvasResizeHeight = session.Height;
        UpdateCanvasResize(x, y);
    }

    // 방향과 축소 배율로 여백을 계산하고 왼쪽·위쪽 확장도 실제 위치에 미리 표시합니다.
    private void UpdateCanvasResize(double x, double y)
    {
        if (_canvasResizeSession is null) return;
        var dx = (x - _canvasResizeX) / _canvasResizeZoom;
        var dy = (y - _canvasResizeY) / _canvasResizeZoom;
        _canvasExtendLeft = _canvasResizeAxis.Contains("left") ? (int)Math.Clamp(Math.Round(-dx), 0, 32768 - _canvasResizeWidth) : 0;
        _canvasExtendRight = _canvasResizeAxis.Contains("right") ? (int)Math.Clamp(Math.Round(dx), 0, 32768 - _canvasResizeWidth) : 0;
        _canvasExtendTop = _canvasResizeAxis.Contains("top") ? (int)Math.Clamp(Math.Round(-dy), 0, 32768 - _canvasResizeHeight) : 0;
        _canvasExtendBottom = _canvasResizeAxis.Contains("bottom") ? (int)Math.Clamp(Math.Round(dy), 0, 32768 - _canvasResizeHeight) : 0;
        _canvasTargetWidth = _canvasResizeWidth + _canvasExtendLeft + _canvasExtendRight;
        _canvasTargetHeight = _canvasResizeHeight + _canvasExtendTop + _canvasExtendBottom;
        Canvas.SetLeft(CanvasResizePreview, -_canvasExtendLeft * _canvasResizeZoom);
        Canvas.SetTop(CanvasResizePreview, -_canvasExtendTop * _canvasResizeZoom);
        CanvasResizePreview.Width = _canvasTargetWidth * _canvasResizeZoom;
        CanvasResizePreview.Height = _canvasTargetHeight * _canvasResizeZoom;
        CanvasResizePreview.Visibility = Visibility.Visible;
        EditorStatusText.Text = $"캔버스 {_canvasTargetWidth} × {_canvasTargetHeight} px · 놓으면 확장, Esc로 취소";
    }

    // 네 방향 여백을 한 번 적용하고 기존 이미지와 편집 내용은 새 캔버스의 해당 위치에 보존합니다.
    private void CompleteCanvasResize()
    {
        var session = _canvasResizeSession;
        var width = _canvasTargetWidth; var height = _canvasTargetHeight;
        var left = _canvasExtendLeft; var top = _canvasExtendTop;
        var right = _canvasExtendRight; var bottom = _canvasExtendBottom;
        var revision = _canvasResizeRevision;
        CancelCanvasResize();
        if (session is null || !ReferenceEquals(session, _session) || session.Revision != revision || _isClosed || _isEffectApplying) return;
        if (width == session.Width && height == session.Height) return;
        try
        {
            if (session.ExpandCanvas(left, top, right, bottom)) EditorStatusText.Text = $"캔버스를 {width} × {height} px로 확장했습니다.";
        }
        catch (Exception ex) { EditorStatusText.Text = $"캔버스를 확장하지 못했습니다. {ex.Message}"; }
    }

    // 취소·도구 전환·기록 교체 시 미리보기와 포인터 캡처만 정리합니다.
    private void CancelCanvasResize()
    {
        _canvasResizeSession = null;
        var handle = _canvasResizeHandle;
        _canvasResizeHandle = null;
        if (CanvasResizePreview is not null) CanvasResizePreview.Visibility = Visibility.Collapsed;
        handle?.ReleasePointerCaptures();
    }

    // 손잡이가 누른 포인터를 캡처하여 이미지 밖에서도 확장을 계속합니다.
    private void CanvasResize_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_canvasResizeSession is not null || sender is not FrameworkElement handle) return;
        var point = e.GetCurrentPoint(EditorWorkspaceGrid);
        if (!point.Properties.IsLeftButtonPressed) return;
        BeginCanvasResize((string)handle.Tag, point.Position.X, point.Position.Y);
        if (_canvasResizeSession is null) return;
        if (!handle.CapturePointer(e.Pointer)) { CancelCanvasResize(); return; }
        _canvasResizeHandle = handle;
        _canvasResizePointer = e.Pointer.PointerId;
        FocusEditorRootForKeyboardShortcuts();
        e.Handled = true;
    }

    // 움직이지 않는 작업 영역 좌표를 기준으로 드래그의 전체 이동량을 계산합니다.
    private void CanvasResize_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_canvasResizeSession is null || e.Pointer.PointerId != _canvasResizePointer) return;
        var point = e.GetCurrentPoint(EditorWorkspaceGrid);
        UpdateCanvasResize(point.Position.X, point.Position.Y);
        e.Handled = true;
    }

    // 마지막 포인터 좌표까지 반영한 뒤 확장 결과를 확정합니다.
    private void CanvasResize_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_canvasResizeSession is null || e.Pointer.PointerId != _canvasResizePointer) return;
        var point = e.GetCurrentPoint(EditorWorkspaceGrid);
        UpdateCanvasResize(point.Position.X, point.Position.Y);
        CompleteCanvasResize();
        e.Handled = true;
    }

    // 캡처 상실이나 시스템 취소로 끝난 드래그는 적용하지 않습니다.
    private void CanvasResize_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _canvasResizeHandle)) CancelCanvasResize();
    }
}
