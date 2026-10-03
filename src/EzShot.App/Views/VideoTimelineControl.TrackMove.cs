using EzShot.Core.VideoEditing;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private Guid? _moveTargetTrackId;
    private int? _moveTrackInsertionIndex;
    private double _layerDragCoordinateOffset;
    private bool _layerDragAnchorPending;
    private double _layerDragMinimumHeight;

    // 기존 클립 이동과 새 소스 삽입 모두 영상 행 내부는 기존 트랙, 효과 행·경계는 새 레이어로 판정합니다.
    private void UpdateMoveTrackTarget()
    {
        if (_effectsCollapsed && _pressedClip is { } original)
        {
            _moveTargetTrackId = original.TrackId;
            _moveTrackInsertionIndex = null;
            return;
        }
        var y = LayerDragY();
        var boundary = _rows.NearestBoundary(y);
        var row = _rows.Hit(y);
        if (row < 0 || _rows.Items[row].Kind != VideoTimelineRowKind.Video || Math.Abs(y - _rows.Top(boundary)) <= 6)
        {
            _moveTargetTrackId = null;
            _moveTrackInsertionIndex = _rows.LayerBoundary(boundary);
        }
        else
        {
            _moveTargetTrackId = _rows.Items[row].TrackId;
            _moveTrackInsertionIndex = null;
        }
    }

    // 드래그를 놓을 때 미리보기와 같은 시각·목적 트랙을 갖는 단일 요청을 생성합니다.
    private VideoTimelineRequest? CreateClipDragRequest()
    {
        if (_pointerPoint.Y + _scroll.VerticalOffset < RulerHeight + _rows.Top(0)) return null;
        if (!_dragging || _pressedClip is not { } clip || _operation is not ("move" or "trim-start" or "trim-end")) return null;
        return _operation == "move"
            ? new("move", clip.Id, TimeSpan.FromSeconds(_target), _project.EffectTracks.Count == 0 ? _moveTrackInsertionIndex : null,
                TargetTrackId: _moveTargetTrackId, LayerIndex: _moveTrackInsertionIndex is { } index
                    ? AdjustLayerInsertion(index, clip.TrackId, _project.Clips.Count(item => item.TrackId == clip.TrackId) == 1) : null)
            : new(_operation, clip.Id, TrimSourceAtTarget(clip, _operation, _target));
    }

    // 새 소스를 놓을 영상 트랙 또는 레이어 경계와 안내한 시각을 하나의 요청으로 고정합니다.
    private VideoTimelineRequest? CreateAssetInsertRequest()
    {
        if (!_dragging || _assetDrag is not { } asset || _pointerPoint.Y + _scroll.VerticalOffset < RulerHeight + _rows.Top(0)) return null;
        return new("insert", asset, TimeSpan.FromSeconds(_target), TargetTrackId: _moveTargetTrackId, LayerIndex: _moveTrackInsertionIndex);
    }

    // 원본 단독 트랙이 사라지는 이동에서는 제거 이후의 글로벌 삽입 위치로 보정합니다.
    private int AdjustLayerInsertion(int index, Guid trackId, bool removesTrack)
    {
        var old = _project.LayerOrder.ToList().IndexOf(trackId);
        return Math.Clamp(index - (removesTrack && old >= 0 && old < index ? 1 : 0), 0,
            _project.LayerOrder.Count - (removesTrack ? 1 : 0));
    }

    // 가로 이동은 접힌 원본 행을 유지하고 상하 6 DIP 이동에서만 원본 행 좌표를 보정하며 펼칩니다.
    private void ExpandEffectsForDrag()
    {
        if (!_effectsCollapsed || (_assetDrag is null && _operation is not ("move" or "effect-move" or "group-move" or "reorder-layer"))) return;
        if (_assetDrag is null && Math.Abs(_pointerPoint.Y - _pressPoint.Y) < 6) return;
        var source = _pressedClip?.TrackId ?? _pressedEffect?.TrackId ?? _pressedTrack;
        var previousRow = _pressedEffect is not null ? _rows.FindTrack(Guid.Empty) : source is { } id ? _rows.FindTrack(id) : -1;
        var previousTop = previousRow >= 0 ? _rows.Top(previousRow) : 0;
        _effectsCollapsed = false;
        RebuildRows();
        if (source is { } trackId && previousRow >= 0 && _rows.FindTrack(trackId) is var row && row >= 0)
        {
            _layerDragCoordinateOffset += _rows.Top(row) - previousTop;
            _pendingVerticalOffset = _scroll.VerticalOffset + _layerDragCoordinateOffset;
            _layerDragMinimumHeight = _pendingVerticalOffset.Value + _scroll.ViewportHeight;
            _layerDragAnchorPending = true;
            _scroll.InvalidateMeasure();
        }
        EffectsCollapsedChanged?.Invoke(this, EventArgs.Empty);
    }

    // 펼치면서 추가된 행 높이를 보정하고 이후 포인터 이동과 세로 스크롤은 그대로 반영합니다.
    private double LayerDragY() => _pointerPoint.Y + _scroll.VerticalOffset - RulerHeight + _layerDragCoordinateOffset;

    // 영상과 효과 헤더를 동일한 혼합 레이어 재정렬 요청으로 변환합니다.
    private VideoTimelineRequest? CreateLayerReorderRequest()
    {
        if (!_dragging || _effectsCollapsed || _operation != "reorder-layer" || _pressedTrack is not { } id) return null;
        if (_pointerPoint.Y + _scroll.VerticalOffset < RulerHeight) return null;
        var oldIndex = _project.LayerOrder.ToList().IndexOf(id);
        return new("reorder-layer", id, TimeSpan.Zero,
            LayerIndex: Math.Clamp(_targetTrackIndex > oldIndex ? _targetTrackIndex - 1 : _targetTrackIndex, 0, _project.LayerOrder.Count - 1));
    }
}
