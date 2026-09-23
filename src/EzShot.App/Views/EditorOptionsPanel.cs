using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace EzShot.App.Views;

// 옵션 이름과 입력칸을 묶어서 배치하고 창 너비를 넘는 묶음은 다음 줄로 보냅니다.
public sealed class EditorOptionsPanel : Panel
{
    private const double ColumnSpacing = 16;
    private const double RowSpacing = 8;

    // 사용 가능한 너비로 각 옵션을 측정하고 줄바꿈에 필요한 전체 높이를 반환합니다.
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return LayoutOptions(availableSize.Width, arrange: false);
    }

    // 측정과 같은 줄바꿈 기준으로 컨트롤을 재생성하지 않고 위치만 갱신합니다.
    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutOptions(finalSize.Width, arrange: true);
        return finalSize;
    }

    // 표시 중인 옵션만 순서대로 묶어 줄별 높이와 위치를 계산합니다.
    private Size LayoutOptions(double availableWidth, bool arrange)
    {
        var row = new List<UIElement>();
        double rowWidth = 0, rowHeight = 0, top = 0, maximumWidth = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                if (arrange) child.Arrange(new Rect(0, 0, 0, 0));
                continue;
            }

            var size = child.DesiredSize;
            var gap = row.Count == 0 ? 0 : ColumnSpacing;
            if (row.Count > 0 && rowWidth + gap + size.Width > availableWidth)
            {
                if (arrange) ArrangeRow(row, top, rowHeight);
                maximumWidth = Math.Max(maximumWidth, rowWidth);
                top += rowHeight + RowSpacing;
                row.Clear();
                rowWidth = rowHeight = gap = 0;
            }
            row.Add(child);
            rowWidth += gap + size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
        }

        if (arrange) ArrangeRow(row, top, rowHeight);
        return new Size(Math.Max(maximumWidth, rowWidth), top + rowHeight);
    }

    // 같은 줄의 옵션을 세로 가운데에 정렬하며 이름과 입력칸의 묶음을 유지합니다.
    private static void ArrangeRow(IEnumerable<UIElement> row, double top, double height)
    {
        double left = 0;
        foreach (var child in row)
        {
            var size = child.DesiredSize;
            child.Arrange(new Rect(left, top + (height - size.Height) / 2, size.Width, size.Height));
            left += size.Width + ColumnSpacing;
        }
    }
}
