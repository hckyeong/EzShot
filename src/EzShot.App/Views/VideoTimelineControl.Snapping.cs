using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private const double TimeSnapDistance = 8;
    private bool _snapEnabled = true;
    private bool _razorMode;
    private Point? _razorPoint;
    private readonly Microsoft.UI.Xaml.Shapes.Line _cutGuide = new()
    {
        Stroke = Brush(255, 214, 100), StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };

    // 실제 탐색은 프로젝트 길이 안으로 제한한 뒤 공통 시간 경계에 맞춥니다.
    private TimeSpan ResolveSeekTime(double seconds) => ResolveTimeBoundary(Math.Clamp(seconds, 0, TotalSeconds));

    // 컷 안내의 빈 시간은 유지하면서 영상·효과 시작과 끝 중 가까운 경계를 선택합니다.
    private TimeSpan ResolveTimeBoundary(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (!SnapEnabled) return time;
        var nearest = time;
        var distance = double.PositiveInfinity;
        foreach (var clip in _project.Clips)
        {
            Consider(VideoTimelineLayout.GetClipStart(_project, clip));
            Consider(VideoTimelineLayout.GetClipEnd(_project, clip));
        }
        Consider(TimeSpan.Zero);
        foreach (var effect in _project.Effects) { Consider(effect.Start); Consider(effect.End); }
        return nearest;

        // 화면 거리만 비교하며 경계의 원래 시간 틱을 그대로 보존합니다.
        void Consider(TimeSpan boundary)
        {
            var candidateDistance = Math.Abs((boundary - time).TotalSeconds) * PixelsPerSecond;
            if (candidateDistance <= TimeSnapDistance && candidateDistance < distance)
            {
                nearest = boundary;
                distance = candidateDistance;
            }
        }
    }

    public event EventHandler<bool>? SeekInteractionChanged;

    // 탐색 시작·이동·해제에서 동일한 스냅 시각을 화면과 정지 프레임 요청에 전달합니다.
    private void RequestSeek(double seconds)
    {
        var time = ResolveSeekTime(seconds);
        SetPlayhead(time);
        Requested?.Invoke(this, new("seek", Guid.Empty, time));
    }

    // 선택 도구에서는 재생 선을 직접 잡되 자르기 도구의 클릭을 가로채지 않습니다.
    private bool IsPlayheadHit(Point point) => !RazorMode && point.X >= HeaderWidth &&
        Math.Abs(point.X + _scroll.HorizontalOffset - HeaderWidth - Playhead.TotalSeconds * PixelsPerSecond) <= 4;

    // 자를 클립 안에 있는 현재 재생 시각을 우선하며 다른 클립까지 넘어가서 자르지 않습니다.
    private VideoTimelineRequest ResolveRazorRequest(VideoTimelineClip clip, double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TotalSeconds));
        var atPlayhead = SnapEnabled && Playhead > VideoTimelineLayout.GetClipStart(_project, clip) &&
            Playhead < VideoTimelineLayout.GetClipEnd(_project, clip) &&
            Math.Abs((Playhead - time).TotalSeconds) * PixelsPerSecond <= TimeSnapDistance;
        return new("split", clip.Id, atPlayhead ? Playhead : time, PreserveTime: atPlayhead);
    }

    // 클립·오디오·빈 구간 위에서 전체 높이의 예정선을 표시하고 클립 위의 실제 자르기 시각을 맞춥니다.
    private void RefreshRazorPreview()
    {
        _cutGuide.Visibility = Visibility.Collapsed;
        if (!RazorMode || _unloaded || _operation is not null || _assetDrag is not null || _razorPoint is not { } point ||
            point.X < HeaderWidth || point.X >= _scroll.ViewportWidth || point.Y < 0 || point.Y >= _scroll.ViewportHeight) return;
        var seconds = (point.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond;
        var hit = point.Y >= RulerHeight ? HitClip(seconds, point.Y + _scroll.VerticalOffset).Clip : null;
        var effect = point.Y >= RulerHeight ? HitEffect(seconds, point.Y + _scroll.VerticalOffset) : null;
        var time = effect is not null ? ResolveEffectRazorRequest(effect, seconds).Time
            : hit is not null ? ResolveRazorRequest(hit, seconds).Time : ResolveTimeBoundary(seconds);
        if (hit is null && effect is null && SnapEnabled && Math.Abs((Playhead - time).TotalSeconds) * PixelsPerSecond <= TimeSnapDistance)
            time = Playhead;
        var x = HeaderWidth + time.TotalSeconds * PixelsPerSecond;
        if (x < HeaderWidth + _scroll.HorizontalOffset || x >= _scroll.HorizontalOffset + _scroll.ViewportWidth) return;
        _cutGuide.X1 = _cutGuide.X2 = x;
        _cutGuide.Y1 = _scroll.VerticalOffset + RulerHeight;
        _cutGuide.Y2 = _scroll.VerticalOffset + _scroll.ViewportHeight;
        _cutGuide.Visibility = Visibility.Visible;
    }

    // 편집 취소나 창 해제 때 이전 포인터 위치와 예정선을 함께 제거합니다.
    private void ClearRazorPreview()
    {
        _razorPoint = null;
        _cutGuide.Visibility = Visibility.Collapsed;
    }

    // 하위 요소가 처리한 이동도 받아 타임라인 전체의 마우스 위치를 갱신합니다.
    private void PointerHoveredOnTimeline(object sender, PointerRoutedEventArgs e) =>
        UpdateRazorPointer(e.GetCurrentPoint(_scroll).Position);

    // 헤더·스크롤바·바깥으로 나가면 안내를 숨기고 자식 요소 사이의 이동에서는 유지합니다.
    private void UpdateRazorPointer(Point point)
    {
        UpdateEffectToolTip(point);
        _razorPoint = point.X >= HeaderWidth && point.X < _scroll.ViewportWidth &&
            point.Y >= 0 && point.Y < _scroll.ViewportHeight ? point : null;
        RefreshRazorPreview();
    }
}
