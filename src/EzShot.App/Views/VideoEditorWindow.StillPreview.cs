using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private CancellationTokenSource? _stillCancellation;
    private Task _stillRequestTask = Task.CompletedTask;
    private long _stillRequestVersion;
    private StillRequest? _stillPending;
    private StillRequest? _stillActive;
    private bool _stillPumpRunning;
    private long _stillTargetFrame = -1;
    private long _stillPresentedFrame = -1;
    private int _stillPresentedPreviewVersion = -1;
    private WriteableBitmap? _stillBitmap;
    private IDisposable? _stillReservation;
    private VideoTimelineProject? _displayPreviewProject;
    private VideoCanvasBounds _stillBounds = new(0, 0, 0, 0);
    private bool _stillIsSource;
    private bool _playRequested;
    private bool _playPresentationPending;
    private TimeSpan _playPresentationStart;

    private sealed record StillRequest(VideoPreviewRenderCoordinator Coordinator, VideoTimelineProject Project,
        TimeSpan Position, int PreviewVersion, long Version, bool Source, CancellationToken Token)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // 대기 요청은 최신 하나로 병합하고 완성 프레임은 진행 중 렌더와 관계없이 즉시 표시합니다.
    private Task RequestStillFrameAsync(TimeSpan position, CancellationToken token = default)
    {
        if (_closed || token.IsCancellationRequested || _frameCoordinator is not { } coordinator || _displayPreviewProject is not { } project)
            return Task.CompletedTask;
        HoldStoppedPlayback();
        HoldSeekPrefetch(coordinator);
        coordinator.SetPosition(position);
        var request = new StillRequest(coordinator, project, position, _previewVersion,
            ++_stillRequestVersion, _showingSource, token);
        _stillTargetFrame = Math.Clamp(coordinator.Plan.FrameIndex(position), 0, coordinator.Plan.TotalFrames - 1);
        _stillPending?.Completion.TrySetResult();
        _stillPending = null;
        if (!token.IsCancellationRequested && _stillBitmap is { } bitmap &&
            bitmap.PixelWidth == coordinator.Plan.Profile.Width && bitmap.PixelHeight == coordinator.Plan.Profile.Height)
        {
            using var cached = _previewFrameCache.TryAcquire(coordinator.Plan.GetKey(_stillTargetFrame));
            if (cached is not null)
            {
                PresentStillFrame(request, cached);
                ScheduleSeekPrefetchResume();
                return Task.CompletedTask;
            }
        }
        _stillPending = request;
        if (_stillActive is { } active && _stillCancellation is { IsCancellationRequested: false } cancellation &&
            (!ReferenceEquals(active.Coordinator, coordinator) || active.PreviewVersion != request.PreviewVersion ||
             Math.Clamp(coordinator.Plan.FrameIndex(active.Position), 0, coordinator.Plan.TotalFrames - 1) != _stillTargetFrame))
            cancellation.Cancel();
        if (!_stillPumpRunning)
        {
            _stillPumpRunning = true;
            _stillRequestTask = RunStillRequestsAsync();
        }
        return request.Completion.Task;
    }

    // 실행 요청의 완료·취소 이후 최신 슬롯만 읽어 작업과 완료 대기 체인이 쌓이지 않게 합니다.
    private async Task RunStillRequestsAsync()
    {
        try
        {
            await Task.Yield();
            while (_stillPending is { } request)
            {
                _stillPending = null;
                _stillActive = request;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(request.Token, _lifetime.Token);
                _stillCancellation = cancellation;
                try
                {
                    var token = cancellation.Token;
                    using var frame = await request.Coordinator.GetCurrentFrameAsync(request.Position, token);
                    if (!IsCurrentStillRequest(request.Coordinator, request.PreviewVersion, request.Version, token)) continue;
                    var profile = request.Coordinator.Plan.Profile;
                    if (_stillBitmap is null || _stillBitmap.PixelWidth != profile.Width || _stillBitmap.PixelHeight != profile.Height)
                    {
                        ReleaseStillBitmap();
                        var reservation = await _previewMemoryController.Managed.ReserveAsync(checked(profile.FrameBytes * 3), token);
                        try
                        {
                            if (!IsCurrentStillRequest(request.Coordinator, request.PreviewVersion, request.Version, token)) continue;
                            _stillBitmap = new WriteableBitmap(profile.Width, profile.Height);
                            _stillReservation = reservation;
                            reservation = null;
                        }
                        finally { reservation?.Dispose(); }
                    }
                    PresentStillFrame(request, frame);
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    if (IsCurrentStillRequest(request.Coordinator, request.PreviewVersion, request.Version, cancellation.Token)) PreviewFailed(error.Message);
                }
                finally
                {
                    if (ReferenceEquals(_stillCancellation, cancellation)) _stillCancellation = null;
                    _stillActive = null;
                    request.Completion.TrySetResult();
                }
            }
        }
        finally
        {
            _stillPumpRunning = false;
            ScheduleSeekPrefetchResume();
        }
    }

    // 비트맵과 해당 시각의 선택 가이드를 같은 UI 갱신으로 제출합니다.
    private void PresentStillFrame(StillRequest request, VideoPreviewFrameLease frame)
    {
        using (var stream = _stillBitmap!.PixelBuffer.AsStream()) stream.Write(frame.Pixels.Span);
        _stillBitmap.Invalidate();
        _stillBounds = request.Project.CanvasBounds;
        _stillIsSource = request.Source;
        _stillPresentedFrame = Math.Clamp(request.Coordinator.Plan.FrameIndex(request.Position), 0, request.Coordinator.Plan.TotalFrames - 1);
        _stillPresentedPreviewVersion = request.PreviewVersion;
        StillPreviewImage.Source = _stillBitmap;
        StillPreviewImage.Visibility = Visibility.Visible;
        RefreshComposition();
        PreviewBusy.IsActive = false;
        PreviewNoticePanel.Visibility = Visibility.Collapsed;
        UpdatePreviewCacheIndicator(force: true);
    }

    // 새 위치의 가이드를 이전 영상 위에 그리지 않도록 최신 프레임 제출 여부를 확인합니다.
    private bool IsLatestStillPresented(VideoPreviewRenderCoordinator coordinator) =>
        ReferenceEquals(coordinator, _frameCoordinator) && _stillPresentedPreviewVersion == _previewVersion &&
        _stillPresentedFrame == _stillTargetFrame && _stillTargetFrame >= 0;

    // 소스·세대·탐색 번호를 모두 확인해 늦은 응답이 최신 화면을 덮지 못하게 합니다.
    private bool IsCurrentStillRequest(VideoPreviewRenderCoordinator coordinator, int previewVersion, long requestVersion,
        CancellationToken token) => !_closed && !token.IsCancellationRequested && previewVersion == _previewVersion &&
        requestVersion == _stillRequestVersion && ReferenceEquals(coordinator, _frameCoordinator);

    // 초기 표시 도중 시킹이 교체되었어도 마지막 정지 프레임까지 표시한 후 오디오 준비를 시작합니다.
    private async Task WaitForLatestStillAsync(CancellationToken token)
    {
        Task pending;
        do { pending = _stillRequestTask; await pending.WaitAsync(token); }
        while (!ReferenceEquals(pending, _stillRequestTask));
    }

    // 원본은 화면 안에 맞추고 합성 프레임은 렌더 당시 캔버스의 세계 좌표로 배치합니다.
    private void RefreshStillPreviewTransform()
    {
        if (_stillBitmap is null) return;
        if (_stillIsSource)
        {
            Canvas.SetLeft(StillPreviewImage, 0); Canvas.SetTop(StillPreviewImage, 0);
            StillPreviewImage.Width = Math.Max(1, CompositionViewport.ActualWidth);
            StillPreviewImage.Height = Math.Max(1, CompositionViewport.ActualHeight);
            StillPreviewImage.Stretch = Stretch.Uniform;
        }
        else
        {
            StillPreviewImage.Stretch = Stretch.Fill;
            PositionVisual(StillPreviewImage, _stillBounds.X, _stillBounds.Y, _stillBounds.Width, _stillBounds.Height);
        }
    }

    // 세션·재생 전환 시 작업과 대기를 취소하되 표시된 비트맵은 유지합니다.
    private void CancelStillRequest()
    {
        _stillRequestVersion++;
        _stillCancellation?.Cancel();
        _stillCancellation = null;
        _stillPending?.Completion.TrySetResult(); _stillPending = null;
        _stillTargetFrame = -1;
        ReleaseSeekPrefetch();
    }

    // 프레임 표시 객체와 예산 예약을 함께 반환합니다.
    private void ReleaseStillBitmap()
    {
        StillPreviewImage.Source = null;
        StillPreviewImage.Visibility = Visibility.Collapsed;
        _stillBitmap = null;
        _stillReservation?.Dispose(); _stillReservation = null;
        _stillPresentedFrame = -1;
        _stillPresentedPreviewVersion = -1;
    }

    // 같은 크기의 표시 예약은 세션 교체 때 유지하고 다른 해상도의 예약은 먼저 반환합니다.
    private long RetainedStillBytes(int width, int height)
    {
        if (_stillBitmap is not null && _stillReservation is not null &&
            _stillBitmap.PixelWidth == width && _stillBitmap.PixelHeight == height)
            return checked((long)width * height * 12);
        ReleaseStillBitmap();
        return 0;
    }

    // 창 종료나 빈 프로젝트 전환 뒤에는 표시 메모리와 예약 재생을 남기지 않습니다.
    private void DisposeStillPreview()
    {
        CancelPlaybackStart();
        CancelStillRequest();
        ReleaseStoppedPlayback();
        if (_seekIdleTimer is not null) _seekIdleTimer.Tick -= SeekIdleTimer_Tick;
        ReleaseStillBitmap();
        _playRequested = _playPresentationPending = false;
    }

    // 오디오까지 준비된 재생기는 최신 탐색 위치에서 영상·소리를 함께 시작합니다.
    private void StartPreparedPlayback()
    {
        if (_closed || !_previewReady) return;
        CancelPlaybackStart();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _playbackStartCancellation = cancellation;
        _playRequested = true;
        PlayButton.Content = "재생 대기 취소";
        _playbackStartTask = StartPreparedPlaybackAsync(cancellation);
    }
}
