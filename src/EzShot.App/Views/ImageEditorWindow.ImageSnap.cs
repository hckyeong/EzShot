using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private IReadOnlyList<SKRect> _imageSnapTargets = [];
    private readonly Line _imageSnapVertical = CreateImageSnapLine();
    private readonly Line _imageSnapHorizontal = CreateImageSnapLine();

    // 화면 배율과 무관한 얇은 청록색 안내선을 한 번 만들어 드래그 동안 재사용합니다.
    private static Line CreateImageSnapLine() => new()
    {
        Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248)),
        StrokeThickness = 1,
        StrokeDashArray = new DoubleCollection { 4, 3 },
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };

    // 이동 대상 자체를 제외한 정렬 바운드를 시작할 때만 수집합니다.
    private void BeginImageSnap()
    {
        _imageSnapTargets = _session?.GetImageAlignmentBounds(_dropMovingId) ?? [];
        HideImageSnapGuides();
        ImageDropOverlay.Children.Add(_imageSnapVertical);
        ImageDropOverlay.Children.Add(_imageSnapHorizontal);
    }

    // Ctrl 자유 이동과 Shift 축 고정을 유지하면서 예정 바운드와 이미지 위치를 함께 정렬합니다.
    private SKRect SnapImageDrop(SKRect bounds, Point origin, bool allowX, bool allowY, bool bypass)
    {
        HideImageSnapGuides();
        if (bypass) return bounds;
        var result = ImageAlignmentSnap.Snap(bounds, _imageSnapTargets, _imageZoom, allowX, allowY);
        _dropPosition += result.Offset;
        bounds.Offset(result.Offset);
        if (result.Vertical is { } vertical)
        {
            _imageSnapVertical.X1 = _imageSnapVertical.X2 = origin.X + vertical.Coordinate * _imageZoom;
            _imageSnapVertical.Y1 = origin.Y + vertical.Start * _imageZoom - 6;
            _imageSnapVertical.Y2 = origin.Y + vertical.End * _imageZoom + 6;
            _imageSnapVertical.Visibility = Visibility.Visible;
        }
        if (result.Horizontal is { } horizontal)
        {
            _imageSnapHorizontal.Y1 = _imageSnapHorizontal.Y2 = origin.Y + horizontal.Coordinate * _imageZoom;
            _imageSnapHorizontal.X1 = origin.X + horizontal.Start * _imageZoom - 6;
            _imageSnapHorizontal.X2 = origin.X + horizontal.End * _imageZoom + 6;
            _imageSnapHorizontal.Visibility = Visibility.Visible;
        }
        return bounds;
    }

    // 드래그 취소·영역 이탈 시 이전 정렬선이 남지 않도록 숨깁니다.
    private void HideImageSnapGuides() => _imageSnapVertical.Visibility = _imageSnapHorizontal.Visibility = Visibility.Collapsed;
}
