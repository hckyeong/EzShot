using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    // 탐색기 요청의 대상 창을 복원하고 기존 작업을 보호하며 외부 영상을 엽니다.
    public static async Task OpenExternalFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = _current ??= new VideoEditorWindow();
        window._hiddenForRecording = false;
        window.AppWindow.Show();
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        window.Activate();
        await window.ExecuteExternalFileOpenAsync(filePath, window.ConfirmExternalOpenAsync, true, cancellationToken);
    }

    // 취소가 기본인 확인창으로 현재 편집을 종료할 의사를 확인합니다.
    private async Task<bool> ConfirmExternalOpenAsync(string filePath, CancellationToken token)
    {
        _dialogOpen = true;
        try
        {
            token.ThrowIfCancellationRequested();
            var dialog = CreateExternalOpenDialog(filePath);
            var showing = true;
            var operation = dialog.ShowAsync();
            using var registration = token.Register(() => DispatcherQueue.TryEnqueue(() =>
            {
                if (showing) dialog.Hide();
            }));
            try
            {
                var result = await operation;
                token.ThrowIfCancellationRequested();
                return result == ContentDialogResult.Primary;
            }
            finally { showing = false; }
        }
        finally { _dialogOpen = false; }
    }

    // 실제 표시와 숨김 검사가 동일한 확인 문구와 취소 기본 버튼을 사용합니다.
    private ContentDialog CreateExternalOpenDialog(string filePath) => new()
    {
        XamlRoot = EditorRoot.XamlRoot, RequestedTheme = ElementTheme.Dark,
        Title = "현재 편집을 종료할까요?",
        Content = $"현재 영상 편집을 종료하고 ‘{Path.GetFileName(filePath)}’을 엽니다. 필요한 결과는 먼저 저장·내보내 주세요. 계속하시겠습니까?",
        PrimaryButtonText = "새 파일 열기", CloseButtonText = "취소", DefaultButton = ContentDialogButton.Close
    };

    // 숨김 검사에는 예상 실패를 상태 텍스트로 전달하며 확인 결과를 주입합니다.
    internal Task OpenExternalFileCoreAsync(string filePath, Func<string, Task<bool>> confirm) =>
        ExecuteExternalFileOpenAsync(filePath, (path, _) => confirm(path), false);

    // 저장 성공 뒤 편집기를 교체하고 임시·실패한 네이티브 이력을 확실히 해제합니다.
    private async Task ExecuteExternalFileOpenAsync(string filePath, Func<string, CancellationToken, Task<bool>> confirm, bool propagateErrors, CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = cancellation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            await InitializeAsync().WaitAsync(token);
            token.ThrowIfCancellationRequested();
            while (!_closed && !_closing && (_workspaceBusy || _dialogOpen || _exportCancellation is not null || _deletingAssetId is not null ||
                Timeline.IsInteracting || _placementGesture is not null || _effectGesture is not null ||
                HasActiveCanvasInteraction || _effectTextBox is not null || _effectEyedropper is not null))
                await Task.Delay(50, token);
            token.ThrowIfCancellationRequested();
            if (_closed || _closing) return;
            if (!_ready) throw new InvalidOperationException("영상 작업을 불러오지 못하여 외부 파일을 열 수 없습니다.");
            _workspaceBusy = true;
            _importCancellation = cancellation;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _importFinished = finished;
            var originalEditor = _editor;
            EditorInputBlocker? inputBlocker = null;
            VideoTimelineEditor? replacement = null;
            var wasPlaying = _player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
            var wantedPlayback = _playRequested;
            var resumeVersion = _resumePreviewVersion;
            var qualityResume = _qualityResumeWanted;
            CancelPlaybackStart();
            _resumePreviewVersion = -1;
            _qualityResumeWanted = false;
            _player.Pause();
            try
            {
                if (_editor.Project.HasContent && !await confirm(filePath, token)) return;
                token.ThrowIfCancellationRequested();
                if (_closed || _closing) return;
                inputBlocker = new EditorInputBlocker(EditorRoot);
                _importer ??= new(_library, ReadExternalAssetAsync);
                var asset = await _importer.PrepareAsync(filePath, token);
                var size = await GetDisplaySizeAsync(asset);
                token.ThrowIfCancellationRequested();
                using var candidate = new VideoTimelineEditor(VideoTimelineProject.Create());
                candidate.SetSettings(new(asset.Width, asset.Height, asset.FrameRateNumerator, asset.FrameRateDenominator));
                candidate.Insert(asset.Id, asset.Duration, TimeSpan.Zero, size.Width, size.Height, 0, 0, name: asset.Name);
                VideoTimelineMediaService.ValidateCanvasSize(candidate.Project.CanvasBounds.Width, candidate.Project.CanvasBounds.Height);
                replacement = new VideoTimelineEditor(candidate.Project);
                await _saveGate.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (_closed || _closing) return;
                    if (_editor.Project.HasContent)
                        await new VideoProjectStore(Path.Combine(_workspaceRoot, "Projects", $"{_editor.Project.ProjectId:N}.json"))
                            .SaveAsync(_editor.Project, token);
                    token.ThrowIfCancellationRequested();
                    await _library.CommitExternalOpenAsync(asset, ct => _projectStore.SaveAsync(replacement.Project, ct), token);
                    ReplaceEditor(replacement);
                    _revision++;
                    _savedRevision = _revision;
                }
                finally { _saveGate.Release(); }
                _player.Pause();
                CancelEffectInteraction(); CancelEffectEyedropper(); CancelPlacementInteraction();
                _selectedEffectId = null; _effectTool = null; _sourceAsset = null; _showingSource = false;
                Timeline.CancelInteraction(); Timeline.Selection.Clear();
                _timelineSelectionHistory.Clear(); _timelineClipboard.Clear(); _previewFrameCache.Clear();
                _selectedClip = _editor.Project.Clips[0].Id;
                ReloadAssetList();
                VideoList.SelectedItem = _items.FirstOrDefault(item => item.Asset.Id == asset.Id);
                RefreshEditor(); UpdateVideoLayout(); EditorRoot.UpdateLayout(); FitComposition();
                await RebuildProgramAsync();
                if (!_closed && !_closing) Timeline.FitToContent();
            }
            finally
            {
                inputBlocker?.Dispose();
                if (replacement is not null && !ReferenceEquals(_editor, replacement)) replacement.Dispose();
                if (!_closed)
                {
                    if (!ReferenceEquals(_editor, originalEditor)) RefreshEditor();
                    if (!_closing && !cancellationToken.IsCancellationRequested && ReferenceEquals(_editor, originalEditor))
                    {
                        _resumePreviewVersion = resumeVersion;
                        _qualityResumeWanted = qualityResume;
                        if (wasPlaying) _player.Play();
                        else if (wantedPlayback)
                        {
                            if (_previewReady) StartPreparedPlayback();
                            else _playRequested = true;
                        }
                    }
                }
                _workspaceBusy = false;
                _importCancellation = null;
                finished.TrySetResult();
                _importFinished = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (propagateErrors) throw; ShowOperationError(error); }
    }
}
