using EzShot.Core.VideoLibrary;
using EzShot.Core.VideoEditing;
using EzShot.App.Services;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly MediaPlayer _player = new() { AutoPlay = false };
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _previewTimer = null!;
    private CancellationTokenSource? _previewCancellation;
    private VideoCompositionFrameSource? _frameSource;
    private readonly VideoPreviewFrameCache _previewFrameCache = new();
    private VideoPreviewRenderCoordinator? _frameCoordinator;
    private VideoCompositionPlaybackSource? _playbackSource;
    private MediaSource? _mediaSource;
    private readonly List<IDisposable> _previewLeases = [];
    private Task _previewReleaseTask = Task.CompletedTask;
    private Task _sourcePreviewTask = Task.CompletedTask;
    private Task _programPreviewTask = Task.CompletedTask;
    private int _previewVersion;
    private bool _showingSource;
    private bool _previewReady;
    private TimeSpan _pendingSeek;
    private TimeSpan _sourcePosition;
    private TaskCompletionSource<bool>? _previewCompletion;
    private string? _preparedAudioKey;
    private TimeSpan _preparedDuration;

    // 네이티브 재생기의 이벤트를 UI 큐로 전달하고 표시용 시계만 구성합니다.
    private void InitializePlayer()
    {
        PlayerElement.SetMediaPlayer(_player);
        _player.MediaOpened += Player_MediaOpened;
        _player.MediaFailed += Player_MediaFailed;
        _player.MediaEnded += Player_MediaEnded;
        _previewTimer = DispatcherQueue.CreateTimer();
        _previewTimer.Interval = TimeSpan.FromMilliseconds(50);
        _previewTimer.Tick += PreviewTimer_Tick;
        _previewTimer.Start();
    }

    // 이전 미리보기를 교체하되 저장 도중 시작한 효과 드래그의 포인터와 임시 화면은 보존합니다.
    private (int Version, CancellationToken Token, CancellationTokenSource Cancellation) BeginPreview(string title)
    {
        if (!HasActiveCanvasInteraction) CancelPlacementInteraction();
        CancelTrimPreview();
        _previewCancellation?.Cancel();
        _previewCompletion?.TrySetCanceled();
        _previewCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewVersion++;
        _playRequested = _playPresentationPending = false;
        _previewBuildError = null;
        _player.Pause();
        _player.Source = null;
        ReleasePreviewResources();
        _previewReady = false;
        PreviewTitle.Text = title;
        PreviewNoticePanel.Visibility = Visibility.Visible;
        PreviewBusy.IsActive = true;
        PreviewNotice.Text = "미리보기를 준비하는 중입니다. 편집은 계속할 수 있습니다.";
        return (_previewVersion, _previewCancellation.Token, _previewCancellation);
    }

    // 종료 중에도 아직 준비 단계에 있는 렌더와 사용권 반환까지 추적합니다.
    private Task RebuildProgramAsync()
    {
        var preparation = PrepareProgramPreviewAsync();
        _programPreviewTask = _programPreviewTask.IsCompleted ? preparation : Task.WhenAll(_programPreviewTask, preparation);
        return preparation;
    }

    // 같은 픽셀·오디오·길이의 편집은 공급기를 유지하고 바뀐 현재 시각만 우선 표시합니다.
    private async Task<bool> TryReuseProgramPreviewAsync()
    {
        if (_showingSource || _frameCoordinator is not { } coordinator || _previewBuildError is not null ||
            !_editor.Project.HasContent || _preparedAudioKey is null) return false;
        var project = _editor.Project;
        var assets = project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id,
            id => FindAsset(id) ?? throw new FileNotFoundException("편집에 사용한 원본을 찾을 수 없습니다."));
        var paths = assets.ToDictionary(p => p.Key, p => p.Value.VideoPath);
        var size = GetPreviewDimensions(project.CanvasBounds.Width, project.CanvasBounds.Height);
        var plan = CreatePreviewRenderPlan(CreateFrameRatePreviewProject(project), paths, assets, size.Width, size.Height, _previewQualityDivisor);
        if (!coordinator.Plan.HasSamePixels(plan) || _preparedDuration != VideoTimelineLayout.GetDuration(project) ||
            _preparedAudioKey != VideoTimelineMediaService.GetPlaybackAudioKey(project, assets)) return false;
        _player.Pause(); _playRequested = _playPresentationPending = false;
        _pendingSeek = project.Playhead;
        if (_previewReady) _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
        PlayButton.Content = "재생";
        await RequestStillFrameAsync(_pendingSeek);
        RefreshComposition();
        return true;
    }

    // 현재 합성 프레임을 먼저 표시한 뒤 오디오 파일과 네이티브 재생기를 준비합니다.
    private async Task PrepareProgramPreviewAsync()
    {
        if (_closed) return;
        var previousPreparation = Task.WhenAll(_sourcePreviewTask, _programPreviewTask);
        try { if (await TryReuseProgramPreviewAsync()) return; }
        catch (Exception error) { if (!_closed) PreviewFailed(error.Message); return; }
        if (_showingSource) _sourcePosition = _previewReady ? _player.PlaybackSession.Position : _pendingSeek;
        _showingSource = false;
        var request = BeginPreview("편집본");
        var leases = new List<IDisposable>();
        MediaSource? source = null;
        VideoCompositionFrameSource? frames = null;
        VideoCompositionPlaybackSource? playback = null;
        VideoPreviewRenderCoordinator? coordinator = null;
        try
        {
            // 아직 창 필드로 넘기지 않은 이전 준비 작업의 임시 세션도 먼저 반환받습니다.
            await previousPreparation;
            request.Token.ThrowIfCancellationRequested();
            var project = _editor.Project;
            if (!project.HasContent)
            {
                _previewFrameCache.Deactivate();
                DisposeStillPreview();
                _previewCompletion?.TrySetResult(true);
                PreviewBusy.IsActive = false;
                PreviewNotice.Text = "오른쪽 영상 목록에서 영상을 끌어 놓으세요.";
                return;
            }
            var bounds = project.CanvasBounds;
            var (previewWidth, previewHeight) = GetPreviewDimensions(bounds.Width, bounds.Height);
            ToolTipService.SetToolTip(PreviewQualityInput, $"미리보기 {previewWidth} × {previewHeight} · 저장 해상도 유지");
            var paths = new Dictionary<Guid, string>();
            foreach (var id in project.Clips.Select(c => c.AssetId).Distinct())
            {
                request.Token.ThrowIfCancellationRequested();
                var asset = FindAsset(id) ?? throw new FileNotFoundException("편집에 사용한 원본을 찾을 수 없습니다.");
                leases.Add(_library.AcquireLease(asset.Id));
                paths.Add(id, asset.VideoPath);
            }
            var assets = project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, id => FindAsset(id)!);
            var audioProject = project;
            var audioKey = VideoTimelineMediaService.GetPlaybackAudioKey(audioProject, assets);
            request.Token.ThrowIfCancellationRequested();
            project = CreateFrameRatePreviewProject(project);
            frames = new VideoCompositionFrameSource(AppServices.FfmpegPath!, project, paths, previewWidth, previewHeight, assets);
            await _previewReleaseTask;
            request.Token.ThrowIfCancellationRequested();
            var retainedBytes = RetainedStillBytes(previewWidth, previewHeight);
            leases.Add(await _previewMemoryController.RegisterSessionAsync(checked((long)previewWidth * previewHeight * 4), audioKey != "silent", request.Token,
                scratchBytes: checked((long)previewWidth * previewHeight * (project.Effects.Count == 0 ? 12 : 28)), retainedBytes: retainedBytes));
            coordinator = CreateFrameCoordinator(project, paths, assets, frames, previewWidth, previewHeight);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            _frameSource = frames; frames = null;
            _frameCoordinator = coordinator; coordinator = null;
            _displayPreviewProject = project;
            _preparedAudioKey = audioKey;
            _preparedDuration = VideoTimelineLayout.GetDuration(project);
            _previewLeases.AddRange(leases); leases.Clear();
            _pendingSeek = _editor.Project.Playhead;
            await RequestStillFrameAsync(_pendingSeek, request.Token);
            await WaitForLatestStillAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion || _previewBuildError is not null) return;
            _frameCoordinator.ReleaseInitialInteractionPause();
            var audioPath = await _media.EnsurePlaybackAudioAsync(audioProject, assets, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            if (audioPath is not null) _previewLeases.Add(_media.AcquirePreviewLease(audioPath));
            playback = new VideoCompositionPlaybackSource(VideoTimelineLayout.GetDuration(project), previewWidth, previewHeight,
                project.Settings.FrameRateNumerator, project.Settings.FrameRateDenominator, audioPath, _frameCoordinator.GetFrameAsync);
            playback.SetInitialPosition(_pendingSeek);
            if (_canvasInteraction is { Committed: false } interaction) interaction.Pauses.Add(playback.AcquireInteractionPause());
            source = MediaSource.CreateFromMediaStreamSource(playback.Source);
            if (_closed || request.Version != _previewVersion) return;
            _playbackSource = playback; playback = null;
            _playbackSource.Failed += PlaybackSource_Failed;
            _mediaSource = source;
            source = null;
            _player.Source = _mediaSource;
            RefreshComposition();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closed && request.Version == _previewVersion) PreviewFailed(ex.Message);
        }
        finally
        {
            source?.Dispose(); playback?.Dispose(); coordinator?.Dispose(); frames?.Dispose();
            await ReleasePlaybackLeasesAsync(playback, frames, leases.ToArray(), coordinator);
            if (ReferenceEquals(_previewCancellation, request.Cancellation)) _previewCancellation = null;
            request.Cancellation.Dispose();
        }
    }

    // 프레임 공급 오류는 현재 재생본에 해당할 때만 UI 상태로 전달합니다.
    private void PlaybackSource_Failed(object? sender, Exception error)
    {
        DispatcherQueue.TryEnqueue(() => { if (!_closed && ReferenceEquals(sender, _playbackSource)) PreviewFailed(error.Message); });
    }

    // 삭제할 때 취소된 원본 준비까지 기다릴 수 있도록 진행 중인 요청을 추적합니다.
    private Task ShowSourceAsync(Guid id)
    {
        if (_deletingAssetId is not null) return Task.CompletedTask;
        var preparation = PrepareSourcePreviewAsync(id);
        _sourcePreviewTask = _sourcePreviewTask.IsCompleted ? preparation : Task.WhenAll(_sourcePreviewTask, preparation);
        return preparation;
    }

    // 원본도 현재 프레임을 먼저 표시하고 소리 준비가 끝난 뒤 재생기를 연결합니다.
    private async Task PrepareSourcePreviewAsync(Guid id)
    {
        var asset = FindAsset(id);
        if (asset is null || _closed) return;
        var previousPreparation = Task.WhenAll(_sourcePreviewTask, _programPreviewTask);
        CancelEffectInteraction(); CancelEffectEyedropper(); _effectTool = null;
        Timeline.CancelInteraction();
        var oldAsset = _sourceAsset;
        if (_showingSource) _sourcePosition = _previewReady ? _player.PlaybackSession.Position : _pendingSeek;
        _sourceAsset = id;
        _showingSource = true;
        var request = BeginPreview($"원본 · {asset.Name}");
        var leases = new List<IDisposable>();
        MediaSource? source = null;
        VideoCompositionFrameSource? frames = null;
        VideoCompositionPlaybackSource? playback = null;
        VideoPreviewRenderCoordinator? coordinator = null;
        try
        {
            await previousPreparation;
            request.Token.ThrowIfCancellationRequested();
            leases.Add(_library.AcquireLease(id));
            var size = await GetDisplaySizeAsync(asset);
            var project = CreateSourcePreviewProject(asset, size.Width, size.Height);
            var (width, height) = GetPreviewDimensions(project.CanvasBounds.Width, project.CanvasBounds.Height);
            ToolTipService.SetToolTip(PreviewQualityInput, $"미리보기 {width} × {height} · 원본 해상도 유지");
            var assets = new Dictionary<Guid, EzShot.Core.VideoLibrary.VideoAsset> { [id] = asset };
            var audioProject = project;
            var audioKey = VideoTimelineMediaService.GetPlaybackAudioKey(audioProject, assets);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            var paths = new Dictionary<Guid, string> { [id] = asset.VideoPath };
            project = CreateFrameRatePreviewProject(project);
            frames = new VideoCompositionFrameSource(AppServices.FfmpegPath!, project, paths, width, height, assets);
            await _previewReleaseTask;
            request.Token.ThrowIfCancellationRequested();
            var retainedBytes = RetainedStillBytes(width, height);
            leases.Add(await _previewMemoryController.RegisterSessionAsync(checked((long)width * height * 4), audioKey != "silent", request.Token,
                scratchBytes: checked((long)width * height * 12), retainedBytes: retainedBytes));
            coordinator = CreateFrameCoordinator(project, paths, assets, frames, width, height);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            _frameSource = frames; frames = null;
            _frameCoordinator = coordinator; coordinator = null;
            _displayPreviewProject = project;
            _preparedAudioKey = audioKey;
            _preparedDuration = asset.Duration;
            _previewLeases.AddRange(leases); leases.Clear();
            _pendingSeek = oldAsset == id ? _sourcePosition : TimeSpan.Zero;
            await RequestStillFrameAsync(_pendingSeek, request.Token);
            await WaitForLatestStillAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion || _previewBuildError is not null) return;
            _frameCoordinator.ReleaseInitialInteractionPause();
            var audio = await _media.EnsurePlaybackAudioAsync(audioProject, assets, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            if (audio is not null) _previewLeases.Add(_media.AcquirePreviewLease(audio));
            playback = new VideoCompositionPlaybackSource(asset.Duration, width, height,
                project.Settings.FrameRateNumerator, project.Settings.FrameRateDenominator, audio, _frameCoordinator.GetFrameAsync);
            playback.SetInitialPosition(_pendingSeek);
            source = MediaSource.CreateFromMediaStreamSource(playback.Source);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            _mediaSource = source; source = null;
            _playbackSource = playback; playback = null;
            _playbackSource.Failed += PlaybackSource_Failed;
            _player.Source = _mediaSource;
            RefreshComposition();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closed && request.Version == _previewVersion) PreviewFailed(ex.Message); }
        finally
        {
            try
            {
                source?.Dispose(); playback?.Dispose(); coordinator?.Dispose(); frames?.Dispose();
                await ReleasePlaybackLeasesAsync(playback, frames, leases.ToArray(), coordinator);
            }
            finally
            {
                if (ReferenceEquals(_previewCancellation, request.Cancellation)) _previewCancellation = null;
                request.Cancellation.Dispose();
            }
        }
    }

    // 배속이 반영된 소스를 정상 속도로 열고 출력 시각과 준비된 캐시 구간을 복원합니다.
    private void Player_MediaOpened(MediaPlayer sender, object args)
    {
        var version = Volatile.Read(ref _previewVersion);
        var source = sender.Source;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentPlaybackEvent(version, source)) return;
            _player.PlaybackSession.PlaybackRate = 1;
            _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
            _previewReady = true;
            UpdatePreviewCacheIndicator(force: true);
            _previewCompletion?.TrySetResult(true);
            PreviewBusy.IsActive = false;
            PreviewNoticePanel.Visibility = Visibility.Collapsed;
            UpdateTimeText();
            RefreshComposition();
            if (_resumePreviewVersion == version || _playRequested)
            {
                _resumePreviewVersion = -1;
                StartPreparedPlayback();
            }
        });
    }

    // 미디어 오류를 창 종료 대신 미리보기 상태로 표시합니다.
    private void Player_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        var version = Volatile.Read(ref _previewVersion);
        var source = sender.Source;
        var message = args.ErrorMessage;
        DispatcherQueue.TryEnqueue(() => { if (IsCurrentPlaybackEvent(version, source)) PreviewFailed(message); });
    }

    // 마지막 프레임에 도달하면 재생 버튼과 시간 표시를 갱신합니다.
    private void Player_MediaEnded(MediaPlayer sender, object args)
    {
        var version = Volatile.Read(ref _previewVersion);
        var source = sender.Source;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentPlaybackEvent(version, source)) return;
            _playRequested = _playPresentationPending = false;
            PlayButton.Content = "재생";
            _ = RequestStillFrameAsync(_player.PlaybackSession.Position);
            UpdateTimeText();
        });
    }

    // 이전 소스의 대기 이벤트가 새 미리보기의 상태를 덮지 않게 합니다.
    private bool IsCurrentPlaybackEvent(int version, IMediaPlaybackSource? source) =>
        !_closed && version == _previewVersion && source is not null && ReferenceEquals(source, _mediaSource);

    // 재생 위치·캐시와 현재 컷의 선택 표시를 갱신하고 컷 경계를 수동 탐색하지 않습니다.
    private void PreviewTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_closed) return;
        UpdatePreviewCacheIndicator();
        if (!_previewReady) return;
        if (_playPresentationPending && _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
            _player.PlaybackSession.Position > _playPresentationStart)
        {
            _playPresentationPending = false;
            StillPreviewImage.Visibility = Visibility.Collapsed;
        }
        if (!_showingSource && !HasActiveCanvasInteraction && _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            var time = _player.PlaybackSession.Position;
            _editor.SetViewState(time > _editor.Duration ? _editor.Duration : time, Timeline.PixelsPerSecond);
            Timeline.SetPlayhead(_editor.Project.Playhead);
            SyncPlacementSelection();
            Timeline.SetSelectedPlacementIds(SelectedPlacementIds, _selectedClip);
            DrawCompositionGuides();
            RefreshEffectGuides();
        }
        UpdateTimeText();
    }

    // 별도 탐색 바 없이 원본 또는 편집본의 현재 시간과 전체 길이를 표시합니다.
    private void UpdateTimeText()
    {
        var position = _showingSource ? (_previewReady ? _player.PlaybackSession.Position : _pendingSeek) : _editor.Project.Playhead;
        var duration = _showingSource ? FindAsset(_sourceAsset ?? Guid.Empty)?.Duration ?? TimeSpan.Zero : _editor.Duration;
        TimeText.Text = $"{VideoTimelineControl.FormatTime(position.TotalSeconds)} / {VideoTimelineControl.FormatTime(duration.TotalSeconds)}";
    }

    // 편집본과 재생기의 출력 시간축을 함께 탐색하고 이동한 컷의 선택 표시를 동기화합니다.
    private async Task SeekProgramAsync(TimeSpan position)
    {
        if (HasActiveCanvasInteraction) return;
        _resumePreviewVersion = -1;
        _qualityResumeWanted = false;
        _playRequested = _playPresentationPending = false;
        ClearEffectDraft();
        _editor.SetViewState(position < TimeSpan.Zero ? TimeSpan.Zero : position > _editor.Duration ? _editor.Duration : position,
            Timeline.PixelsPerSecond);
        _revision++;
        Timeline.SetPlayhead(_editor.Project.Playhead);
        if (_showingSource) await RebuildProgramAsync();
        else
        {
            _player.Pause();
            _pendingSeek = _editor.Project.Playhead;
            if (_previewReady) _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
            await RequestStillFrameAsync(_pendingSeek);
        }
        PlayButton.Content = "재생";
        SyncPlacementSelection();
        Timeline.SetSelectedPlacementIds(SelectedPlacementIds, _selectedClip);
        RefreshClipSpeed();
        UpdateTimeText();
        RefreshComposition();
    }

    // 재생 상태와 마지막 위치를 반영해 재생·일시 정지를 전환합니다.
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (HasActiveCanvasInteraction || _effectGesture is not null || _effectTextBox is not null || _effectEyedropper is not null) return;
        if (_trimPreviewWanted is not null) return;
        if (!_previewReady)
        {
            if (_frameCoordinator is null || _previewBuildError is not null) return;
            _playRequested = !(_playRequested || _resumePreviewVersion == _previewVersion);
            _resumePreviewVersion = -1;
            _qualityResumeWanted = false;
            PlayButton.Content = _playRequested ? "재생 대기 취소" : "재생";
            return;
        }
        ClearEffectDraft();
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _resumePreviewVersion = -1;
            _qualityResumeWanted = false;
            _player.Pause(); _playRequested = _playPresentationPending = false;
            _pendingSeek = _player.PlaybackSession.Position;
            if (!_showingSource)
            {
                _editor.SetViewState(_pendingSeek, Timeline.PixelsPerSecond);
                Timeline.SetPlayhead(_editor.Project.Playhead);
            }
            _ = RequestStillFrameAsync(_pendingSeek);
            PlayButton.Content = "재생";
        }
        else
        {
            if (_player.PlaybackSession.Position >= _player.PlaybackSession.NaturalDuration - TimeSpan.FromMilliseconds(5))
                _player.PlaybackSession.Position = TimeSpan.Zero;
            CancelStillRequest();
            StartPreparedPlayback();
        }
    }

    // 편집본 탭에서 보존한 재생 위치를 복원합니다.
    private async void Program_Click(object sender, RoutedEventArgs e)
    {
        Timeline.CancelInteraction();
        await RebuildProgramAsync();
    }
    // 마지막으로 선택한 목록 원본을 표시합니다.
    private async void Source_Click(object sender, RoutedEventArgs e) { if (_sourceAsset is { } id) await ShowSourceAsync(id); }
    // 한 프레임 이전의 위치로 이동합니다.
    private async void PreviousFrame_Click(object sender, RoutedEventArgs e) => await StepFrameAsync(-1);
    // 한 프레임 다음의 위치로 이동합니다.
    private async void NextFrame_Click(object sender, RoutedEventArgs e) => await StepFrameAsync(1);

    // 출력 또는 원본의 프레임 간격을 사용해 정지 탐색합니다.
    private async Task StepFrameAsync(int direction)
    {
        if (!_ready || _trimPreviewWanted is not null) return;
        _resumePreviewVersion = -1;
        _qualityResumeWanted = false;
        _playRequested = _playPresentationPending = false;
        _player.Pause();
        if (_showingSource && FindAsset(_sourceAsset ?? Guid.Empty) is { } asset)
        {
            var position = (_previewReady ? _player.PlaybackSession.Position : _pendingSeek) +
                TimeSpan.FromSeconds(direction * (double)asset.FrameRateDenominator / asset.FrameRateNumerator);
            _pendingSeek = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, asset.Duration.Ticks));
            if (_previewReady) _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
            await RequestStillFrameAsync(_pendingSeek);
            PlayButton.Content = "재생"; UpdateTimeText();
        }
        else await SeekProgramAsync(_editor.Project.Playhead + TimeSpan.FromSeconds(direction *
            (double)_editor.Project.Settings.FrameRateDenominator / _editor.Project.Settings.FrameRateNumerator));
    }

    // 재생기의 실제 길이를 벗어나지 않도록 탐색 시간을 제한합니다.
    private TimeSpan ClampMediaPosition(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero
        : value > _player.PlaybackSession.NaturalDuration ? _player.PlaybackSession.NaturalDuration : value;

    // 실패한 미리보기의 재생을 멈추고 원본과 편집 데이터는 유지합니다.
    private void PreviewFailed(string message)
    {
        _previewBuildError = message;
        _previewCompletion?.TrySetResult(false);
        _previewReady = false;
        _playRequested = _playPresentationPending = false;
        _player.Pause();
        PreviewBusy.IsActive = false;
        PreviewNotice.Text = $"미리보기를 준비하지 못했습니다. {message}";
        PreviewNoticePanel.Visibility = Visibility.Visible;
    }

    // 미디어와 캐시 표시를 닫고 원본 삭제가 비동기 사용권 해제까지 기다릴 수 있게 합니다.
    private void ReleasePreviewResources()
    {
        CancelStillRequest();
        _displayPreviewProject = null;
        _preparedAudioKey = null;
        ResetPreviewCacheIndicator();
        var playback = _playbackSource;
        if (playback is not null) playback.Failed -= PlaybackSource_Failed;
        playback?.Dispose(); _playbackSource = null;
        var coordinator = _frameCoordinator;
        coordinator?.Dispose(); _frameCoordinator = null;
        var frames = _frameSource;
        frames?.Dispose(); _frameSource = null;
        _mediaSource?.Dispose(); _mediaSource = null;
        var leases = _previewLeases.ToArray();
        _previewLeases.Clear();
        var release = ReleasePlaybackLeasesAsync(playback, frames, leases, coordinator);
        _previewReleaseTask = _previewReleaseTask.IsCompleted ? release : Task.WhenAll(_previewReleaseTask, release);
    }

    // 네이티브 샘플 요청이 반환된 뒤에만 사용하던 디스크 캐시와 원본 보호를 해제합니다.
    private static async Task ReleasePlaybackLeasesAsync(VideoCompositionPlaybackSource? playback, VideoCompositionFrameSource? frames,
        IDisposable[] leases, VideoPreviewRenderCoordinator? coordinator = null)
    {
        try
        {
            if (playback is not null) await playback.Completion.ConfigureAwait(false);
            if (coordinator is not null) await coordinator.Completion.ConfigureAwait(false);
            if (frames is not null) await frames.Completion.ConfigureAwait(false);
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    // 원본 버전과 렌더 계획을 고정하고 창 수명의 캐시를 새 재생기에 연결합니다.
    private VideoPreviewRenderCoordinator CreateFrameCoordinator(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, string> paths, IReadOnlyDictionary<Guid, VideoAsset> assets,
        VideoCompositionFrameSource frames, int width, int height)
    {
        var plan = CreatePreviewRenderPlan(project, paths, assets, width, height, _previewQualityDivisor);
        var coordinator = new VideoPreviewRenderCoordinator(plan, _previewFrameCache, frames.RenderIntoAsync, startPaused: true);
        AttachInteractionCoordinator(coordinator);
        return coordinator;
    }
    // 재생과 프록시 출력에 동일한 원본 버전·프레임 키를 사용합니다.
    private static VideoPreviewRenderPlan CreatePreviewRenderPlan(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, string> paths, IReadOnlyDictionary<Guid, VideoAsset> assets, int width, int height, int divisor)
    {
        var versions = paths.ToDictionary(pair => pair.Key, pair =>
        {
            var file = new FileInfo(pair.Value);
            var asset = assets[pair.Key];
            if (!file.Exists) throw new FileNotFoundException("미리보기 원본 파일이 없습니다.", file.FullName);
            return $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{asset.FrameRateNumerator}/{asset.FrameRateDenominator}";
        });
        return new VideoPreviewRenderPlan(project, width, height, divisor, versions);
    }

}
