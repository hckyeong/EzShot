using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.App.Services;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private int _previewQualityDivisor = VideoPreviewQuality.DefaultDivisor;
    private bool _updatingPreviewQuality;
    private bool _persistPreviewQuality;
    private long _qualityRequest;
    private int _resumePreviewVersion = -1;
    private string? _previewBuildError;
    private bool _qualityTransitionPending;
    private bool _qualityResumeWanted;
    private int _qualityOriginalDivisor;

    // 일반 앱의 마지막 화질을 복원하고 검사 전용 보관소에서는 사용자 설정을 쓰지 않습니다.
    private void InitializePreviewQuality(bool persist)
    {
        _persistPreviewQuality = persist;
        _previewQualityDivisor = persist ? VideoPreviewQuality.Normalize(AppServices.CurrentSettings.VideoPreviewDivisor)
            : VideoPreviewQuality.DefaultDivisor;
        RefreshPreviewQualityInput();
    }

    // 렌더 크기만 바꾸고 보기 배율과 캔버스 좌표는 그대로 사용합니다.
    private (int Width, int Height) GetPreviewDimensions(double width, double height) =>
        VideoPreviewQuality.GetDimensions(width, height, _previewQualityDivisor);

    // 현재 화질 선택을 이벤트 재진입 없이 표시합니다.
    private void RefreshPreviewQualityInput()
    {
        _updatingPreviewQuality = true;
        try { PreviewQualityInput.SelectedIndex = _previewQualityDivisor switch { 1 => 0, 2 => 1, 4 => 2, _ => 3 }; }
        finally { _updatingPreviewQuality = false; }
    }

    // 화질 변경 실패는 편집창을 닫지 않고 상태 영역에 표시합니다.
    private async void PreviewQualityInput_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingPreviewQuality || !_ready || _closed || _closing || _workspaceBusy || _dialogOpen ||
            PreviewQualityInput.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Tag?.ToString(), out var divisor)) return;
        try { await ChangePreviewQualityAsync(divisor); }
        catch (Exception error) { RefreshPreviewQualityInput(); ShowOperationError(error); }
    }

    // 화질과 FPS의 공통 전환 경로를 사용해 동시에 변경해도 최신 선택을 보존합니다.
    private Task ChangePreviewQualityAsync(int divisor) => ChangePreviewSettingsAsync(divisor, _previewFrameRateLimit);

    // 유효 프로필이 같아 공급기를 유지해도 설정을 저장하고 실패하면 직전 화질·FPS로 복원합니다.
    private async Task ChangePreviewSettingsAsync(int divisor, int frameRateLimit)
    {
        if (frameRateLimit is < 0 or > VideoPreviewFrameRate.MaximumLimit) throw new ArgumentOutOfRangeException(nameof(frameRateLimit));
        if (divisor == _previewQualityDivisor && frameRateLimit == _previewFrameRateLimit) return;
        var request = ++_qualityRequest;
        if (!_qualityTransitionPending)
        {
            _qualityOriginalDivisor = _previewQualityDivisor;
            _qualityOriginalFrameRateLimit = _previewFrameRateLimit;
            _qualityResumeWanted = _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        }
        try
        {
            var sourceId = _showingSource ? _sourceAsset : null;
            var dimensions = sourceId is { } id && FindAsset(id) is { } asset
                ? await GetDisplaySizeAsync(asset) : ((double)_editor.Project.CanvasBounds.Width, (double)_editor.Project.CanvasBounds.Height);
            if (dimensions.Item1 > 0 && dimensions.Item2 > 0)
                VideoPreviewQuality.GetDimensions(dimensions.Item1, dimensions.Item2, divisor);
            if (_closed || request != _qualityRequest) return;
            _qualityTransitionPending = true;
            if (!_showingSource && _previewReady)
                _editor.SetViewState(_player.PlaybackSession.Position > _editor.Duration ? _editor.Duration : _player.PlaybackSession.Position, Timeline.PixelsPerSecond);
            _previewQualityDivisor = divisor;
            _previewFrameRateLimit = frameRateLimit;
            RefreshPreviewQualityInput();
            RefreshPreviewFrameRateInput();
            var previousVersion = _previewVersion;
            _resumePreviewVersion = _qualityResumeWanted ? previousVersion + 1 : -1;
            if (sourceId is { } source) await ShowSourceAsync(source);
            else await RebuildProgramAsync();
            if (_closed || request != _qualityRequest) return;
            var version = _previewVersion;
            if (version == previousVersion && _qualityResumeWanted && _previewReady)
            {
                _resumePreviewVersion = -1;
                StartPreparedPlayback();
            }
            bool opened;
            try { opened = _previewCompletion is null || await _previewCompletion.Task.WaitAsync(TimeSpan.FromSeconds(60), _lifetime.Token); }
            catch (OperationCanceledException) { return; }
            catch (TimeoutException) { opened = false; _previewBuildError = "새 미리보기 재생기를 준비하는 시간이 초과했습니다."; }
            if (_closed || request != _qualityRequest || version != _previewVersion) return;
            if (!opened || _previewBuildError is not null)
            {
                var error = _previewBuildError ?? "새 미리보기를 준비하지 못했습니다.";
                _previewQualityDivisor = _qualityOriginalDivisor;
                _previewFrameRateLimit = _qualityOriginalFrameRateLimit;
                RefreshPreviewQualityInput();
                RefreshPreviewFrameRateInput();
                _resumePreviewVersion = _qualityResumeWanted ? _previewVersion + 1 : -1;
                if (sourceId is { } previousSource) await ShowSourceAsync(previousSource);
                else await RebuildProgramAsync();
                throw new InvalidOperationException(error);
            }
            if (_persistPreviewQuality)
                await AppServices.SaveSettingsAsync(AppServices.CurrentSettings with
                { VideoPreviewDivisor = divisor, VideoPreviewFrameRateLimit = frameRateLimit });
        }
        finally
        {
            if (request == _qualityRequest) _qualityTransitionPending = false;
        }
    }

    // 원본 탭과 트림 검수용으로 배속 없는 단일 원본 프로젝트를 만듭니다.
    private static VideoTimelineProject CreateSourcePreviewProject(VideoAsset asset, double width, double height)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), asset.Name);
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, width, height);
        var clip = new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration,
            TrackId: track.Id, PlacementId: placement.Id);
        return new(asset.Id, VideoTimelineProject.CurrentSchemaVersion,
            new VideoProjectSettings(FrameRateNumerator: asset.FrameRateNumerator, FrameRateDenominator: asset.FrameRateDenominator),
            [clip], TimeSpan.Zero, 80, [track], [placement]);
    }
}
