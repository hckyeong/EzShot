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

    // 현재 시각 요청은 이전 탐색만 취소하고 종료 시 모든 반환 작업을 기다릴 수 있게 추적합니다.
    private Task RequestStillFrameAsync(TimeSpan position, CancellationToken token = default)
    {
        CancelStillRequest();
        if (_closed || _frameCoordinator is not { } coordinator || _displayPreviewProject is not { } project)
            return Task.CompletedTask;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        _stillCancellation = cancellation;
        var request = PresentStillFrameAsync(coordinator, project, position, _previewVersion,
            _stillRequestVersion, _showingSource, cancellation);
        _stillRequestTask = _stillRequestTask.IsCompleted ? request : Task.WhenAll(_stillRequestTask, request);
        return request;
    }

    // 정지 프레임은 오디오와 재생기 개방을 기다리지 않고 동일 예산의 재사용 비트맵에 표시합니다.
    private async Task PresentStillFrameAsync(VideoPreviewRenderCoordinator coordinator, VideoTimelineProject project,
        TimeSpan position, int previewVersion, long requestVersion, bool source, CancellationTokenSource cancellation)
    {
        try
        {
            var token = cancellation.Token;
            coordinator.SetPosition(position);
            using var pause = coordinator.AcquireInteractionPause();
            using var frame = await coordinator.GetCurrentFrameAsync(position, token);
            var profile = coordinator.Plan.Profile;
            if (!IsCurrentStillRequest(coordinator, previewVersion, requestVersion, token)) return;
            if (_stillBitmap is null || _stillBitmap.PixelWidth != profile.Width || _stillBitmap.PixelHeight != profile.Height)
            {
                // 이전 표시 메모리를 반환한 뒤 새 해상도의 CPU·XAML·표시 복사 공간을 예산에 포함합니다.
                ReleaseStillBitmap();
                var reservation = await _previewMemoryController.Managed.ReserveAsync(checked(profile.FrameBytes * 3), token);
                try
                {
                    if (!IsCurrentStillRequest(coordinator, previewVersion, requestVersion, token)) return;
                    _stillBitmap = new WriteableBitmap(profile.Width, profile.Height);
                    _stillReservation = reservation;
                    reservation = null;
                }
                finally { reservation?.Dispose(); }
            }
            using (var stream = _stillBitmap.PixelBuffer.AsStream()) stream.Write(frame.Pixels.Span);
            _stillBitmap.Invalidate();
            _stillBounds = project.CanvasBounds;
            _stillIsSource = source;
            _stillPresentedFrame = Math.Clamp(coordinator.Plan.FrameIndex(position), 0, coordinator.Plan.TotalFrames - 1);
            _stillPresentedPreviewVersion = previewVersion;
            StillPreviewImage.Source = _stillBitmap;
            StillPreviewImage.Visibility = Visibility.Visible;
            RefreshStillPreviewTransform();
            PreviewBusy.IsActive = false;
            PreviewNoticePanel.Visibility = Visibility.Collapsed;
            UpdatePreviewCacheIndicator(force: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsCurrentStillRequest(coordinator, previewVersion, requestVersion, cancellation.Token)) PreviewFailed(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_stillCancellation, cancellation)) _stillCancellation = null;
            cancellation.Dispose();
        }
    }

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

    // 새 탐색이 오면 현재 화면은 유지하고 미완료 요청의 결과만 폐기합니다.
    private void CancelStillRequest()
    {
        _stillRequestVersion++;
        _stillCancellation?.Cancel();
        _stillCancellation = null;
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
        CancelStillRequest();
        ReleaseStillBitmap();
        _playRequested = _playPresentationPending = false;
    }

    // 오디오까지 준비된 재생기는 최신 탐색 위치에서 영상·소리를 함께 시작합니다.
    private void StartPreparedPlayback()
    {
        if (_closed || !_previewReady) return;
        _playRequested = false;
        _playPresentationStart = _player.PlaybackSession.Position;
        _playPresentationPending = true;
        _player.Play();
        PlayButton.Content = "정지";
    }
}
