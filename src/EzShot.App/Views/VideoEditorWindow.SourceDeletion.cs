using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    // 캡처 원본·연결 편집의 영구 삭제 범위를 설명하고 취소를 기본 선택으로 둡니다.
    private async Task<bool> ConfirmCapturedSourceDeletionAsync(string message)
    {
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = EditorRoot.XamlRoot, RequestedTheme = ElementTheme.Dark,
                Title = "캡처 원본 삭제", Content = message,
                PrimaryButtonText = "원본과 연결 클립 삭제", CloseButtonText = "취소",
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _dialogOpen = false; }
    }

    // 목록·연결 편집을 함께 정리하되 원본 파일은 확인된 캡처만 삭제합니다.
    private async Task DeleteSelectedAssetsWithConfirmationAsync(Func<string, Task<bool>> confirm)
    {
        if (!_ready || _closed || _workspaceBusy || _closing || _dialogOpen || Timeline.IsInteracting || _draggedAsset is not null) return;
        var selected = VideoList.SelectedItems.OfType<VideoAssetListItem>().ToHashSet();
        var items = _items.Where(selected.Contains).ToArray();
        if (items.Length == 0) return;
        if (_exportCancellation is not null) { StatusText.Text = "내보내기를 마친 뒤 원본을 삭제해 주세요."; return; }
        var captures = items.Where(item => item.Asset.Ownership == VideoAssetOwnership.Managed).ToArray();
        var previousIndex = VideoList.SelectedIndex;
        var removed = 0;
        var deleted = 0;
        var stopped = false;
        var confirmed = false;
        var errors = new List<string>();
        _workspaceBusy = true;
        try
        {
            if (captures.Length > 0)
            {
                var message = $"캡처 영상 {captures.Length}개의 임시 원본과 연결 오디오를 영구 삭제합니다.\n" +
                    "이 원본을 사용하는 타임라인·보관 프로젝트의 클립과 실행 취소/다시 실행 기록의 해당 클립도 삭제됩니다. 이 삭제는 되돌릴 수 없습니다.\n\n" +
                    string.Join("\n", captures.Take(6).Select(item => item.Asset.Name)) +
                    (captures.Length > 6 ? $"\n외 {captures.Length - 6}개" : "") +
                    (items.Length > captures.Length ? $"\n\n가져온 영상 {items.Length - captures.Length}개도 목록과 연결 편집 클립에서 제거합니다. 가져온 원본 파일은 유지합니다." : "");
                if (!await confirm(message) || _closed || _closing) return;
                confirmed = true;
            }
            else confirmed = true;

            stopped = true;
            await StopPreviewForSourceDeletionAsync();

            foreach (var item in items)
            {
                if (_closed || _closing) break;
                try
                {
                    var changed = false;
                    if (item.Asset.Ownership == VideoAssetOwnership.External)
                        changed = await _library.RemoveExternalFromLibraryAsync(item.Asset.Id, _lifetime.Token);
                    else
                    {
                        _deletingAssetId = item.Asset.Id;
                        await _thumbnailGate.WaitAsync(_lifetime.Token);
                        try { changed = await _library.DeleteCapturedSourceAsync(item.Asset.Id, _lifetime.Token); }
                        finally { _thumbnailGate.Release(); }
                        if (changed) deleted++;
                    }
                    if (changed) { _previewFrameCache.InvalidateSource(item.Asset.Id); item.Thumbnail = null; removed++; }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                { errors.Add($"{item.Asset.Name}: {error.Message}"); }
            }
        }
        catch (Exception error) { errors.Add(error.Message); }
        finally
        {
            try
            {
                if (confirmed && !_closed)
                {
                    var removedIds = _library.RemovedTimelineSourceIds;
                    if (_sourceAsset is { } source && removedIds.Contains(source))
                    { _sourceAsset = null; _sourcePosition = TimeSpan.Zero; }
                    if (_editor.ForgetAssets(removedIds))
                    {
                        _revision++;
                        _timelineSelectionHistory.Clear();
                        RefreshEditor();
                        await SaveProjectAsync();
                    }
                    if (removedIds.Count > 0) errors.AddRange(await PruneRemovedSourcesFromArchivesAsync(removedIds));
                }
            }
            catch (Exception error) { errors.Add(error.Message); }
            finally
            {
                try
                {
                    if (confirmed && !_closed)
                    {
                        ReloadAssetList();
                        if (removed > 0 && VideoList.SelectedItems.Count == 0)
                            VideoList.SelectedIndex = Math.Min(previousIndex, _items.Count - 1);
                    }
                    if (stopped && !_closed) await RebuildProgramAsync();
                }
                catch (Exception error) { errors.Add(error.Message); }
                _deletingAssetId = null;
                _workspaceBusy = false;
            }
        }
        if (!_closed && (confirmed || errors.Count > 0))
            StatusText.Text = $"목록 {removed}개와 연결 클립 정리 · 캡처 원본 {deleted}개 영구 삭제. 가져온 원본 파일은 유지됩니다." +
                (errors.Count == 0 ? "" : "\n완료하지 못한 작업: " + string.Join("\n", errors));
    }

    // 미리보기·효과 렌더를 종료한 뒤 목록 제외·클립 제거와 캡처 원본 삭제를 진행합니다.
    private async Task StopPreviewForSourceDeletionAsync()
    {
        CancelEffectInteraction(); CancelEffectEyedropper(); CancelPlacementInteraction(); CancelTrimPreview();
        _previewCancellation?.Cancel();
        _previewCompletion?.TrySetCanceled();
        _previewVersion++;
        _previewReady = false;
        DisposeStillPreview();
        _player.Pause(); _player.Source = null;
        PlayButton.Content = "재생";
        ReleasePreviewResources();
        try
        {
            await Task.WhenAll(_sourcePreviewTask, _programPreviewTask, _previewReleaseTask, _stillRequestTask,
                _playbackStartTask, _effectDraftTask, _interactionReleaseTask, _effectSampleTask);
        }
        catch (OperationCanceledException) { /* 삭제를 위해 취소한 미리보기의 자원 반환은 모두 기다립니다. */ }
        _interactionSources?.Dispose(); _interactionSources = null;
    }

    // 목록 제외·원본 삭제 기록을 보관 프로젝트에도 적용하고 저장 실패는 다음 열기에서 재처리합니다.
    private async Task<List<string>> PruneRemovedSourcesFromArchivesAsync(IReadOnlySet<Guid> removedIds)
    {
        var errors = new List<string>();
        var archive = Path.Combine(_workspaceRoot, "Projects");
        if (removedIds.Count == 0 || !Directory.Exists(archive)) return errors;
        foreach (var path in Directory.EnumerateFiles(archive, "*.json"))
        {
            try
            {
                var store = new VideoProjectStore(path);
                var original = await store.LoadAsync(_lifetime.Token);
                if (original is null) continue;
                var cleaned = VideoTimelineEditor.WithoutAssets(original, removedIds);
                if (!ReferenceEquals(original, cleaned)) await store.SaveAsync(cleaned, _lifetime.Token);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { errors.Add($"보관 프로젝트 {Path.GetFileName(path)}: {error.Message}"); }
        }
        return errors;
    }
}
