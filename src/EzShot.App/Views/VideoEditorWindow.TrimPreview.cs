using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private VideoTimelineRequest? _trimPreviewWanted;
    private CancellationTokenSource? _trimPreviewCancellation;
    private long _trimPreviewVersion;
    private bool _trimPreviewLoading;
    private readonly SemaphoreSlim _trimPreviewSignal = new(0, 1);

    // 트림의 임시 경계만 받아 재생 위치와 원본 선택을 바꾸지 않고 최신 요청을 합칩니다.
    private void Timeline_TrimPreviewRequested(object? sender, VideoTimelineRequest? request)
    {
        if (request is null) { CancelTrimPreview(); return; }
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen ||
            request.Action is not ("trim-start" or "trim-end")) return;
        if (_trimPreviewWanted == request) return;
        _player.Pause();
        PlayButton.Content = "재생";
        PreviewSeekSlider.IsEnabled = false;
        _trimPreviewWanted = request;
        if (_trimPreviewSignal.CurrentCount == 0) _trimPreviewSignal.Release();
        if (_trimPreviewLoading) return;
        _trimPreviewLoading = true;
        _ = PrepareTrimPreviewAsync();
    }

    // 확정·취소·소스 교체·닫기 때 대기 결과를 무효화하고 임시 이미지 참조를 해제합니다.
    private void CancelTrimPreview()
    {
        _trimPreviewVersion++;
        _trimPreviewWanted = null;
        _trimPreviewCancellation?.Cancel();
        TrimPreviewImage.Source = null;
        TrimPreviewOverlay.Visibility = Visibility.Collapsed;
        PreviewSeekSlider.IsEnabled = !_closed && _previewReady;
    }

    // 한 작업자만 원본 프록시를 준비하고 최대 한 장의 최신 경계 프레임을 비동기로 표시합니다.
    private async Task PrepareTrimPreviewAsync()
    {
        try
        {
            while (!_closed && _trimPreviewWanted is { } initial)
            {
                var version = _trimPreviewVersion;
                var clip = _editor.Project.Clips.FirstOrDefault(value => value.Id == initial.Id);
                var asset = clip is null ? null : FindAsset(clip.AssetId);
                if (asset is null) { CancelTrimPreview(); break; }
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _trimPreviewCancellation = cancellation;
                var token = cancellation.Token;
                try
                {
                    using var assetLease = _library.AcquireLease(asset.Id);
                    var path = await _media.EnsurePreviewAsync(asset, token);
                    using var previewLease = _media.AcquirePreviewLease(path);
                    var file = await StorageFile.GetFileFromPathAsync(path).AsTask(token);
                    var mediaClip = await MediaClip.CreateFromFileAsync(file).AsTask(token);
                    var composition = new MediaComposition();
                    composition.Clips.Add(mediaClip);
                    VideoTimelineRequest? processed = null;
                    while (!token.IsCancellationRequested && !_closed && version == _trimPreviewVersion &&
                           _trimPreviewWanted is { } request && request.Id == initial.Id)
                    {
                        if (processed == request)
                        {
                            await _trimPreviewSignal.WaitAsync(token);
                            continue;
                        }
                        processed = request;
                        var position = TrimPreviewPosition(request, asset, mediaClip.OriginalDuration);
                        // 한 축만 지정해 종횡비를 유지하면서 긴 변을 640픽셀로 제한합니다.
                        using var stream = await composition.GetThumbnailAsync(position,
                            asset.Width >= asset.Height ? 640 : 0, asset.Width >= asset.Height ? 0 : 640,
                            VideoFramePrecision.NearestFrame).AsTask(token);
                        if (token.IsCancellationRequested || _closed || version != _trimPreviewVersion ||
                            _trimPreviewWanted != request) continue;
                        var bitmap = new BitmapImage();
                        await bitmap.SetSourceAsync(stream).AsTask(token);
                        if (token.IsCancellationRequested || _closed || version != _trimPreviewVersion ||
                            _trimPreviewWanted != request) continue;
                        TrimPreviewImage.Source = bitmap;
                        TrimPreviewOverlay.Visibility = Visibility.Visible;
                    }
                    if (version == _trimPreviewVersion && _trimPreviewWanted == processed) break;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    if (!_closed && version == _trimPreviewVersion)
                    {
                        CancelTrimPreview();
                        StatusText.Text = $"트림 경계 프레임을 표시하지 못했습니다. {ex.Message}";
                    }
                }
                finally
                {
                    if (ReferenceEquals(_trimPreviewCancellation, cancellation)) _trimPreviewCancellation = null;
                }
            }
        }
        finally { _trimPreviewLoading = false; }
    }

    // 정수 비율로 경계 프레임을 구하고 끝 제외 규칙과 실제 프록시 길이 제한을 적용합니다.
    private static TimeSpan TrimPreviewPosition(VideoTimelineRequest request, VideoAsset asset, TimeSpan duration)
    {
        var frameScale = (decimal)TimeSpan.TicksPerSecond * asset.FrameRateDenominator;
        var boundary = Math.Clamp(request.Time.Ticks, 0, Math.Max(0, duration.Ticks - 1));
        var framePosition = boundary * (decimal)asset.FrameRateNumerator / frameScale;
        var frame = request.Action == "trim-end"
            ? decimal.Ceiling(framePosition) - 1 : decimal.Floor(framePosition);
        var ticks = (long)Math.Clamp(decimal.Round(Math.Max(0, frame) * frameScale / asset.FrameRateNumerator),
            0, Math.Max(0, duration.Ticks - 1));
        return TimeSpan.FromTicks(ticks);
    }
}
