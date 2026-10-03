using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private const double EffectBarHeight = 20;
    private const double EffectLabelSize = 11;
    private Guid? _selectedEffect;
    private VideoEffect? _pressedEffect;
    private Guid? _effectTargetTrackId;
    private int? _effectInsertionIndex;
    private bool _effectDropValid;
    private bool _effectsCollapsed;
    private readonly ToolTip _effectToolTip = new();
    public event EventHandler? EffectsCollapsedChanged;

    // 효과 묶음의 접힘 상태를 바꾸고 영상 행의 공통 좌표를 다시 계산합니다.
    public bool EffectsCollapsed
    {
        get => _effectsCollapsed;
        set
        {
            if (_effectsCollapsed == value || IsInteracting) return;
            _effectsCollapsed = value;
            RebuildRows();
            Render();
            EffectsCollapsedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // 효과 묶음의 접힘 상태만 전환하고 합성과 선택 상태를 보존합니다.
    public void ToggleEffectsCollapsed() => EffectsCollapsed = !EffectsCollapsed;

    // 왼쪽 이름은 접기·펼치기로, 텍스트 막대는 내용 편집으로 더블클릭을 전달합니다.
    private void DoubleTappedOnCanvas(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (TryHandleEffectDoubleTap(e.GetPosition(_canvas), e.GetPosition(_scroll))) e.Handled = true;
    }

    // 실제 텍스트 막대만 편집하며 빈 구간·다른 효과·컷·드래그 입력을 보존합니다.
    private bool TryHandleEffectDoubleTap(Point contentPoint, Point viewportPoint)
    {
        if (TryToggleEffectsAt(contentPoint, viewportPoint)) return true;
        if (_unloaded || _disposed || _dragging || _assetDrag is not null || RazorMode ||
            viewportPoint.Y < RulerHeight || viewportPoint.X < HeaderWidth) return false;
        var row = _rows.Hit(contentPoint.Y - RulerHeight);
        if (row < 0 || _rows.Items[row].Kind != VideoTimelineRowKind.Effect) return false;
        var barTop = RulerHeight + _rows.Top(row) + 4;
        if (contentPoint.Y < barTop || contentPoint.Y >= barTop + EffectBarHeight) return false;
        var seconds = (contentPoint.X - HeaderWidth) / PixelsPerSecond;
        if (HitEffect(seconds, contentPoint.Y, true) is not { Kind: VideoEffectKind.Text } effect) return false;
        CancelInteraction();
        Requested?.Invoke(this, new("effect-edit-text", effect.Id, effect.Start));
        return true;
    }

    // 왼쪽 효과 이름과 접힌 요약 이름만 접고 펼치며 표시 토글은 기존 동작을 유지합니다.
    private bool TryToggleEffectsAt(Point contentPoint, Point viewportPoint)
    {
        if (_unloaded || _disposed || _dragging || _assetDrag is not null || viewportPoint.Y < RulerHeight ||
            viewportPoint.X < 0 || viewportPoint.X >= HeaderWidth) return false;
        var row = _rows.Hit(contentPoint.Y - RulerHeight);
        if (row < 0 || _rows.Items[row].Kind == VideoTimelineRowKind.Video) return false;
        if (_rows.Items[row].Kind == VideoTimelineRowKind.Effect && viewportPoint.X >= 110) return false;
        CancelInteraction();
        ToggleEffectsCollapsed();
        return true;
    }

    // 영상 선택 API를 보존하면서 효과 선택 테두리만 독립적으로 갱신합니다.
    public void SetSelectedEffectId(Guid? id)
    {
        if (_selectedEffect == id) return;
        _selectedEffect = id;
        Render();
    }

    // 효과 종류별 기호와 한국어 이름을 표시합니다.
    private static string EffectLabel(VideoEffect effect) => effect.Kind.ToString() switch
    {
        "Rectangle" => "□ 사각형", "Ellipse" => "○ 원", "Line" => "╱ 선", "Arrow" => "↗ 화살표",
        "Text" => "T " + (string.IsNullOrWhiteSpace(effect.Style.Text) ? "텍스트" : effect.Style.Text), "Mosaic" => "▦ 모자이크", "Blur" => "◉ 흐림", _ => "효과"
    };

    // 효과 막대와 이동 안내를 그리며 단독 원본 행 제거 뒤 확정될 세로 위치를 안내에 반영합니다.
    private void RenderEffects(double left, double right)
    {
        for (var row = 0; row < _rows.Count; row++)
        {
            var descriptor = _rows.Items[row];
            if (descriptor.Kind == VideoTimelineRowKind.Video) continue;
            var y = RulerHeight + _rows.Top(row);
            if (y + VideoTimelineRows.EffectRowHeight < _scroll.VerticalOffset || y > _scroll.VerticalOffset + _scroll.ViewportHeight) continue;
            if (descriptor.Kind == VideoTimelineRowKind.EffectSummary) { RenderEffectSummary(left, right, y); continue; }
            var track = _project.EffectTracks.First(track => track.Id == descriptor.TrackId);
            AddRectangle(left, y, VisibleWidth, VideoTimelineRows.EffectRowHeight, Brush(32, 30, 38));
            foreach (var effect in _project.Effects.Where(effect => effect.TrackId == track.Id))
            {
                var x = HeaderWidth + effect.Start.TotalSeconds * PixelsPerSecond;
                var end = HeaderWidth + effect.End.TotalSeconds * PixelsPerSecond;
                var displayLeft = Math.Max(x, left);
                var width = Math.Min(end, right) - displayLeft;
                if (width <= 0) continue;
                var color = effect.Kind.ToString() is "Mosaic" or "Blur" ? Brush(35, 133, 139) : Brush(113, 73, 160);
                var bar = AddRectangle(displayLeft, y + 4, width, EffectBarHeight, color);
                bar.Opacity = effect.IsVisible && track.IsVisible ? 1 : .35;
                if (_explicitSelection ? Selection.SelectedEffectIds.Contains(effect.Id) : _selectedEffect == effect.Id)
                {
                    bar.Stroke = Brush(220, 208, 255); bar.StrokeThickness = 2;
                    var handle = Math.Min(3, (end - x) / 3);
                    if (x >= left) AddRectangle(x, y + 4, handle, EffectBarHeight, Brush(220, 208, 255));
                    if (end <= right) AddRectangle(end - handle, y + 4, handle, EffectBarHeight, Brush(220, 208, 255));
                }
                if (width > 16) AddLabel(EffectLabel(effect), displayLeft + 5, y + 6, width - 10, EffectLabelSize);
            }
            AddRectangle(_scroll.HorizontalOffset, y, HeaderWidth, VideoTimelineRows.EffectRowHeight, Brush(43, 37, 50));
            AddLabel(track.Name, _scroll.HorizontalOffset + 8, y + 6, 100, EffectLabelSize);
            AddLabel(track.IsVisible ? "◉" : "○", _scroll.HorizontalOffset + 115, y + 6, 24, EffectLabelSize);
        }
        if (!_dragging || !_effectDropValid) return;
        var targetRow = _effectInsertionIndex is { } insertion ? _rows.Count - insertion
            : _rows.FindTrack(_effectTargetTrackId ?? Guid.Empty);
        var targetY = RulerHeight + _rows.Top(targetRow);
        if (_operation == "effect-move" && _pressedEffect is { } source &&
            _project.Effects.Count(effect => effect.TrackId == source.TrackId) == 1)
        {
            var sourceRow = _rows.FindTrack(source.TrackId);
            if (sourceRow >= 0 && sourceRow < targetRow) targetY -= _rows.RowHeight(sourceRow);
        }
        if (_effectInsertionIndex is not null)
            AddRectangle(left, targetY, VisibleWidth, 2, Brush(255, 214, 100));
        if (_pressedEffect is not { } moving) return;
        var start = _operation == "effect-trim-end" ? moving.Start.TotalSeconds : _target;
        var endTime = _operation == "effect-trim-start" ? moving.End.TotalSeconds
            : _operation == "effect-trim-end" ? _target : _target + (moving.End - moving.Start).TotalSeconds;
        var previewLeft = Math.Max(left, HeaderWidth + start * PixelsPerSecond);
        var previewRight = Math.Min(right, HeaderWidth + endTime * PixelsPerSecond);
        AddRectangle(previewLeft, targetY + 4, Math.Max(0, previewRight - previewLeft), EffectBarHeight, Brush(190, 154, 229)).Opacity = .55;
    }

    // 접힌 효과도 같은 작은 행으로 집계하고 시간 구간·겹침 수·선택 강조를 유지합니다.
    private void RenderEffectSummary(double left, double right, double y)
    {
        AddRectangle(left, y, VisibleWidth, VideoTimelineRows.EffectRowHeight, Brush(32, 30, 38));
        var edges = _project.Effects.SelectMany(effect => new[] { effect.Start, effect.End }).Distinct().Order().ToArray();
        for (var index = 0; index + 1 < edges.Length; index++)
        {
            var active = _project.Effects.Where(effect => effect.Start <= edges[index] && effect.End > edges[index]).ToArray();
            if (active.Length == 0) continue;
            var x = Math.Max(left, HeaderWidth + edges[index].TotalSeconds * PixelsPerSecond);
            var end = Math.Min(right, HeaderWidth + edges[index + 1].TotalSeconds * PixelsPerSecond);
            if (end <= x) continue;
            var bar = AddRectangle(x, y + 4, end - x, EffectBarHeight, Brush(113, 73, 160));
            bar.Opacity = active.Any(effect => effect.IsVisible && _project.EffectTracks.Any(track => track.Id == effect.TrackId && track.IsVisible)) ? 1 : .35;
            if (active.Any(effect => _explicitSelection ? Selection.SelectedEffectIds.Contains(effect.Id) : effect.Id == _selectedEffect)) { bar.Stroke = Brush(220, 208, 255); bar.StrokeThickness = 2; }
            if (end - x > 24) AddLabel($"{active.Length}개", x + 4, y + 6, end - x - 8, EffectLabelSize);
        }
        AddRectangle(_scroll.HorizontalOffset, y, HeaderWidth, VideoTimelineRows.EffectRowHeight, Brush(43, 37, 50));
        AddLabel($"▸ 효과 {_project.Effects.Count}개", _scroll.HorizontalOffset + 8, y + 6, HeaderWidth - 16, EffectLabelSize);
    }

    // 실제 시간 범위를 우선하고 아주 짧은 효과만 같은 행 안에서 클릭 범위를 보완합니다.
    private VideoEffect? HitEffect(double seconds, double y, bool supplement = false)
    {
        var row = _rows.Hit(y - RulerHeight);
        if (row < 0 || _rows.Items[row].Kind == VideoTimelineRowKind.Video) return null;
        if (_rows.Items[row].Kind == VideoTimelineRowKind.EffectSummary)
            return _project.Effects.Where(effect => seconds >= effect.Start.TotalSeconds && seconds < effect.End.TotalSeconds)
                .OrderBy(effect => _project.LayerOrder.ToList().IndexOf(effect.TrackId)).LastOrDefault();
        var track = _project.EffectTracks.First(track => track.Id == _rows.Items[row].TrackId);
        var effects = _project.Effects.Where(effect => effect.TrackId == track.Id).ToArray();
        return effects.LastOrDefault(effect => seconds >= effect.Start.TotalSeconds && seconds < effect.End.TotalSeconds)
            ?? (supplement ? effects.Where(effect => (effect.End - effect.Start).TotalSeconds * PixelsPerSecond < 6)
                .OrderBy(effect => Math.Abs(seconds - (effect.Start + (effect.End - effect.Start) / 2).TotalSeconds))
                .FirstOrDefault(effect => Math.Abs(seconds - (effect.Start + (effect.End - effect.Start) / 2).TotalSeconds) * PixelsPerSecond <= 3) : null);
    }

    // 효과 헤더와 막대 입력을 분리하며 접힌 요약 줄은 더블클릭 전까지 유지합니다.
    private bool PressEffect(PointerRoutedEventArgs e, Point point, double seconds)
    {
        var row = _rows.Hit(point.Y - RulerHeight);
        if (_pressPoint.Y < RulerHeight || row < 0 || _rows.Items[row].Kind == VideoTimelineRowKind.Video) return false;
        if (_rows.Items[row].Kind == VideoTimelineRowKind.EffectSummary)
        {
            if (_pressPoint.X < HeaderWidth) { e.Handled = true; return true; }
        }
        var track = _project.EffectTracks.FirstOrDefault(track => track.Id == _rows.Items[row].TrackId);
        if (_pressPoint.X < HeaderWidth && track is not null)
        {
            if (_pressPoint.X >= 110)
            {
                Requested?.Invoke(this, new("effect-visible", track.Id, TimeSpan.Zero, IsVisible: !track.IsVisible));
                e.Handled = true;
                return true;
            }
            _pressedTrack = track.Id;
            _operation = "reorder-layer";
        }
        else
        {
            var effect = HitEffect(seconds, point.Y, !RazorMode);
            if (effect is null || IsPlayheadHit(_pressPoint)) return false;
            if (RazorMode)
            {
                ClearRazorPreview();
                Requested?.Invoke(this, ResolveEffectRazorRequest(effect, seconds));
                e.Handled = true;
                return true;
            }
            _pressedEffect = effect;
            _grabOffset = seconds - effect.Start.TotalSeconds;
            var width = (effect.End - effect.Start).TotalSeconds * PixelsPerSecond;
            var offset = (seconds - effect.Start.TotalSeconds) * PixelsPerSecond;
            var handle = width >= 18 ? Math.Min(6, width / 3) : 0;
            PressSelection(new(effect.Id, true));
            if (SelectionCount > 1) handle = 0;
            _operation = handle > 0 && offset >= 0 && offset < handle ? "effect-trim-start"
                : handle > 0 && offset <= width && offset > width - handle ? "effect-trim-end" : "effect-move";
            if (!Selection.SelectedEffectIds.Contains(effect.Id)) _operation = "selection-only";
            else if (SelectionCount > 1) _operation = "group-move";
        }
        if (_canvas.CapturePointer(e.Pointer)) _pointerId = e.Pointer.PointerId;
        else CancelInteraction();
        e.Handled = true;
        return true;
    }

    // 이동 안내와 확정을 같은 출력 프레임에 맞추고 영상 행 내부는 가까운 새 레이어 경계로 판정합니다.
    private void UpdateEffectDragTarget()
    {
        ExpandEffectsForDrag();
        var y = LayerDragY();
        _effectDropValid = y >= -4;
        var boundary = _rows.NearestBoundary(y);
        var row = _rows.Hit(y);
        _effectInsertionIndex = _rows.LayerBoundary(boundary);
        _effectTargetTrackId = null;
        if (_pressedEffect is not { } effect) return;
        if (_operation != "effect-move")
        {
            _effectDropValid = true;
            _effectInsertionIndex = null;
            _effectTargetTrackId = effect.TrackId;
        }
        else if (row >= 0 && _rows.Items[row].Kind == VideoTimelineRowKind.Effect && Math.Abs(y - _rows.Top(boundary)) > 4)
        {
            _effectInsertionIndex = null;
            _effectTargetTrackId = _rows.Items[row].TrackId;
        }
        _target = Math.Max(0, (_pointerPoint.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond
            - (_operation == "effect-move" ? _grabOffset : 0));
        if (SnapEnabled)
        {
            var positions = new List<double> { 0, Playhead.TotalSeconds };
            positions.AddRange(_project.Clips.SelectMany(clip => new[] { VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds, VideoTimelineLayout.GetClipEnd(_project, clip).TotalSeconds }));
            positions.AddRange(_project.Effects.Where(item => item.Id != effect.Id).SelectMany(item => new[] { item.Start.TotalSeconds, item.End.TotalSeconds }));
            if (_operation == "effect-move")
                positions.AddRange(positions.Select(value => value - (effect.End - effect.Start).TotalSeconds).Where(value => value >= 0).ToArray());
            var nearest = positions.MinBy(value => Math.Abs(value - _target));
            if (Math.Abs(nearest - _target) * PixelsPerSecond <= TimeSnapDistance) _target = nearest;
        }
        if (_operation == "effect-move")
            _target = VideoEffectTiming.Quantize(TimeSpan.FromSeconds(_target),
                _project.Settings.FrameRateNumerator, _project.Settings.FrameRateDenominator).TotalSeconds;
        if (_operation == "effect-trim-start") _target = Math.Min(_target, effect.End.TotalSeconds - 1d / TimeSpan.TicksPerSecond);
        if (_operation == "effect-trim-end") _target = Math.Max(_target, effect.Start.TotalSeconds + 1d / TimeSpan.TicksPerSecond);
        Render();
    }

    // 효과 이동의 새 레이어 위치를 원본 빈 트랙 제거 이후 인덱스로 전달합니다.
    private VideoTimelineRequest? CreateEffectDragRequest()
    {
        if (!_dragging || !_effectDropValid) return null;
        if (_pressedEffect is not { } effect || _operation is null) return null;
        return new(_operation, effect.Id, TimeSpan.FromSeconds(_target), TargetTrackId: _effectTargetTrackId,
            LayerIndex: _effectInsertionIndex is { } index ? AdjustLayerInsertion(index, effect.TrackId,
                _project.Effects.Count(item => item.TrackId == effect.TrackId) == 1) : null);
    }

    // 효과 내부의 현재 시각에 컷을 붙이며 영상 원본 시간으로 변환하지 않습니다.
    private VideoTimelineRequest ResolveEffectRazorRequest(VideoEffect effect, double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var snapped = SnapEnabled && Playhead > effect.Start && Playhead < effect.End
            && Math.Abs((Playhead - time).TotalSeconds) * PixelsPerSecond <= TimeSnapDistance;
        return new("effect-split", effect.Id, snapped ? Playhead : time, PreserveTime: snapped);
    }

    // 짧은 막대에서도 전체 효과 이름과 시작·종료 시각을 툴팁으로 제공합니다.
    private void UpdateEffectToolTip(Point point)
    {
        if (_operation is not null || point.X < HeaderWidth || point.Y < RulerHeight ||
            point.X >= _scroll.ViewportWidth || point.Y >= _scroll.ViewportHeight)
        { _effectToolTip.IsOpen = false; ToolTipService.SetToolTip(_canvas, null); return; }
        var effect = HitEffect((point.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond,
            point.Y + _scroll.VerticalOffset, true);
        if (effect is null) { _effectToolTip.IsOpen = false; ToolTipService.SetToolTip(_canvas, null); return; }
        _effectToolTip.Content = $"{EffectLabel(effect)}\n{FormatTime(effect.Start.TotalSeconds)} – {FormatTime(effect.End.TotalSeconds)}";
        ToolTipService.SetToolTip(_canvas, _effectToolTip);
        _effectToolTip.IsOpen = true;
    }
}
