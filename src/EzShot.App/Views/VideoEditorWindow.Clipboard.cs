using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private IVideoTimelineClipboard _timelineClipboard = new VideoTimelineClipboardService();

    // 타임라인은 선택 조각만, 캔버스 복수 선택은 현재 강조된 각 영상 조각만 반환합니다.
    private (Guid[] clips, Guid[] effects) ClipboardSelectionIds()
    {
        if (UsesTimelineSelection) return (Timeline.Selection.SelectedClipIds.ToArray(), Timeline.Selection.SelectedEffectIds.ToArray());
        if (_selectedEffectId is { } effect && SelectedEffect() is not null) return ([], [effect]);
        if (HasMultiplePlacementSelection)
            return (VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead)
                .Where(clip => _selectedPlacementIds.Contains(clip.PlacementId)).Select(clip => clip.Id).ToArray(), []);
        return (_selectedClip is { } id && _editor.Project.Clips.Any(clip => clip.Id == id) ? [id] : [], []);
    }

    // 메뉴와 단축키가 동일한 편집 보호 조건을 사용하도록 확인합니다.
    private bool CanUseTimelineClipboard() => _ready && !_closed && !_closing && !_workspaceBusy && !_dialogOpen &&
        !_showingSource && !Timeline.IsInteracting && _placementGesture is null && _effectGesture is null &&
        _effectTextBox is null && _marqueeStart is null && _panStart is null && !_placementReleasePending &&
        _draggedAsset is null;

    // 메뉴를 열 때 현재 조각 선택과 창에 보관된 복사본에 맞춰 항목을 활성화합니다.
    private void TimelineEditMenu_Opening(object sender, object e)
    {
        var ids = ClipboardSelectionIds();
        CopyTimelineItem.IsEnabled = CutTimelineItem.IsEnabled = CanUseTimelineClipboard() && (ids.clips.Length + ids.effects.Length > 0);
        PasteTimelineItem.IsEnabled = CanUseTimelineClipboard() && _timelineClipboard.HasSelection;
    }

    // 편집 메뉴의 명령을 단축키와 같은 복사·잘라내기·붙여넣기 경로로 전달합니다.
    private async void TimelineClipboard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string action }) await ExecuteTimelineClipboardAsync(action);
    }

    // 복사 성공 뒤 잘라내며 붙여넣기 검증에 사용한 임시 네이티브 이력은 해제합니다.
    private async Task ExecuteTimelineClipboardAsync(string action)
    {
        if (!CanUseTimelineClipboard()) return;
        RefreshTimelineSelection();
        _workspaceBusy = true;
        try
        {
            if (action is "copy" or "cut")
            {
                var ids = ClipboardSelectionIds();
                var selection = _editor.CopySelection(ids.clips, ids.effects);
                if (selection is null) return;
                _timelineClipboard.SetSelection(selection);
                if (action == "cut")
                {
                    var changed = _editor.RemoveSelection(ids.clips, ids.effects);
                    _selectedEffectId = null; ClearPlacementSelection();
                    await CommitChangeAsync(changed);
                }
                StatusText.Text = action == "copy" ? "선택 조각을 복사했습니다. Ctrl+V로 현재 시간에 붙여넣습니다."
                    : "선택 조각을 잘라냈습니다. Ctrl+V로 붙여넣기 · Ctrl+Z로 실행 취소";
            }
            else if (action == "paste")
            {
                var selection = await _timelineClipboard.GetSelectionAsync();
                if (_closed || _closing) return;
                if (selection is null) { StatusText.Text = "이 편집창에서 복사한 영상·효과 조각이 없습니다."; return; }
                if (selection.AssetIds.Any(id => FindAsset(id) is not { } asset ||
                    (asset.Ownership == EzShot.Core.VideoLibrary.VideoAssetOwnership.External && asset.RemovedFromLibrary) || !VideoLibraryStore.IsAvailable(asset)))
                { StatusText.Text = "복사한 영상이 목록에서 제거되었거나 원본을 찾을 수 없어 붙여넣지 않았습니다."; return; }
                var before = _editor.Project;
                using var candidate = new VideoTimelineEditor(before);
                candidate.PasteSelection(selection, before.Playhead);
                EzShot.Infrastructure.VideoEditing.VideoTimelineMediaService.ValidateCanvasSize(candidate.Project.CanvasBounds.Width, candidate.Project.CanvasBounds.Height);
                var changed = _editor.PasteSelection(selection, before.Playhead);
                var addedClips = _editor.Project.Clips.Where(clip => !before.Clips.Any(previous => previous.Id == clip.Id)).ToArray();
                var addedEffects = _editor.Project.Effects.Where(effect => !before.Effects.Any(previous => previous.Id == effect.Id)).ToArray();
                CancelEffectInteraction(); _effectTool = null; ClearPlacementSelection();
                _selectedEffectId = addedEffects.LastOrDefault()?.Id;
                _selectedClip = addedClips.LastOrDefault()?.Id;
                _selectedPlacementIds.UnionWith(addedClips.Select(clip => clip.PlacementId));
                Timeline.Selection.Replace(addedClips.Select(c => c.Id), addedEffects.Select(e => e.Id));
                _timelineSelectionFocus = true; _canvasSelectionFocus = false;
                await CommitChangeAsync(changed);
                Timeline.SetTimelineSelection(Timeline.Selection.SelectedClipIds.ToArray(), Timeline.Selection.SelectedEffectIds.ToArray());
                StatusText.Text = "현재 시간의 새 레이어에 붙여넣었습니다. Ctrl+Z로 실행 취소";
            }
        }
        catch (Exception ex) { ShowOperationError(ex); }
        finally { _workspaceBusy = false; RefreshEditor(); }
    }
}
