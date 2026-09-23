using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml;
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
    private MediaComposition? _composition;
    private MediaSource? _mediaSource;
    private readonly List<IDisposable> _previewLeases = [];
    private int _previewVersion;
    private bool _showingSource;
    private bool _previewReady;
    private TimeSpan _pendingSeek;
    private TimeSpan _sourcePosition;
    private bool _updatingSeekSlider;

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

    // 이전 미리보기 준비를 취소하고 화면에 현재 준비 상태를 표시합니다.
    private (int Version, CancellationToken Token, CancellationTokenSource Cancellation) BeginPreview(string title)
    {
        CancelTrimPreview();
        _previewCancellation?.Cancel();
        _previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewVersion++;
        _player.Pause();
        _player.Source = null;
        ReleasePreviewResources();
        _previewReady = false;
        PreviewSeekSlider.IsEnabled = false;
        PreviewTitle.Text = title;
        PreviewNoticePanel.Visibility = Visibility.Visible;
        PreviewBusy.IsActive = true;
        PreviewNotice.Text = "미리보기를 준비하는 중입니다. 편집은 계속할 수 있습니다.";
        return (_previewVersion, _previewCancellation.Token, _previewCancellation);
    }

    // 확정한 구간으로 미디어 조합을 구성하고 재생 위치 주변 디코딩은 재생기에 맡깁니다.
    private async Task RebuildProgramAsync()
    {
        if (_closed) return;
        if (_showingSource) _sourcePosition = _player.PlaybackSession.Position;
        _showingSource = false;
        var request = BeginPreview("편집본");
        var leases = new List<IDisposable>();
        MediaSource? source = null;
        try
        {
            var project = _editor.Project;
            if (project.Clips.Count == 0)
            {
                PreviewBusy.IsActive = false;
                PreviewNotice.Text = "오른쪽 영상 목록에서 영상을 끌어 놓으세요.";
                return;
            }
            var composition = new MediaComposition();
            var templates = new Dictionary<Guid, MediaClip>();
            foreach (var clip in project.Clips)
            {
                request.Token.ThrowIfCancellationRequested();
                if (!templates.TryGetValue(clip.AssetId, out var template))
                {
                    var asset = FindAsset(clip.AssetId) ?? throw new FileNotFoundException("편집에 사용한 원본을 찾을 수 없습니다.");
                    leases.Add(_library.AcquireLease(asset.Id));
                    var path = await _media.EnsurePreviewAsync(asset, request.Token);
                    leases.Add(_media.AcquirePreviewLease(path));
                    template = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path)).AsTask(request.Token);
                    templates.Add(asset.Id, template);
                }
                var mediaClip = template.Clone();
                var tolerance = TimeSpan.FromSeconds((double)project.Settings.FrameRateDenominator / project.Settings.FrameRateNumerator);
                if (clip.SourceOut - mediaClip.OriginalDuration > tolerance || clip.SourceIn >= mediaClip.OriginalDuration)
                    throw new InvalidDataException("원본의 실제 길이와 편집 구간이 다릅니다. 원본 파일을 확인하세요.");
                mediaClip.TrimTimeFromStart = clip.SourceIn;
                mediaClip.TrimTimeFromEnd = mediaClip.OriginalDuration > clip.SourceOut ? mediaClip.OriginalDuration - clip.SourceOut : TimeSpan.Zero;
                composition.Clips.Add(mediaClip);
            }
            request.Token.ThrowIfCancellationRequested();
            var ratio = Math.Min(1d, Math.Min(1280d / project.Settings.Width, 720d / project.Settings.Height));
            var stream = composition.GeneratePreviewMediaStreamSource(
                (int)Math.Max(2, project.Settings.Width * ratio), (int)Math.Max(2, project.Settings.Height * ratio));
            source = MediaSource.CreateFromMediaStreamSource(stream);
            if (_closed || request.Version != _previewVersion) return;
            _composition = composition;
            _mediaSource = source;
            source = null;
            _previewLeases.AddRange(leases);
            leases.Clear();
            _pendingSeek = TimeSpan.FromTicks(checked((long)(_editor.Project.Playhead.Ticks * project.Settings.PlaybackSpeed)));
            _player.Source = _mediaSource;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closed && request.Version == _previewVersion) PreviewFailed(ex.Message);
        }
        finally
        {
            source?.Dispose(); foreach (var lease in leases) lease.Dispose();
            if (ReferenceEquals(_previewCancellation, request.Cancellation)) _previewCancellation = null;
            request.Cancellation.Dispose();
        }
    }

    // 목록 클릭은 원본 미리보기만 바꾸고 편집본과 실행 취소 기록을 보존합니다.
    private async Task ShowSourceAsync(Guid id)
    {
        var asset = FindAsset(id);
        if (asset is null || _closed) return;
        Timeline.CancelInteraction();
        var oldAsset = _sourceAsset;
        if (_showingSource) _sourcePosition = _player.PlaybackSession.Position;
        _sourceAsset = id;
        _showingSource = true;
        var request = BeginPreview($"원본 · {asset.Name}");
        IDisposable? lease = null;
        MediaSource? source = null;
        try
        {
            lease = _library.AcquireLease(id);
            var path = await _media.EnsurePreviewAsync(asset, request.Token);
            using var preparationLease = _media.AcquirePreviewLease(path);
            source = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(path));
            request.Token.ThrowIfCancellationRequested();
            if (_closed || request.Version != _previewVersion) return;
            _mediaSource = source; source = null;
            _previewLeases.Add(lease); lease = null;
            _previewLeases.Add(_media.AcquirePreviewLease(path));
            _pendingSeek = oldAsset == id ? _sourcePosition : TimeSpan.Zero;
            _player.Source = _mediaSource;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closed && request.Version == _previewVersion) PreviewFailed(ex.Message); }
        finally
        {
            source?.Dispose(); lease?.Dispose();
            if (ReferenceEquals(_previewCancellation, request.Cancellation)) _previewCancellation = null;
            request.Cancellation.Dispose();
        }
    }

    // 미디어가 준비되면 지원 배속을 확인하고 보존한 위치로 이동합니다.
    private void Player_MediaOpened(MediaPlayer sender, object args)
    {
        var version = Volatile.Read(ref _previewVersion);
        var source = sender.Source;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentPlaybackEvent(version, source)) return;
            var rate = _showingSource ? 1 : _editor.Project.Settings.PlaybackSpeed;
            if (!_player.PlaybackSession.IsSupportedPlaybackRateRange(rate, rate))
            {
                PreviewFailed($"현재 재생기는 {rate}배 미리보기를 지원하지 않습니다. 내보내기는 해당 배속으로 가능합니다.");
                return;
            }
            _player.PlaybackSession.PlaybackRate = rate;
            _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
            _previewReady = true;
            PreviewSeekSlider.IsEnabled = _trimPreviewWanted is null;
            PreviewBusy.IsActive = false;
            PreviewNoticePanel.Visibility = Visibility.Collapsed;
            UpdateTimeText();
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
        DispatcherQueue.TryEnqueue(() => { if (IsCurrentPlaybackEvent(version, source)) { PlayButton.Content = "재생"; UpdateTimeText(); } });
    }

    // 이전 소스의 대기 이벤트가 새 미리보기의 상태를 덮지 않게 합니다.
    private bool IsCurrentPlaybackEvent(int version, IMediaPlaybackSource? source) =>
        !_closed && version == _previewVersion && source is not null && ReferenceEquals(source, _mediaSource);

    // 재생 시계는 위치 표시만 갱신하고 컷 경계를 수동 탐색하지 않습니다.
    private void PreviewTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_previewReady || _closed) return;
        if (!_showingSource && _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            var time = TimeSpan.FromTicks((long)(_player.PlaybackSession.Position.Ticks / _editor.Project.Settings.PlaybackSpeed));
            _editor.SetViewState(time > _editor.Duration ? _editor.Duration : time, Timeline.PixelsPerSecond);
            Timeline.SetPlayhead(_editor.Project.Playhead);
        }
        UpdateTimeText();
    }

    // 원본 또는 편집본 시간 체계에 맞게 현재 시간과 전체 길이를 표시합니다.
    private void UpdateTimeText()
    {
        var position = _showingSource ? _player.PlaybackSession.Position : _editor.Project.Playhead;
        var duration = _showingSource ? FindAsset(_sourceAsset ?? Guid.Empty)?.Duration ?? TimeSpan.Zero : _editor.Duration;
        TimeText.Text = $"{VideoTimelineControl.FormatTime(position.TotalSeconds)} / {VideoTimelineControl.FormatTime(duration.TotalSeconds)}";
        _updatingSeekSlider = true;
        try
        {
            PreviewSeekSlider.Maximum = Math.Max(.001, duration.TotalSeconds);
            PreviewSeekSlider.Value = Math.Clamp(position.TotalSeconds, 0, PreviewSeekSlider.Maximum);
        }
        finally { _updatingSeekSlider = false; }
    }

    // 원본과 편집본에 공통으로 제공하는 탐색 슬라이더를 실제 재생 위치에 연결합니다.
    private async void PreviewSeekSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingSeekSlider || !_ready || !_previewReady || _closed || _trimPreviewWanted is not null) return;
        try
        {
            _player.Pause();
            if (_showingSource)
            {
                _player.PlaybackSession.Position = ClampMediaPosition(TimeSpan.FromSeconds(e.NewValue));
                _sourcePosition = _player.PlaybackSession.Position;
            }
            else await SeekProgramAsync(TimeSpan.FromSeconds(e.NewValue));
            PlayButton.Content = "재생";
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 편집본 탐색은 원본 시간으로 환산하고 이전 미리보기 요청과 충돌하지 않게 합니다.
    private async Task SeekProgramAsync(TimeSpan position)
    {
        _editor.SetViewState(position < TimeSpan.Zero ? TimeSpan.Zero : position > _editor.Duration ? _editor.Duration : position,
            Timeline.PixelsPerSecond);
        _revision++;
        Timeline.SetPlayhead(_editor.Project.Playhead);
        if (_showingSource) await RebuildProgramAsync();
        else
        {
            _player.Pause();
            _pendingSeek = TimeSpan.FromTicks((long)(_editor.Project.Playhead.Ticks * _editor.Project.Settings.PlaybackSpeed));
            if (_previewReady) _player.PlaybackSession.Position = ClampMediaPosition(_pendingSeek);
        }
        PlayButton.Content = "재생";
        UpdateTimeText();
    }

    // 재생 상태와 마지막 위치를 반영해 재생·일시 정지를 전환합니다.
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!_previewReady || _trimPreviewWanted is not null) return;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        { _player.Pause(); PlayButton.Content = "재생"; }
        else
        {
            if (_player.PlaybackSession.Position >= _player.PlaybackSession.NaturalDuration - TimeSpan.FromMilliseconds(5))
                _player.PlaybackSession.Position = TimeSpan.Zero;
            _player.Play(); PlayButton.Content = "정지";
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
        _player.Pause();
        if (_showingSource && FindAsset(_sourceAsset ?? Guid.Empty) is { } asset)
            _player.PlaybackSession.Position = ClampMediaPosition(_player.PlaybackSession.Position +
                TimeSpan.FromSeconds(direction * (double)asset.FrameRateDenominator / asset.FrameRateNumerator));
        else await SeekProgramAsync(_editor.Project.Playhead + TimeSpan.FromSeconds(direction *
            (double)_editor.Project.Settings.FrameRateDenominator / _editor.Project.Settings.FrameRateNumerator));
    }

    // 재생기의 실제 길이를 벗어나지 않도록 탐색 시간을 제한합니다.
    private TimeSpan ClampMediaPosition(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero
        : value > _player.PlaybackSession.NaturalDuration ? _player.PlaybackSession.NaturalDuration : value;

    // 실패한 미리보기의 재생을 멈추고 원본과 편집 데이터는 유지합니다.
    private void PreviewFailed(string message)
    {
        _previewReady = false;
        _player.Pause();
        PreviewBusy.IsActive = false;
        PreviewNotice.Text = $"미리보기를 준비하지 못했습니다. {message}";
        PreviewNoticePanel.Visibility = Visibility.Visible;
    }

    // 닫거나 미리보기를 교체할 때 미디어 소스와 원본 사용권을 해제합니다.
    private void ReleasePreviewResources()
    {
        _mediaSource?.Dispose(); _mediaSource = null;
        _composition = null;
        foreach (var lease in _previewLeases) lease.Dispose();
        _previewLeases.Clear();
    }
}
