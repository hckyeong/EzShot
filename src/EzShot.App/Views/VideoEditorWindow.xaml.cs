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
using Microsoft.UI.Xaml.Controls.Primitives;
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

    // 영상 작업에만 사용하는 보관소와 UI를 구성하며 생성 시 창을 활성화하지 않습니다.
    public VideoEditorWindow(string? workspaceRoot = null)
    {
        InitializeComponent();
        _workspaceRoot = workspaceRoot ?? AppServices.VideoWorkspaceDirectory;
        _library = workspaceRoot is null ? AppServices.VideoLibrary : new VideoLibraryStore(Path.Combine(workspaceRoot, "MediaLibrary"));
        _projectStore = new VideoProjectStore(Path.Combine(_workspaceRoot, "current-project.json"));
        _media = new VideoTimelineMediaService(AppServices.FfmpegPath
            ?? throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없습니다."), Path.Combine(_workspaceRoot, "Cache"));
        AppWindow.Resize(WindowSizingPolicy.GetImageEditorWindowSize(AppWindow));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = false;
        VideoList.ItemsSource = _items;
        Timeline.AssetName = id => FindAsset(id)?.Name ?? "원본 없음";
        Timeline.AssetDuration = id => FindAsset(id)?.Duration;
        Timeline.AssetHasAudio = id => FindAsset(id)?.AudioKind is VideoAudioKind.Embedded or VideoAudioKind.Sidecar;
        Timeline.Requested += Timeline_Requested;
        Timeline.TrimPreviewRequested += Timeline_TrimPreviewRequested;
        Timeline.ZoomChanged += Timeline_ZoomChanged;
        EditorRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorRoot_KeyDown), true);
        AppWindow.Closing += AppWindow_Closing;
        Closed += Window_Closed;
        InitializePlayer();
        InitializeTimelineVisuals();
        RefreshEditor();
    }

    // 현재 영상 작업 창을 재사용하고 새 캡처를 확인할 때만 전경에 표시합니다.
    public static async Task ShowAsync(Guid? assetId = null)
    {
        var window = _current ??= new VideoEditorWindow();
        await window.InitializeAsync();
        window.ReloadAssetList();
        if (assetId is { } id && window._editor.Project.Clips.Count == 0)
            await window.ShowSourceAsync(id);
        window.Activate();
        window.AppWindow.Show();
    }

    // 초기 목록과 마지막 프로젝트를 불러오며 실패한 파일을 빈 프로젝트로 덮지 않습니다.
    public Task InitializeAsync() => _initialization ??= LoadWorkspaceAsync();

    // 라이브러리와 프로젝트를 준비한 뒤 저장·편집 입력을 허용합니다.
    private async Task LoadWorkspaceAsync()
    {
        try
        {
            await _library.LoadAsync(_lifetime.Token);
            var project = await _projectStore.LoadAsync(_lifetime.Token);
            _editor = new VideoTimelineEditor(project ?? VideoTimelineProject.Create());
            _ready = true;
            _savedRevision = _revision;
            ReloadAssetList();
            RefreshEditor();
            StatusText.Text = "목록의 영상을 타임라인으로 끌어 놓으세요. 편집은 자동 저장됩니다.";
            if (_editor.Project.Clips.Count > 0) await RebuildProgramAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText.Text = $"영상 작업을 불러오지 못했습니다. 기존 파일은 보존했습니다. {ex.Message}";
            ExportButton.IsEnabled = false;
        }
    }

    // 현재 프로젝트의 클립·배속·선택 상태를 화면에 반영합니다.
    private void RefreshEditor()
    {
        Timeline.SetProject(_editor.Project, _selectedClip);
        QueueTimelineVisuals();
        UndoButton.IsEnabled = _ready && _editor.CanUndo;
        RedoButton.IsEnabled = _ready && _editor.CanRedo;
        ExportButton.IsEnabled = _ready && _editor.Project.Clips.Count > 0 && _exportCancellation is null;
        SpeedInput.Text = _editor.Project.Settings.PlaybackSpeed.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var clip = _editor.Project.Clips.FirstOrDefault(c => c.Id == _selectedClip);
        ClipInfo.Text = clip is null ? "클립을 선택하세요" : $"{VideoTimelineControl.FormatTime(clip.SourceIn.TotalSeconds)} → {VideoTimelineControl.FormatTime(clip.SourceOut.TotalSeconds)}";
        UpdateTimeText();
    }

    // 확정된 편집 한 건을 저장하고 최신 편집본 미리보기를 준비합니다.
    private async Task CommitChangeAsync(bool changed)
    {
        if (!changed || _closed) return;
        _revision++;
        _player.Pause();
        RefreshEditor();
        var previewVersion = _previewVersion;
        await SaveProjectAsync();
        if (!_closed && previewVersion == _previewVersion) await RebuildProgramAsync();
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
            if (!_closed && _exportCancellation is null) StatusText.Text = $"자동 저장됨 · {_editor.Project.Clips.Count}개 클립 · {VideoTimelineControl.FormatTime(_editor.Duration.TotalSeconds)}";
        }
        finally { _saveGate.Release(); }
    }

    // 타임라인 요청을 편집 모델의 한 명령으로 연결하고 원본 범위를 검사합니다.
    private async void Timeline_Requested(object? sender, VideoTimelineRequest request)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        try
        {
            if (request.Action == "select")
            {
                _selectedClip = request.Id;
                RefreshEditor();
                if (_showingSource) await RebuildProgramAsync();
                return;
            }
            if (request.Action == "seek") { await SeekProgramAsync(request.Time); return; }
            var changed = false;
            var clip = _editor.Project.Clips.FirstOrDefault(c => c.Id == request.Id);
            switch (request.Action)
            {
                case "insert":
                    var asset = FindAsset(request.Id) ?? throw new InvalidOperationException("목록에서 원본을 찾을 수 없습니다.");
                    if (!VideoLibraryStore.IsAvailable(asset)) throw new FileNotFoundException("원본 영상 또는 오디오 파일을 찾을 수 없습니다.");
                    if (_editor.Project.Clips.Count == 0 && !_editor.CanUndo && !_editor.CanRedo)
                    {
                        var empty = VideoTimelineProject.Create(new(asset.Width, asset.Height, asset.FrameRateNumerator, asset.FrameRateDenominator));
                        _editor = new VideoTimelineEditor(empty);
                    }
                    var previousIds = _editor.Project.Clips.Select(c => c.Id).ToHashSet();
                    changed = _editor.Insert(asset.Id, asset.Duration, request.Time);
                    _selectedClip = _editor.Project.Clips.FirstOrDefault(c => !previousIds.Contains(c.Id) &&
                        c.AssetId == asset.Id && c.SourceIn == TimeSpan.Zero && c.SourceOut == asset.Duration)?.Id;
                    break;
                case "move": changed = _editor.Move(request.Id, request.Time); break;
                case "split": changed = _editor.Split(request.Time); break;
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
    // 클릭한 곳을 분할하는 자르기 도구를 활성화합니다.
    private void RazorTool_Click(object sender, RoutedEventArgs e) => SetRazor(true);
    // 도구 버튼의 상태를 하나로 동기화합니다.
    private void SetRazor(bool razor) { Timeline.RazorMode = razor; SelectToolButton.IsChecked = !razor; RazorToolButton.IsChecked = razor; }
    // 경계 스냅의 활성 상태를 변경합니다.
    private void Snap_Click(object sender, RoutedEventArgs e) => Timeline.SnapEnabled = SnapButton.IsChecked == true;
    // 재생 헤드에서 선택과 무관하게 현재 클립을 분할합니다.
    private async void Split_Click(object sender, RoutedEventArgs e) => await RunEditAsync(() => _editor.Split(_editor.Project.Playhead));
    // 타임라인 클립만 제거하고 원본은 보관합니다.
    private async void DeleteClip_Click(object sender, RoutedEventArgs e) => await RunEditAsync(() => _selectedClip is { } id && _editor.Remove(id));
    // 편집 명령 한 건을 되돌립니다.
    private async void Undo_Click(object sender, RoutedEventArgs e) => await RunEditAsync(_editor.Undo);
    // 되돌린 편집 명령 한 건을 복원합니다.
    private async void Redo_Click(object sender, RoutedEventArgs e) => await RunEditAsync(_editor.Redo);
    // UI 편집 명령의 오류가 창을 종료시키지 않도록 처리합니다.
    private async Task RunEditAsync(Func<bool> edit)
    {
        if (!_ready || _closed || _closing || _workspaceBusy) return;
        try { await CommitChangeAsync(edit()); } catch (Exception ex) { ShowOperationError(ex); }
    }
    // 재생 위치를 기준으로 시간축을 축소합니다.
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.SetZoom(Timeline.PixelsPerSecond / 1.25);
    // 재생 위치를 기준으로 시간축을 확대합니다.
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.SetZoom(Timeline.PixelsPerSecond * 1.25);
    // 명시적인 전체 맞춤 요청에만 배율을 재계산합니다.
    private void FitTimeline_Click(object sender, RoutedEventArgs e) => Timeline.SetZoom((Timeline.VisibleWidth - 35) / Math.Max(1, _editor.Duration.TotalSeconds), 0);
    // 타임라인 패널 높이를 창 안의 유효 범위에서 조절합니다.
    private void PanelDivider_DragDelta(object sender, DragDeltaEventArgs e) => TimelineRow.Height = new GridLength(Math.Clamp(TimelineRow.ActualHeight - e.VerticalChange, 235, Math.Max(235, EditorRoot.ActualHeight - 260)));
    // 배속 입력 완료 시 기존 유한 양수 정책으로 전체 편집에 적용합니다.
    private async void SpeedInput_LostFocus(object sender, RoutedEventArgs e) => await ApplySpeedAsync();
    // Enter로 배속을 확정하면서 편집기 단축키 전파를 막습니다.
    private async void SpeedInput_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter) { e.Handled = true; await ApplySpeedAsync(); } }
    // 배속 변경의 유효성을 확인하고 원본 구간을 유지합니다.
    private async Task ApplySpeedAsync()
    {
        await RunEditAsync(() => _editor.SetSettings(_editor.Project.Settings with { PlaybackSpeed = EzShot.Core.Recording.RecordingPlaybackSpeedPolicy.Parse(SpeedInput.Text) }));
        RefreshEditor();
    }

    // 입력·팝업·드래그의 우선순위를 유지하면서 편집 단축키를 처리합니다.
    private void EditorRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_dialogOpen || _closed || e.Handled) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (Timeline.IsInteracting) Timeline.CancelInteraction();
            else if (Timeline.RazorMode) SetRazor(false);
            else if (!_closing) Close();
            return;
        }
        if (FocusManager.GetFocusedElement(EditorRoot.XamlRoot) is TextBox or NumberBox or PasswordBox) return;
        var ctrl = VideoTimelineControl.IsControlDown();
        if (e.Key == VirtualKey.Space) Play_Click(this, new());
        else if (ctrl && e.Key == VirtualKey.K) Split_Click(this, new());
        else if (ctrl && e.Key == VirtualKey.Z)
        {
            var shift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            if (shift) Redo_Click(this, new()); else Undo_Click(this, new());
        }
        else if (e.Key == VirtualKey.Delete && !IsInside(FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject, VideoList)) DeleteClip_Click(this, new());
        else if (e.Key == VirtualKey.V) SetRazor(false);
        else if (e.Key == VirtualKey.C) SetRazor(true);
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
        if (_closing || _dialogOpen || _workspaceBusy) return;
        _closing = true;
        try
        {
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

    // 창이 닫히면 비동기 요청과 미디어 자원을 해제합니다.
    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _closed = true;
        Closed -= Window_Closed;
        AppWindow.Closing -= AppWindow_Closing;
        EditorRoot.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorRoot_KeyDown));
        _lifetime.Cancel();
        _previewCancellation?.Cancel();
        _previewTimer.Stop();
        _previewTimer.Tick -= PreviewTimer_Tick;
        Timeline.Requested -= Timeline_Requested;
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
        if (ReferenceEquals(_current, this)) _current = null;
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
