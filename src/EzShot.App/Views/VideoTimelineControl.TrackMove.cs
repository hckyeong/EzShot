using EzShot.Core.VideoEditing;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private Guid? _moveTargetTrackId;
    private int? _moveTrackInsertionIndex;

    // 행 내부는 기존 트랙, 행 경계의 6 DIP와 위아래 바깥은 새 트랙 삽입 위치로 판정합니다.
    private void UpdateMoveTrackTarget()
    {
        var count = _project.Tracks.Count;
        if (count == 0) return;
        var y = _pointerPoint.Y + _scroll.VerticalOffset - RulerHeight;
        var boundary = _rows.NearestBoundary(y);
        if (y <= 0 || y >= _rows.Height || Math.Abs(y - _rows.Top(boundary)) <= 6)
        {
            _moveTargetTrackId = null;
            _moveTrackInsertionIndex = count - boundary;
        }
        else
        {
            var row = Math.Clamp(_rows.Hit(y), 0, count - 1);
            _moveTargetTrackId = _project.Tracks[count - 1 - row].Id;
            _moveTrackInsertionIndex = null;
        }
    }

    // 드래그를 놓을 때 미리보기와 같은 시각·목적 트랙을 갖는 단일 요청을 생성합니다.
    private VideoTimelineRequest? CreateClipDragRequest()
    {
        if (!_dragging || _pressedClip is not { } clip || _operation is not ("move" or "trim-start" or "trim-end")) return null;
        return _operation == "move"
            ? new("move", clip.Id, TimeSpan.FromSeconds(_target), _moveTrackInsertionIndex, TargetTrackId: _moveTargetTrackId)
            : new(_operation, clip.Id, TrimSourceAtTarget(clip, _operation, _target));
    }
}
