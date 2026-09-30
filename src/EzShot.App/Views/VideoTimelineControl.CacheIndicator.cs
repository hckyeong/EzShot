using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private readonly Canvas _cacheOverlay = new() { IsHitTestVisible = false };
    private readonly List<Rectangle> _cacheBars = [];
    private IReadOnlyList<VideoPreviewCachedRange> _cachedRanges = [];

    // 캐시 구간만 갱신하여 재생 중 클립·파형의 전체 재생성을 피합니다.
    public void SetCachedFrames(IReadOnlyList<VideoPreviewCachedRange> ranges)
    {
        if (_disposed || _cachedRanges.SequenceEqual(ranges)) return;
        _cachedRanges = ranges.ToArray();
        RenderCachedFrames();
    }

    // 가시 구간을 이진 탐색하고 한 픽셀 안의 구간을 합쳐 표시 요소 수를 화면 폭으로 제한합니다.
    private void RenderCachedFrames()
    {
        if (_unloaded || _disposed) return;
        var left = _scroll.HorizontalOffset + HeaderWidth;
        var right = left + VisibleWidth;
        var count = 0;
        var low = 0; var high = _cachedRanges.Count;
        var firstTime = Math.Max(0, (left - HeaderWidth) / PixelsPerSecond);
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_cachedRanges[middle].End.TotalSeconds <= firstTime) low = middle + 1;
            else high = middle;
        }
        double pendingStart = -1, pendingEnd = -1;
        for (var index = low; index < _cachedRanges.Count; index++)
        {
            var range = _cachedRanges[index];
            if (HeaderWidth + range.Start.TotalSeconds * PixelsPerSecond >= right) break;
            var start = Math.Max(left, HeaderWidth + Math.Max(0, range.Start.TotalSeconds) * PixelsPerSecond);
            var end = Math.Min(right, HeaderWidth + Math.Min(TotalSeconds, range.End.TotalSeconds) * PixelsPerSecond);
            if (end <= start) continue;
            if (pendingStart >= 0 && start - pendingEnd < 1)
            {
                pendingEnd = Math.Max(pendingEnd, end);
                continue;
            }
            if (pendingStart >= 0) DrawCacheRange(pendingStart, pendingEnd, ref count);
            pendingStart = start; pendingEnd = end;
        }
        if (pendingStart >= 0) DrawCacheRange(pendingStart, pendingEnd, ref count);
        for (var index = count; index < _cacheBars.Count; index++) _cacheBars[index].Visibility = Visibility.Collapsed;
    }

    // 보이는 녹색 구간에 기존 사각형을 재사용하고 부족한 개수만 생성합니다.
    private void DrawCacheRange(double start, double end, ref int count)
    {
        if (count == _cacheBars.Count)
        {
            var created = new Rectangle { Fill = Brush(69, 200, 107), Height = 3, IsHitTestVisible = false };
            _cacheBars.Add(created); _cacheOverlay.Children.Add(created);
        }
        var bar = _cacheBars[count++];
        bar.Width = end - start;
        Canvas.SetLeft(bar, start);
        Canvas.SetTop(bar, _scroll.VerticalOffset + RulerHeight - bar.Height);
        bar.Visibility = Visibility.Visible;
    }

    // 창에서 분리되거나 종료되면 표시 요소만 해제하고 캐시 원본은 건드리지 않습니다.
    private void ReleaseCacheBars()
    {
        _cacheOverlay.Children.Clear();
        _cacheBars.Clear();
    }
}
