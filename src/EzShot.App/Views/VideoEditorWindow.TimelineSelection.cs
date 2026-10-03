using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private bool _timelineSelectionFocus;
    private readonly Dictionary<long, TimelineSelectionSnapshot> _timelineSelectionHistory = [];

    // 편집 이력별 선택만 보관하고 코어에서 폐기한 분기의 기록은 함께 해제합니다.
    private void RefreshTimelineSelection()
    {
        Timeline.Selection.Prune(_editor.Project.Clips.Select(c => c.Id), _editor.Project.Effects.Select(e => e.Id));
        var retained = _editor.RetainedHistoryIds;
        foreach (var id in _timelineSelectionHistory.Keys.Where(id => !retained.Contains(id)).ToArray())
            _timelineSelectionHistory.Remove(id);
        if (UsesTimelineSelection) _timelineSelectionHistory[_editor.CurrentHistoryId] = Timeline.Selection.Capture();
        else
        {
            var ids = ClipboardSelectionIds();
            _timelineSelectionHistory[_editor.CurrentHistoryId] = new(ids.clips, ids.effects, null, null);
        }
    }

    // 시간축 명령의 입력 범위를 캔버스 선택과 분리합니다.
    private bool UsesTimelineSelection => _timelineSelectionFocus && !_canvasSelectionFocus;

    // 영상 숫자 입력은 현재 시간축의 영상 조각 식별자만 고정합니다.
    private Guid[] ClipPropertySelectionIds() => UsesTimelineSelection
        ? Timeline.Selection.SelectedClipIds.ToArray()
        : HasMultiplePlacementSelection ? [] : _selectedClip is { } id ? [id] : [];

    // 시간축에서 발생한 선택 변경은 속성 표시만 갱신합니다.
    private void HandleTimelineSelection()
    {
        _timelineSelectionFocus = true;
        _canvasSelectionFocus = false;
        RefreshTimelineSelection();
        _selectedEffectId = Timeline.Selection.SelectedClipIds.Count == 0 && Timeline.Selection.SelectedEffectIds.Count == 1
            ? Timeline.Selection.SelectedEffectIds.First() : null;
        if (SelectedEffect() is { } effect) _effectStyle = effect.Style;
        RefreshEffects();
        RefreshClipSpeed();
    }

    // 전체 선택 단축키는 시간축에 포커스가 있을 때만 영상·효과 조각을 선택합니다.
    private bool SelectAllTimelineItems(DependencyObject? focused)
    {
        if (!IsInside(focused, Timeline)) return false;
        Timeline.SetTimelineSelection(_editor.Project.Clips.Select(c => c.Id), _editor.Project.Effects.Select(e => e.Id));
        HandleTimelineSelection();
        return true;
    }

    // 분할된 오른쪽 조각도 선택에 포함하여 한 번의 편집으로 확정합니다.
    private bool SplitSelectedTimelineItems()
    {
        var ids = ClipboardSelectionIds();
        var before = _editor.Project;
        var changed = _editor.SplitSelection(ids.clips, ids.effects, before.Playhead);
        if (changed && UsesTimelineSelection)
            Timeline.Selection.Union(_editor.Project.Clips.Where(c => !before.Clips.Any(old => old.Id == c.Id)).Select(c => c.Id),
                _editor.Project.Effects.Where(e => !before.Effects.Any(old => old.Id == e.Id)).Select(e => e.Id));
        return changed;
    }

    // 이력의 선택·주 선택을 복원하고 시간축 영역의 효과 속성도 같은 대상으로 갱신합니다.
    private bool RestoreTimelineHistory(bool redo)
    {
        RefreshTimelineSelection();
        var changed = redo ? _editor.Redo() : _editor.Undo();
        if (!changed) return false;
        if (_timelineSelectionHistory.TryGetValue(_editor.CurrentHistoryId, out var state)) Timeline.Selection.Restore(state);
        Timeline.Selection.Prune(_editor.Project.Clips.Select(c => c.Id), _editor.Project.Effects.Select(e => e.Id));
        if (UsesTimelineSelection) HandleTimelineSelection();
        return true;
    }
}
