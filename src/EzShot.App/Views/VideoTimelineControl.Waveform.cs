using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    // 화면 구간을 원본 시각으로 변환하고 실제 진폭 외곽과 RMS를 두 도형으로 표시합니다.
    private void AddClipWaveform(VideoTimelineClip clip, double clipLeft, double clipWidth, double left, double width, double height, bool muted)
    {
        var center = _rowTop + 90 + height / 2;
        var hasAudio = AssetHasAudio?.Invoke(clip.AssetId) == true;
        if (muted || !hasAudio)
        {
            _visuals.Children.Add(new Line { X1 = left, X2 = left + width, Y1 = center, Y2 = center, Stroke = _waveformBrush, StrokeThickness = 1 });
            return;
        }
        var start = VideoTimelineLayout.GetSourceTime(_project, clip, TimeSpan.FromSeconds((left - HeaderWidth) / PixelsPerSecond)).TotalSeconds;
        var end = VideoTimelineLayout.GetSourceTime(_project, clip, TimeSpan.FromSeconds((left + width - HeaderWidth) / PixelsPerSecond)).TotalSeconds;
        if (end <= start) return;
        var request = new VideoWaveformRequest(clip.AssetId, start, end, Math.Clamp((int)Math.Ceiling(width), 1, 8192), height > 16);
        _waveformRequests.Add(request);
        var slice = WaveformSlice?.Invoke(request);
        if (slice is null || slice.Failed)
        {
            AddLabel(slice?.Failed == true ? "파형 오류" : "파형 준비 중", left + 4, _rowTop + 90, Math.Max(1, width - 8), 10);
            return;
        }
        var outer = new PathGeometry();
        var inner = new PathGeometry();
        var scale = Math.Max(1, height / 2 - 2);
        for (var i = 0; i < slice.Bins.Count; i++)
        {
            var bin = slice.Bins[i];
            var x = left + (i + .5) * width / slice.Bins.Count;
            AddWaveSegment(outer, x, center - bin.Maximum * scale, center - bin.Minimum * scale);
            if (height > 16) AddWaveSegment(inner, x, center - bin.Rms * scale, center + bin.Rms * scale);
        }
        _visuals.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = outer, Stroke = _waveformBrush, StrokeThickness = 1, Opacity = .65, IsHitTestVisible = false });
        if (height > 16) _visuals.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = inner, Stroke = Brush(245, 248, 255), StrokeThickness = 1, IsHitTestVisible = false });
    }

    // 각 화면 열을 하나의 경로에 넣어 XAML 요소 수를 일정하게 유지합니다.
    private static void AddWaveSegment(PathGeometry geometry, double x, double top, double bottom)
    {
        var figure = new PathFigure { StartPoint = new Point(x, top), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new LineSegment { Point = new Point(x, Math.Max(top + .5, bottom)) });
        geometry.Figures.Add(figure);
    }
}
