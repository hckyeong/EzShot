using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly Dictionary<Canvas, Dictionary<string, Shape>> _guideShapes = [];
    private readonly Dictionary<Canvas, HashSet<string>> _usedGuideShapes = [];
    private int _compositionGuideIndex, _effectHandleIndex;

    // 갱신마다 사용 표식만 비우고 기존 안내 요소와 브러시를 보존합니다.
    private void BeginGuideUpdate(Canvas canvas)
    {
        if (!_guideShapes.ContainsKey(canvas)) { _guideShapes.Add(canvas, []); _usedGuideShapes.Add(canvas, []); }
        _usedGuideShapes[canvas].Clear();
    }

    // 같은 역할의 안내 요소를 재사용하고 처음 등장한 역할만 화면에 추가합니다.
    private T GuideShape<T>(Canvas canvas, string key) where T : Shape, new()
    {
        var shapes = _guideShapes[canvas];
        if (!shapes.TryGetValue(key, out var existing))
        {
            existing = new T { IsHitTestVisible = false };
            shapes.Add(key, existing); canvas.Children.Add(existing);
        }
        else if (!canvas.Children.Contains(existing)) canvas.Children.Add(existing);
        _usedGuideShapes[canvas].Add(key);
        return (T)existing;
    }

    // 선택 종류나 개수가 줄었을 때만 더 이상 쓰이지 않는 안내 요소를 제거합니다.
    private void EndGuideUpdate(Canvas canvas)
    {
        var shapes = _guideShapes[canvas]; var used = _usedGuideShapes[canvas];
        foreach (var key in shapes.Keys.Where(key => !used.Contains(key)).ToArray())
        { canvas.Children.Remove(shapes[key]); shapes.Remove(key); }
    }

    // 기존 브러시 색상만 변경하여 포인터 이동마다 브러시를 할당하지 않습니다.
    private static void GuideStroke(Shape shape, Windows.UI.Color color)
    {
        if (shape.Stroke is SolidColorBrush brush) { if (brush.Color != color) brush.Color = color; }
        else shape.Stroke = new SolidColorBrush(color);
    }

    // 화면 좌표의 사각 선택 안내도 같은 요소를 재사용합니다.
    private void UpdatePlacementMarqueeGuide()
    {
        if (_marqueeStart is not { } a || _marqueeEnd is not { } b) return;
        var rectangle = GuideShape<Rectangle>(CompositionGuides, "marquee");
        rectangle.Width = Math.Abs(b.X - a.X); rectangle.Height = Math.Abs(b.Y - a.Y);
        GuideStroke(rectangle, Microsoft.UI.Colors.DeepSkyBlue); rectangle.StrokeThickness = 1;
        rectangle.Fill ??= new SolidColorBrush(Windows.UI.Color.FromArgb(35, 0, 191, 255));
        Canvas.SetLeft(rectangle, Math.Min(a.X, b.X)); Canvas.SetTop(rectangle, Math.Min(a.Y, b.Y));
    }
}
