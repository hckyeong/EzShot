using System.Collections.ObjectModel;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow : Window
{
    private static VideoEditorWindow? _current;
    private readonly VideoLibraryStore _library;
    private readonly VideoProjectStore _projectStore;
    private readonly VideoTimelineMediaService _media;
    private readonly string _workspaceRoot;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly VideoPreviewMemoryController _previewMemoryController = VideoPreviewMemoryController.Shared;
    private readonly IDisposable _previewMemoryWindow;
    private Task _previewCleanupTask = Task.CompletedTask;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly ObservableCollection<VideoAssetListItem> _items = [];
    private VideoTimelineEditor _editor = new(VideoTimelineProject.Create());
    private Guid? _selectedClip;
    private Guid? _sourceAsset;
    private Task? _initialization;
    private bool _ready;
    private bool _closing;
    private bool _closed;
    private bool _allowClose;
    private bool _dialogOpen;
    private bool _workspaceBusy;
    private bool _hiddenForRecording;
    private long _revision;
    private long _savedRevision = -1;
    private readonly WindowStateController? _windowState;
    private readonly bool _rememberPreferences;

    // 영상 작업에만 사용하는 보관소와 UI를 구성하며 생성 시 창을 활성화하지 않습니다.
    // 편집창은 외부 실행 파일 경로 없이 Rust 영상 서비스를 연결합니다.
    public VideoEditorWindow(string? workspaceRoot = null)
    {
        InitializeComponent();
        _workspaceRoot = workspaceRoot ?? AppServices.VideoWorkspaceDirectory;
        _library = workspaceRoot is null ? AppServices.VideoLibrary : new VideoLibraryStore(Path.Combine(workspaceRoot, "MediaLibrary"));
        _projectStore = new VideoProjectStore(Path.Combine(_workspaceRoot, "current-project.json"));
        _media = new VideoTimelineMediaService(Path.Combine(_workspaceRoot, "Cache"),
            EzShot.ImageEditing.ShareX.Rendering.ShareXSceneRenderer.WriteVideoEffectPng,
            EzShot.ImageEditing.ShareX.Rendering.ShareXSceneRenderer.RenderVideoEffectPixels,
            VideoPreviewMemoryBudget.Managed.ReserveAsync);
        AppWindow.Resize(WindowSizingPolicy.GetImageEditorWindowSize(AppWindow));
        _rememberPreferences = workspaceRoot is null && AppServices.SettingsLoaded;
        if (_rememberPreferences)
        {
            _windowState = new WindowStateController(this, "VideoEditor");
            _preferredTimelineHeight = AppServices.Preferences.TimelineHeight;
            _groupPreserveAspect = AppServices.Preferences.PreserveAspect;
            _effectStyle = AppServices.Preferences.VideoStyle;
            Timeline.SnapEnabled = AppServices.Preferences.Snap;
            SnapButton.IsChecked = Timeline.SnapEnabled;
        }
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = false;
        VideoList.ItemsSource = _items;
        Timeline.AssetName = id => FindAsset(id)?.Name ?? "원본 없음";
        Timeline.AssetDuration = id => FindAsset(id)?.Duration;
        Timeline.AssetHasAudio = id => FindAsset(id)?.AudioKind is VideoAudioKind.Embedded or VideoAudioKind.Sidecar;
        Timeline.Requested += Timeline_Requested;
        Timeline.ExternalDropRequested = ImportTimelineDataAsync;
        Timeline.SeekInteractionChanged += Timeline_SeekInteractionChanged;
        Timeline.TrimPreviewRequested += Timeline_TrimPreviewRequested;
        Timeline.ZoomChanged += Timeline_ZoomChanged;
        EditorRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorRoot_KeyDown), true);
        EditorRoot.PreviewKeyDown += EditorRoot_PreviewKeyDown;
        AppWindow.Closing += AppWindow_Closing;
        Closed += Window_Closed;
        InitializePlayer();
        _previewMemoryWindow = _previewMemoryController.RegisterWindow();
        InitializeMemoryBudget(workspaceRoot is null);
        InitializePreviewQuality(workspaceRoot is null);
        InitializePreviewFrameRate(workspaceRoot is null);
        InitializeClipSpeed();
        InitializeTimelineVisuals();
        InitializeComposition();
        InitializeEffects();
        RefreshEditor();
    }

    // 창을 먼저 표시하고 목록·현재 프레임·오디오는 추적 가능한 비동기 작업으로 준비합니다.
    public static async Task ShowAsync(Guid? assetId = null, bool insertIntoEmptyTimeline = false)
    {
        var window = _current ??= new VideoEditorWindow();
        window.Activate();
        window.AppWindow.Show();
        try { await window.PrepareToShowAsync(assetId, insertIntoEmptyTimeline); }
        catch (OperationCanceledException) when (window._closed) { }
    }

    // 캡처로 진입한 빈 타임라인만 0초부터 채우고 기존 편집과 일반 열기 동작은 유지합니다.
    private async Task PrepareToShowAsync(Guid? assetId, bool insertIntoEmptyTimeline)
    {
        await InitializeAsync();
        if (_closed || _closing) return;
        ReloadAssetList();
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen ||
            assetId is not { } id || _editor.Project.HasContent) return;
        if (insertIntoEmptyTimeline) await InsertVideoAsync(id, TimeSpan.Zero);
        else await ShowSourceAsync(id);
    }

    // 초기 목록과 마지막 프로젝트를 불러오며 실패한 파일을 빈 프로젝트로 덮지 않습니다.
    public Task InitializeAsync() => _initialization ??= LoadWorkspaceAsync();

    // 삭제 기록을 반영해 작업을 복원하고 초기 임시 편집기의 네이티브 이력을 해제합니다.
    private async Task LoadWorkspaceAsync()
    {
        try
        {
            await _library.LoadAsync(_lifetime.Token);
            var project = await _projectStore.LoadAsync(_lifetime.Token);
            var removedIds = _library.RemovedTimelineSourceIds;
            if (project is not null && removedIds.Count > 0)
            {
                var cleaned = VideoTimelineEditor.WithoutAssets(project, removedIds);
                if (!ReferenceEquals(project, cleaned)) await _projectStore.SaveAsync(cleaned, _lifetime.Token);
                project = cleaned;
            }
            _lifetime.Token.ThrowIfCancellationRequested();
            ReplaceEditor(new VideoTimelineEditor(project ?? VideoTimelineProject.Create()));
            _ready = true;
            _savedRevision = _revision;
            ReloadAssetList();
            RefreshEditor();
            StatusText.Text = "목록의 영상을 타임라인으로 끌어 놓으세요. 편집은 자동 저장됩니다.";
            if (_editor.Project.HasContent)
            {
                Timeline.FitToContent();
                await RebuildProgramAsync();
            }
            var cleanupErrors = await PruneRemovedSourcesFromArchivesAsync(removedIds);
            if (cleanupErrors.Count > 0) StatusText.Text = string.Join("\n", cleanupErrors);
        }
        catch (OperationCanceledException) when (_closed || _lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StatusText.Text = $"영상 작업을 불러오지 못했습니다. 기존 파일은 보존했습니다. {ex.Message}";
            ExportButton.IsEnabled = false;
        }
    }

    // 개별 컷과 현재 활성 복수 선택, 효과·배속·편집 상태를 함께 화면에 반영합니다.
    private void RefreshEditor()
    {
        SyncPlacementSelection();
        RefreshTimelineSelection();
        Timeline.SetProject(_editor.Project, _selectedClip);
        Timeline.SetSelectedPlacementIds(SelectedPlacementIds, _selectedClip);
        QueueTimelineVisuals();
        UndoButton.IsEnabled = _ready && _editor.CanUndo;
        RedoButton.IsEnabled = _ready && _editor.CanRedo;
        ExportButton.IsEnabled = _ready && _editor.Project.HasContent && _exportCancellation is null;
        RefreshEffects();
        RefreshClipSpeed();
        UpdateTimeText();
        RefreshComposition();
    }

    // 확정 한 건의 저장과 미리보기를 함께 시작해 파일 저장이 현재 프레임 표시를 막지 않게 합니다.
    private async Task CommitChangeAsync(bool changed)
    {
        if (!changed || _closed) return;
        _revision++;
        _player.Pause();
        RefreshEditor();
        await Task.WhenAll(RebuildProgramAsync(), SaveProjectAsync());
    }

    // 저장 요청을 직렬화하고 가장 최신 프로젝트 스냅샷으로 파일을 교체합니다.
    private async Task SaveProjectAsync()
    {
        if (!_ready || _closed) return;
        await _saveGate.WaitAsync();
        try
        {
            var revision = _revision;
            await _projectStore.SaveAsync(_editor.Project, CancellationToken.None);
            _savedRevision = revision;
            if (!_closed && _exportCancellation is null) StatusText.Text = $"자동 저장됨 · {_editor.Project.Clips.Count}개 클립 · {_editor.Project.Effects.Count}개 효과 · {VideoTimelineControl.FormatTime(_editor.Duration.TotalSeconds)}";
        }
        finally { _saveGate.Release(); }
    }

    // 선택은 현재 시각을 유지하고 명시적인 탐색과 편집 요청만 해당 동작으로 연결합니다.
    private async void Timeline_Requested(object? sender, VideoTimelineRequest request)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        try
        {
            if (request.Action == "selection") { HandleTimelineSelection(); return; }
            if (request.Action == "group-move")
            {
                await RunEditAsync(() => _editor.MoveSelection(Timeline.Selection.SelectedClipIds, Timeline.Selection.SelectedEffectIds, request.Time, request.TrackIndex ?? 0));
                if (request.PreserveTime) StatusText.Text = "영상·효과 혼합 선택은 가로로만 이동합니다.";
                return;
            }
            if (request.Action.StartsWith("effect-", StringComparison.Ordinal)) { await HandleEffectTimelineRequestAsync(request); return; }
            if (request.Action == "select")
            {
                CancelEffectInteraction(); _selectedEffectId = null; _effectTool = null;
                _selectedClip = request.Id;
                SyncPlacementSelection(true);
                RefreshEditor();
                if (_showingSource) await RebuildProgramAsync();
                return;
            }
            if (request.Action == "seek") { _timelineSelectionFocus = true; _canvasSelectionFocus = false; await SeekProgramAsync(request.Time); return; }
            var changed = false;
            var clip = _editor.Project.Clips.FirstOrDefault(c => c.Id == request.Id);
            switch (request.Action)
            {
                case "insert":
                    await InsertVideoAsync(request.Id, request.Time, request.TrackIndex, layerIndex: request.LayerIndex, targetTrackId: request.TargetTrackId); return;
                case "move":
                    changed = request.LayerIndex is { } newLayer ? _editor.MoveToNewLayer(request.Id, request.Time, newLayer, request.PreserveTime)
                        : request.TargetTrackId is { } targetTrackId ? _editor.Move(request.Id, request.Time, targetTrackId)
                        : request.TrackIndex is { } insertionIndex ? _editor.MoveToNewTrack(request.Id, request.Time, insertionIndex)
                        : _editor.Move(request.Id, request.Time);
                    break;
                case "split": changed = _editor.Split(request.Time, request.Id == Guid.Empty ? _selectedClip : request.Id, request.PreserveTime); break;
                case "reorder-track": changed = _editor.ReorderTrack(request.Id, request.TrackIndex!.Value); break;
                case "reorder-layer": changed = _editor.ReorderLayer(request.Id, request.LayerIndex!.Value); break;
                case "mute-track": changed = _editor.SetTrackMuted(request.Id, request.IsMuted!.Value); break;
                case "trim-start" when clip is not null:
                    changed = _editor.Trim(clip.Id, request.Time, clip.SourceOut, FindAsset(clip.AssetId)!.Duration); break;
                case "trim-end" when clip is not null:
                    changed = _editor.Trim(clip.Id, clip.SourceIn, request.Time, FindAsset(clip.AssetId)!.Duration); break;
            }
            await CommitChangeAsync(changed);
        }
        catch (Exception ex) { ShowOperationError(ex); RefreshEditor(); }
    }

    // 시간축 확대는 편집 이력에 넣지 않고 화면 상태만 자동 저장합니다.
    private async void Timeline_ZoomChanged(object? sender, double value)
    {
        if (!_ready || _closed) return;
        try { _editor.SetViewState(_editor.Project.Playhead, value); _revision++; await SaveProjectAsync(); }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 선택 도구를 활성화합니다.
    private void SelectTool_Click(object sender, RoutedEventArgs e) => SetRazor(false);
    // 타임라인에서 클릭한 곳을 분할하는 컷 도구를 활성화합니다.
    private void RazorTool_Click(object sender, RoutedEventArgs e) => SetRazor(true);
    // 캔버스 삽입·자르기를 종료하고 선택·컷 도구 상태를 동기화합니다.
    private void SetRazor(bool razor)
    {
        CancelEffectInteraction(); _effectTool = null;
        if (_cropMode) SetCropMode(false);
        Timeline.RazorMode = razor; SelectToolButton.IsChecked = !razor; RazorToolButton.IsChecked = razor;
        RefreshEffects();
    }
    // 경계 스냅의 활성 상태를 변경합니다.
    private void Snap_Click(object sender, RoutedEventArgs e)
    {
        Timeline.SnapEnabled = SnapButton.IsChecked == true;
        var enabled = Timeline.SnapEnabled;
        if (_rememberPreferences) AppServices.ChangePreferences(p => p with { Snap = enabled });
    }
    // 현재 재생 시각 내부에 걸친 선택 영상·효과 조각을 한 번에 분할합니다.
    private async void Split_Click(object sender, RoutedEventArgs e) => await RunEditAsync(SplitSelectedTimelineItems);
    // 현재 입력 영역의 선택 조각을 한 번에 제거하고 원본은 보관합니다.
    private async void DeleteClip_Click(object sender, RoutedEventArgs e)
    {
        var ids = ClipboardSelectionIds();
        await RunEditAsync(() => _editor.RemoveSelection(ids.clips, ids.effects));
    }
    // 편집 명령 한 건을 되돌립니다.
    private async void Undo_Click(object sender, RoutedEventArgs e) => await RunEditAsync(() => RestoreTimelineHistory(false));
    // 되돌린 편집 명령 한 건을 복원합니다.
    private async void Redo_Click(object sender, RoutedEventArgs e) => await RunEditAsync(() => RestoreTimelineHistory(true));
    // UI 편집 명령의 오류가 창을 종료시키지 않도록 처리합니다.
    private async Task RunEditAsync(Func<bool> edit)
    {
        if (!_ready || _closed || _closing || _workspaceBusy) return;
        try { RefreshTimelineSelection(); await CommitChangeAsync(edit()); } catch (Exception ex) { ShowOperationError(ex); }
    }
    // 재생 위치를 기준으로 시간축을 축소합니다.
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.SetZoom(Timeline.PixelsPerSecond / 1.25);
    // 재생 위치를 기준으로 시간축을 확대합니다.
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.SetZoom(Timeline.PixelsPerSecond * 1.25);
    // 소스를 불러온 직후와 같은 전체 맞춤을 명시적인 버튼 요청으로 실행합니다.
    private void FitTimeline_Click(object sender, RoutedEventArgs e) => Timeline.FitToContent();
    // Esc는 효과 조작·도구 해제와 자르기 종료를 우선하고 삭제·방향키는 기존 포커스 순서를 따릅니다.
    private void EditorRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_dialogOpen || _closed || e.Handled) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_effectEyedropper is not null) { CancelEffectEyedropper(); return; }
            if (_effectGesture is not null || _effectTextBox is not null || _effectTool is not null)
            { SelectEffectTool(null); return; }
            if (IsInside(FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject, MemoryBudgetInput))
            { CancelMemoryBudgetInput(); return; }
            if (_placementGesture is not null || _panStart is not null) CancelPlacementInteraction();
            else if (Timeline.IsInteracting) Timeline.CancelInteraction();
            else if (_cropMode) SetCropMode(false);
            else if (Timeline.RazorMode) SetRazor(false);
            else if (!_closing) Close();
            return;
        }
        if (IsVideoShortcutInput(FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject)) return;
        if (TryNudgePlacement(e.Key)) { e.Handled = true; return; }
        if (e.Key == VirtualKey.Delete && !IsInside(FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject, VideoList)) DeleteClip_Click(this, new());
        else if (e.Key == VirtualKey.Left) PreviousFrame_Click(this, new());
        else if (e.Key == VirtualKey.Right) NextFrame_Click(this, new());
        else return;
        e.Handled = true;
    }

    // 닫기 전에 최신 프로젝트를 저장하고 진행 중 출력은 취소 여부를 확인합니다.
    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        await RequestCloseAsync();
    }

    // 프로그램의 닫기 호출도 시스템 닫기와 같은 저장 절차를 통과시킵니다.
    public new void Close() => _ = RequestCloseAsync();

    // 입력 경로와 무관하게 저장을 마친 뒤 네이티브 창을 닫습니다.
    private async Task RequestCloseAsync()
    {
        if (_closed) return;
        if (_closing || _dialogOpen || (_workspaceBusy && _importFinished is null)) return;
        _closing = true;
        try
        {
            if (_importFinished is { } importing)
            {
                _importCancellation?.Cancel();
                await importing.Task;
            }
            Timeline.CancelInteraction();
            _player.Pause();
            if (_exportCancellation is not null)
            {
                var answer = await ShowDialogAsync("출력 중입니다", "내보내기를 취소하고 편집창을 닫을까요?", "출력 취소 후 닫기");
                if (answer != ContentDialogResult.Primary) return;
                _exportCancellation?.Cancel();
                if (_exportTask is not null) await _exportTask;
            }
            await SaveProjectAsync();
            _allowClose = true;
            base.Close();
        }
        catch (Exception ex) { ShowOperationError(ex); }
        finally { _closing = false; }
    }

    // 창이 닫히면 클립보드 참조와 공유 알림을 끊고 비동기 임대 반환 뒤 캐시를 정리합니다.
    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _timelineClipboard.Clear();
        CancelEffectInteraction(); CancelEffectEyedropper(); DisposeEffectProperties();
        DisposeMemoryBudgetUi();
        Closed -= Window_Closed;
        AppWindow.Closing -= AppWindow_Closing;
        EditorRoot.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorRoot_KeyDown));
        EditorRoot.PreviewKeyDown -= EditorRoot_PreviewKeyDown;
        _lifetime.Cancel();
        DisposeStillPreview();
        CancelPlacementInteraction();
        _previewCancellation?.Cancel();
        _previewCompletion?.TrySetCanceled();
        _previewTimer.Stop();
        _previewTimer.Tick -= PreviewTimer_Tick;
        Timeline.Requested -= Timeline_Requested;
        Timeline.ExternalDropRequested = null;
        Timeline.SeekInteractionChanged -= Timeline_SeekInteractionChanged;
        Timeline.TrimPreviewRequested -= Timeline_TrimPreviewRequested;
        CancelTrimPreview();
        Timeline.ZoomChanged -= Timeline_ZoomChanged;
        Timeline.Dispose();
        PlayerElement.SetMediaPlayer(null);
        _player.Source = null;
        _player.MediaOpened -= Player_MediaOpened;
        _player.MediaFailed -= Player_MediaFailed;
        _player.MediaEnded -= Player_MediaEnded;
        _player.Dispose();
        ReleasePreviewResources();
        _previewFrameCache.Dispose();
        _previewCleanupTask = CompletePreviewCleanupAsync();
        if (ReferenceEquals(_current, this)) _current = null;
    }

    // 재생·렌더 종료 뒤 네이티브 픽셀과 편집 이력 및 공유 창 등록을 정리합니다.
    private async Task CompletePreviewCleanupAsync()
    {
        try
        {
            await _previewReleaseTask.ConfigureAwait(false);
            await _sourcePreviewTask.ConfigureAwait(false);
            await _programPreviewTask.ConfigureAwait(false);
            await _stillRequestTask.ConfigureAwait(false);
            await _playbackStartTask.ConfigureAwait(false);
            await _effectDraftTask.ConfigureAwait(false);
            await _interactionReleaseTask.ConfigureAwait(false);
            _interactionSources?.Dispose();
            await _effectSampleTask.ConfigureAwait(false);
            if (_initialization is not null) await _initialization.ConfigureAwait(false);
            await _previewFrameCache.Completion.ConfigureAwait(false);
        }
        finally
        {
            _editor.Dispose();
            _previewMemoryWindow.Dispose();
        }
    }

    // 새 편집기로 소유권을 넘긴 뒤 이전 네이티브 이력을 즉시 해제합니다.
    private void ReplaceEditor(VideoTimelineEditor replacement)
    {
        var previous = _editor;
        _editor = replacement;
        previous.Dispose();
    }

    // 창 닫기 요청은 자동 저장 절차를 통과하게 합니다.
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // 사용자에게 현재 작업의 실패 원인을 상태 영역으로 알립니다.
    private void ShowOperationError(Exception exception)
    {
        if (!_closed && exception is not OperationCanceledException) StatusText.Text = $"작업을 완료하지 못했습니다. {exception.Message}";
    }

    // 동시에 여러 대화상자가 겹치지 않도록 편집창 내부에 표시합니다.
    private async Task<ContentDialogResult> ShowDialogAsync(string title, object content, string? primary = null)
    {
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = EditorRoot.XamlRoot, RequestedTheme = ElementTheme.Dark,
                Title = title, Content = content, PrimaryButtonText = primary ?? "", CloseButtonText = primary is null ? "확인" : "취소" };
            return await dialog.ShowAsync();
        }
        finally { _dialogOpen = false; }
    }

    // 캡처 대상에 편집창이 포함되지 않도록 녹화 직전에 숨깁니다.
    public static void HideForRecording()
    {
        if (_current is { } window && window.AppWindow.IsVisible)
        {
            window._player.Pause(); window._hiddenForRecording = true; window.AppWindow.Hide();
        }
    }

    // 녹화 전 보이던 편집창을 상시 최상위 설정 없이 복원합니다.
    public static void RestoreAfterRecording()
    {
        if (_current is { _hiddenForRecording: true } window)
        { window._hiddenForRecording = false; window.AppWindow.Show(); }
    }
}
