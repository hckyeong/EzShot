using EzShot.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private IDisposable? _stoppedPlaybackPause;
    private VideoCompositionPlaybackSource? _stoppedPlaybackOwner;
    private CancellationTokenSource? _playbackStartCancellation;
    private Task _playbackStartTask = Task.CompletedTask;
    private IDisposable? _seekPrefetchPause;
    private VideoPreviewRenderCoordinator? _seekPrefetchOwner;
    private DispatcherQueueTimer? _seekIdleTimer;
    private bool _timelineSeeking;

    // 정지 중에는 네이티브 시계가 아닌 마지막 사용자 요청 시각을 사용합니다.
    private TimeSpan CurrentPreviewPosition => _previewReady && _stoppedPlaybackPause is null && !_playRequested &&
        _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing ? _player.PlaybackSession.Position : _pendingSeek;

    // 정지 프레임이 네이티브 선행 샘플과 같은 작업자를 두고 경쟁하지 않도록 보류합니다.
    private void HoldStoppedPlayback()
    {
        if (_playbackSource is not { } playback || ReferenceEquals(_stoppedPlaybackOwner, playback)) return;
        ReleaseStoppedPlayback();
        _stoppedPlaybackPause = playback.AcquireInteractionPause();
        _stoppedPlaybackOwner = playback;
    }

    // 최종 탐색을 재생기에 전달하거나 세션을 닫을 때 정지 공급 임대를 반환합니다.
    private void ReleaseStoppedPlayback()
    {
        _stoppedPlaybackPause?.Dispose(); _stoppedPlaybackPause = null;
        _stoppedPlaybackOwner = null;
    }

    // 연속 입력은 같은 누적 보류 임대를 유지하며 현재 프레임에는 지연을 넣지 않습니다.
    private void HoldSeekPrefetch(VideoPreviewRenderCoordinator coordinator)
    {
        _seekIdleTimer?.Stop();
        if (ReferenceEquals(_seekPrefetchOwner, coordinator)) return;
        ReleaseSeekPrefetch();
        _seekPrefetchPause = coordinator.AcquireInteractionPause();
        _seekPrefetchOwner = coordinator;
    }

    // 포인터 조작 종료와 최신 비트맵 제출 이후에만 누적 렌더 재개를 예약합니다.
    private void ScheduleSeekPrefetchResume()
    {
        if (_closed || _timelineSeeking || _stillPumpRunning || _stillPending is not null ||
            _frameCoordinator is not { } coordinator || !IsLatestStillPresented(coordinator)) return;
        if (_seekIdleTimer is null)
        {
            _seekIdleTimer = DispatcherQueue.CreateTimer();
            _seekIdleTimer.Interval = TimeSpan.FromMilliseconds(100);
            _seekIdleTimer.IsRepeating = false;
            _seekIdleTimer.Tick += SeekIdleTimer_Tick;
        }
        _seekIdleTimer.Start();
    }

    // 단발·키 반복 입력이 안정된 뒤 최신 위치에서 백그라운드 렌더를 재개합니다.
    private void SeekIdleTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!_timelineSeeking && !_stillPumpRunning && _stillPending is null && _frameCoordinator is { } coordinator &&
            IsLatestStillPresented(coordinator)) ReleaseSeekPrefetch();
    }

    // 조작별 임대만 반환해 캔버스 조작이나 메모리 압박에 따른 보류를 보존합니다.
    private void ReleaseSeekPrefetch()
    {
        _seekIdleTimer?.Stop();
        _seekPrefetchPause?.Dispose(); _seekPrefetchPause = null;
        _seekPrefetchOwner = null;
    }

    // 탐색 시작·종료·캡처 취소를 프레임 작업 수명과 독립적으로 추적합니다.
    private void Timeline_SeekInteractionChanged(object? sender, bool active)
    {
        _timelineSeeking = active;
        if (active && _frameCoordinator is { } coordinator) HoldSeekPrefetch(coordinator);
        else ScheduleSeekPrefetchResume();
    }

    // 새 입력과 세션 교체가 이전 예약 재생을 되살리지 않도록 취소합니다.
    private void CancelPlaybackStart()
    {
        _playbackStartCancellation?.Cancel();
        _playbackStartCancellation = null;
        _playRequested = _playPresentationPending = false;
    }

    // 최종 위치의 탐색 완료를 확인한 뒤 영상·오디오를 함께 재생합니다.
    private async Task StartPreparedPlaybackAsync(CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var version = _previewVersion;
        var playback = _playbackSource;
        try
        {
            HoldStoppedPlayback();
            var position = ClampMediaPosition(_pendingSeek);
            if (position >= _player.PlaybackSession.NaturalDuration - TimeSpan.FromMilliseconds(5)) position = TimeSpan.Zero;
            _pendingSeek = position;
            if (!_showingSource)
            {
                _editor.SetViewState(position, Timeline.PixelsPerSecond);
                Timeline.SetPlayhead(position);
            }
            await RequestStillFrameAsync(position, token);
            token.ThrowIfCancellationRequested();
            if (!_previewReady || version != _previewVersion || !ReferenceEquals(playback, _playbackSource) || playback is null) return;
            if (_player.PlaybackSession.Position != position)
                await AlignPlaybackPositionAsync(playback, position, token);
            token.ThrowIfCancellationRequested();
            if (!_previewReady || version != _previewVersion || !ReferenceEquals(playback, _playbackSource)) return;
            CancelStillRequest();
            ReleaseStoppedPlayback();
            _playRequested = false;
            _playPresentationStart = position;
            _playPresentationPending = true;
            _player.Play();
            PlayButton.Content = "정지";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && version == _previewVersion && !_closed) PreviewFailed(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_playbackStartCancellation, cancellation)) _playbackStartCancellation = null;
            cancellation.Dispose();
        }
    }

    // 최종 위치 지정 후 샘플 공급을 허용해 초기 버퍼링과 탐색 완료 사이의 순환 대기를 막습니다.
    private async Task AlignPlaybackPositionAsync(VideoCompositionPlaybackSource playback, TimeSpan position, CancellationToken token)
    {
        var session = _player.PlaybackSession;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = _frameCoordinator!.Plan;
        // 현재 요청 위치의 완료만 받아 늦은 이전 탐색 이벤트를 무시합니다.
        void Completed(MediaPlaybackSession sender, object args)
        {
            if (!token.IsCancellationRequested && plan.FrameIndex(sender.Position) == plan.FrameIndex(position))
                completion.TrySetResult();
        }
        session.SeekCompleted += Completed;
        try
        {
            await playback.SeekWhilePausedAsync(position, () =>
            {
                session.Position = position;
                ReleaseStoppedPlayback();
            }, completion.Task, token);
        }
        finally { session.SeekCompleted -= Completed; }
    }
}
