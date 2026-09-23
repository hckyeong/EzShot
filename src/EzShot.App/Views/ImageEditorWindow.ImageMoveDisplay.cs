using EzShot.ImageEditing.ShareX;
using EzShot.ImageEditing.ShareX.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    // 이전·새 업로드의 CPU/GPU 사본과 준비 중 원시 픽셀 다섯 벌을 120 MiB 이내로 제한합니다.
    private const long ImageMovePixelBudget = 24L * 1024 * 1024;
    private ShareXEditorSession? _moveDisplaySession;
    private long _moveDisplayContentVersion = -1;
    private Guid _moveDisplayImageId;
    private SKBitmap? _moveDisplayImageIdentity;
    private SKPoint _moveDisplayAnchor;
    private SKRectI _moveDisplayRegion, _moveDisplayMovingBounds;
    private float _moveDisplayScale;
    private WriteableBitmap? _moveBelowBitmap, _moveAboveBitmap, _moveMovingBitmap;
    private readonly Image _moveBelowImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Image _moveAboveImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Image _moveMovingImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };

    // 같은 세션 내용과 실제 이미지 픽셀 객체일 때만 원본 좌표 표시 자원을 재사용합니다.
    private void PrepareImageMoveDisplay(ImageAnnotation annotation)
    {
        ClearDrawingDisplay();
        ClearAnnotationDisplay();
        var session = _session ?? throw new InvalidOperationException("편집 세션이 없습니다.");
        if (ReferenceEquals(_moveDisplaySession, session) && _moveDisplayContentVersion == session.ContentVersion &&
            _moveDisplayImageId == annotation.Id && ReferenceEquals(_moveDisplayImageIdentity, annotation.ImageBitmap) && _moveMovingBitmap is not null) return;
        using var layers = ShareXSceneRenderer.CreateImageMovePreview(session.Core.SourceImage!, session.Core.Annotations,
            annotation.Id, new SKRectI(0, 0, session.Width, session.Height), ImageMovePixelBudget);
        var below = UploadImageMoveBitmap(layers.Below);
        var above = layers.Above is null ? null : UploadImageMoveBitmap(layers.Above);
        var moving = UploadImageMoveBitmap(layers.Moving);
        _moveBelowBitmap = below;
        _moveAboveBitmap = above;
        _moveMovingBitmap = moving;
        _moveDisplaySession = session;
        _moveDisplayContentVersion = session.ContentVersion;
        _moveDisplayImageId = annotation.Id;
        _moveDisplayImageIdentity = annotation.ImageBitmap;
        var bounds = annotation.GetBounds();
        _moveDisplayAnchor = new SKPoint(bounds.Left, bounds.Top);
        _moveDisplayRegion = layers.Region;
        _moveDisplayMovingBounds = layers.MovingBounds;
        _moveDisplayScale = layers.PixelScale;
    }

    // 이미 해석된 미리 곱한 BGRA 픽셀을 인코딩 없이 WinUI 표시 버퍼로 전송합니다.
    private static WriteableBitmap UploadImageMoveBitmap(SKBitmap bitmap)
    {
        var result = new WriteableBitmap(bitmap.Width, bitmap.Height);
        CopyBitmapPixels(bitmap, result);
        return result;
    }

    // 원래 합성 화면을 숨기고 아래 정지층·이동 이미지·위 정지층 순서로 표시합니다.
    private void AttachImageMoveDisplay()
    {
        _moveBelowImage.Source = _moveBelowBitmap;
        _moveMovingImage.Source = _moveMovingBitmap;
        _moveAboveImage.Source = _moveAboveBitmap;
        SourceImage.Visibility = SelectionHandlesCanvas.Visibility = Visibility.Collapsed;
        ImageDropOverlay.Children.Add(_moveBelowImage);
        ImageDropOverlay.Children.Add(_moveMovingImage);
        if (_moveAboveBitmap is not null) ImageDropOverlay.Children.Add(_moveAboveImage);
    }

    // 배율·스크롤·드래그는 준비된 픽셀을 다시 만들지 않고 원본 좌표 변환만 갱신합니다.
    private void UpdateImageMoveDisplay(Point origin)
    {
        PositionImageMoveLayer(_moveBelowImage, _moveBelowBitmap, _moveDisplayRegion.Left, _moveDisplayRegion.Top, origin);
        PositionImageMoveLayer(_moveAboveImage, _moveAboveBitmap, _moveDisplayRegion.Left, _moveDisplayRegion.Top, origin);
        PositionImageMoveLayer(_moveMovingImage, _moveMovingBitmap,
            _moveDisplayMovingBounds.Left + _dropPosition.X - _moveDisplayAnchor.X,
            _moveDisplayMovingBounds.Top + _dropPosition.Y - _moveDisplayAnchor.Y, origin);
        _moveMovingImage.Visibility = _dropInside ? Visibility.Visible : Visibility.Collapsed;
    }

    // 표시 픽셀의 반올림된 실제 크기를 원본 좌표로 환산하여 회전과 가장자리를 보존합니다.
    private void PositionImageMoveLayer(Image image, WriteableBitmap? bitmap, double left, double top, Point origin)
    {
        if (bitmap is null) return;
        Canvas.SetLeft(image, origin.X + left * _imageZoom);
        Canvas.SetTop(image, origin.Y + top * _imageZoom);
        image.Width = bitmap.PixelWidth / (double)_moveDisplayScale * _imageZoom;
        image.Height = bitmap.PixelHeight / (double)_moveDisplayScale * _imageZoom;
    }

    // 미확정 표시 연결만 제거하고 취소 후 동일 내용의 캐시는 재사용합니다.
    private void DetachImageMoveDisplay()
    {
        _moveBelowImage.Source = _moveMovingImage.Source = _moveAboveImage.Source = null;
        SourceImage.Visibility = SelectionHandlesCanvas.Visibility = OriginalViewButton.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
    }

    // 내용 변경은 오래된 이동 캐시를 해제하되 확정 직후 같은 내용으로 승격한 캐시는 유지합니다.
    private void InvalidateChangedImageMoveDisplay()
    {
        if ((_dropActive && !IsImageDropValid()) ||
            (_pendingImageMove is not null && (_session is null || _session.Revision != _pendingImageMoveRevision ||
                OriginalViewButton.IsChecked == true || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible)))
            CancelImageDrop();
        if (_moveDisplaySession is not null &&
            (!ReferenceEquals(_moveDisplaySession, _session) || _moveDisplayContentVersion != _session?.ContentVersion))
        {
            if (_dropMovingId is not null) CancelImageDrop();
            ClearImageMoveDisplayCache();
        }
    }

    // 세션 폐기 시 원본 픽셀 식별자와 모든 표시 자원 참조를 해제합니다.
    private void ClearImageMoveDisplayCache()
    {
        DetachImageMoveDisplay();
        _moveDisplaySession = null;
        _moveDisplayContentVersion = -1;
        _moveDisplayImageIdentity = null;
        _moveBelowBitmap = _moveAboveBitmap = _moveMovingBitmap = null;
    }
}
