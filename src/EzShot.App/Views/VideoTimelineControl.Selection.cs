using EzShot.Core.VideoEditing;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    public TimelineSelectionState Selection { get; } = new();
    private bool _explicitSelection;
    private TimelineSelectionItem? _releaseSelection;
    private Point _selectionOrigin;
    private Guid[] _marqueeClips = [];
    private Guid[] _marqueeEffects = [];
    private bool _marqueeAdditive;
    private TimelineSelectionSnapshot? _marqueeSnapshot;
    private double _groupDelta;
    private int _groupTrackOffset;
    private bool _groupVerticalBlocked;
    private int SelectionCount => Selection.SelectedClipIds.Count + Selection.SelectedEffectIds.Count;

    // 외부에서 지정한 시간축 조각 집합만 강조하고 재생 위치는 보존합니다.
    public void SetTimelineSelection(IEnumerable<Guid> clips, IEnumerable<Guid> effects)
    {
        _explicitSelection = true;
        Selection.Replace(clips, effects);
        Selection.Prune(_project.Clips.Select(c => c.Id), _project.Effects.Select(e => e.Id));
        Render();
    }

    // 표시 행 순서와 시작 시각·식별자로 안정적인 범위 선택 순서를 만듭니다.
    private TimelineSelectionItem[] OrderedSelectionItems() =>
        _project.Clips.Select(c => (Item: new TimelineSelectionItem(c.Id, false), Row: _rows.FindTrack(c.TrackId), Time: VideoTimelineLayout.GetClipStart(_project, c)))
        .Concat(_project.Effects.Select(e => (Item: new TimelineSelectionItem(e.Id, true), Row: _effectsCollapsed ? _rows.FindTrack(Guid.Empty) : _rows.FindTrack(e.TrackId), Time: e.Start)))
        .OrderBy(x => x.Row).ThenBy(x => x.Time).ThenBy(x => x.Item.Id).Select(x => x.Item).ToArray();

    // 선택된 조각의 드래그는 집합을 보존하고 단순 클릭은 놓을 때 단일화합니다.
    private void PressSelection(TimelineSelectionItem item)
    {
        _explicitSelection = true;
        var toggle = IsControlDown();
        var extend = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        var selected = item.IsEffect ? Selection.SelectedEffectIds.Contains(item.Id) : Selection.SelectedClipIds.Contains(item.Id);
        _releaseSelection = !toggle && !extend && selected ? item : null;
        if (_releaseSelection is null) Selection.Select(item, OrderedSelectionItems(), toggle, extend);
        NotifySelection();
    }

    // 선택 변경은 별도 요청으로 전달하여 탐색과 미리보기 재생성을 방지합니다.
    private void NotifySelection()
    {
        Requested?.Invoke(this, new("selection", Selection.Primary?.Id ?? Guid.Empty, Playhead));
        Render();
    }

    // 빈 트랙의 사각 선택 전에 집합과 주 선택·범위 기준을 함께 보관합니다.
    private void BeginTimelineMarquee(Point contentPoint)
    {
        _explicitSelection = true;
        _selectionOrigin = contentPoint;
        _marqueeSnapshot = Selection.Capture();
        _marqueeClips = Selection.SelectedClipIds.ToArray();
        _marqueeEffects = Selection.SelectedEffectIds.ToArray();
        _marqueeAdditive = IsControlDown();
        _operation = "marquee";
    }

    // 스크롤이 반영된 내용 좌표로 영상·오디오 중복 없이 사각 선택을 계산합니다.
    private void UpdateTimelineMarquee()
    {
        var point = new Point(_pointerPoint.X + _scroll.HorizontalOffset, _pointerPoint.Y + _scroll.VerticalOffset);
        var left = (Math.Min(point.X, _selectionOrigin.X) - HeaderWidth) / PixelsPerSecond;
        var right = (Math.Max(point.X, _selectionOrigin.X) - HeaderWidth) / PixelsPerSecond;
        var top = Math.Min(point.Y, _selectionOrigin.Y);
        var bottom = Math.Max(point.Y, _selectionOrigin.Y);
        var clips = new HashSet<Guid>(_marqueeAdditive ? _marqueeClips : []);
        var effects = new HashSet<Guid>(_marqueeAdditive ? _marqueeEffects : []);
        for (var row = 0; row < _rows.Count; row++)
        {
            var y = RulerHeight + _rows.Top(row);
            if (bottom < y || top > y + _rows.RowHeight(row)) continue;
            var descriptor = _rows.Items[row];
            if (descriptor.Kind == VideoTimelineRowKind.Video)
                clips.UnionWith(_project.Clips.Where(c => c.TrackId == descriptor.TrackId && VideoTimelineLayout.GetClipStart(_project, c).TotalSeconds <= right && VideoTimelineLayout.GetClipEnd(_project, c).TotalSeconds >= left).Select(c => c.Id));
            else
                effects.UnionWith(_project.Effects.Where(e => (descriptor.Kind == VideoTimelineRowKind.EffectSummary || e.TrackId == descriptor.TrackId) && e.Start.TotalSeconds <= right && e.End.TotalSeconds >= left).Select(e => e.Id));
        }
        Selection.Replace(clips, effects);
        NotifySelection();
    }

    // 사각 선택 안내를 내용 좌표에 표시하여 자동 스크롤 중에도 시작점을 유지합니다.
    private void RenderTimelineMarquee()
    {
        if (_operation != "marquee" || !_dragging) return;
        var x = _pointerPoint.X + _scroll.HorizontalOffset;
        var y = _pointerPoint.Y + _scroll.VerticalOffset;
        var rectangle = AddRectangle(Math.Max(_scroll.HorizontalOffset + HeaderWidth, Math.Min(x, _selectionOrigin.X)), Math.Min(y, _selectionOrigin.Y),
            Math.Abs(x - _selectionOrigin.X), Math.Abs(y - _selectionOrigin.Y), Brush(42, 102, 135));
        rectangle.Opacity = .35;
        rectangle.Stroke = Brush(93, 212, 255);
        rectangle.StrokeThickness = 1;
    }

    // 그룹의 상대 간격을 유지하며 가로 이동량과 같은 종류 트랙의 세로 차이를 구합니다.
    private void UpdateGroupDragTarget()
    {
        var start = _pressedClip is { } clip ? VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds : _pressedEffect!.Start.TotalSeconds;
        var target = (_pointerPoint.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond - _grabOffset;
        var minimum = _project.Clips.Where(c => Selection.SelectedClipIds.Contains(c.Id)).Select(c => VideoTimelineLayout.GetClipStart(_project, c).TotalSeconds)
            .Concat(_project.Effects.Where(e => Selection.SelectedEffectIds.Contains(e.Id)).Select(e => e.Start.TotalSeconds)).DefaultIfEmpty(0).Min();
        _groupDelta = Math.Max(-minimum, target - start);
        if (SnapEnabled)
        {
            var edges = _project.Clips.Where(c => !Selection.SelectedClipIds.Contains(c.Id)).SelectMany(c => new[] { VideoTimelineLayout.GetClipStart(_project, c).TotalSeconds, VideoTimelineLayout.GetClipEnd(_project, c).TotalSeconds })
                .Concat(_project.Effects.Where(e => !Selection.SelectedEffectIds.Contains(e.Id)).SelectMany(e => new[] { e.Start.TotalSeconds, e.End.TotalSeconds })).Append(0).Append(Playhead.TotalSeconds);
            var nearest = edges.MinBy(edge => Math.Abs(edge - start - _groupDelta));
            if (Math.Abs(nearest - start - _groupDelta) * PixelsPerSecond <= TimeSnapDistance) _groupDelta = Math.Max(-minimum, nearest - start);
        }
        _target = start + _groupDelta;
        _groupTrackOffset = 0;
        var mixed = Selection.SelectedClipIds.Count > 0 && Selection.SelectedEffectIds.Count > 0;
        if (!mixed && _pressedEffect is not null) ExpandEffectsForDrag();
        var sourceTrack = _pressedClip?.TrackId ?? _pressedEffect!.TrackId;
        var sourceRow = _pressedEffect is not null && _effectsCollapsed ? _rows.FindTrack(Guid.Empty) : _rows.FindTrack(sourceTrack);
        var row = _rows.Hit(LayerDragY());
        _groupVerticalBlocked = mixed && row != sourceRow;
        if (!mixed && row >= 0)
        {
            var kind = _pressedClip is null ? VideoTimelineRowKind.Effect : VideoTimelineRowKind.Video;
            if (_rows.Items[row].Kind == kind)
            {
                var tracks = kind == VideoTimelineRowKind.Video ? _project.Tracks.Select(t => t.Id).ToArray() : _project.EffectTracks.Select(t => t.Id).ToArray();
                _groupTrackOffset = Array.IndexOf(tracks, _rows.Items[row].TrackId) - Array.IndexOf(tracks, sourceTrack);
            }
        }
        Render();
        RenderGroupDragPreview();
        AddLabel(_groupVerticalBlocked ? "영상·효과 혼합 선택은 가로로만 이동합니다" : $"선택 {SelectionCount}개 이동", _scroll.HorizontalOffset + HeaderWidth + 8, _scroll.VerticalOffset + 30, VisibleWidth - 16, 12);
    }
    // 선택된 모든 조각의 이동 예정 위치를 같은 시간·트랙 변위로 표시합니다.
    private void RenderGroupDragPreview()
    {
        foreach (var clip in _project.Clips.Where(c => Selection.SelectedClipIds.Contains(c.Id)))
            RenderGroupItem(clip.TrackId, false, VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds, VideoTimelineLayout.GetClipDuration(_project, clip).TotalSeconds);
        foreach (var effect in _project.Effects.Where(e => Selection.SelectedEffectIds.Contains(e.Id)))
            RenderGroupItem(effect.TrackId, true, effect.Start.TotalSeconds, (effect.End - effect.Start).TotalSeconds);
    }

    // 이동 안내를 가시 구간에 잘라 표시하고 존재하지 않는 대상 트랙은 건너뜁니다.
    private void RenderGroupItem(Guid trackId, bool effect, double start, double duration)
    {
        var tracks = effect ? _project.EffectTracks.Select(t => t.Id).ToArray() : _project.Tracks.Select(t => t.Id).ToArray();
        var index = Array.IndexOf(tracks, trackId) + _groupTrackOffset;
        if (index < 0 || index >= tracks.Length) return;
        var row = effect && _effectsCollapsed ? Enumerable.Range(0, _rows.Count).FirstOrDefault(r => _rows.Items[r].Kind == VideoTimelineRowKind.EffectSummary) : _rows.FindTrack(tracks[index]);
        if (row < 0) return;
        var left = Math.Max(_scroll.HorizontalOffset + HeaderWidth, HeaderWidth + (start + _groupDelta) * PixelsPerSecond);
        var right = Math.Min(_scroll.HorizontalOffset + HeaderWidth + VisibleWidth, HeaderWidth + (start + duration + _groupDelta) * PixelsPerSecond);
        if (right <= left) return;
        AddRectangle(left, RulerHeight + _rows.Top(row) + (effect ? 4 : 0), right - left, effect ? EffectBarHeight : 56, Brush(128, 206, 238)).Opacity = .55;
    }
}
