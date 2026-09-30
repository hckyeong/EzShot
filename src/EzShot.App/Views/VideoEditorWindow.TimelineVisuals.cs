using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private const int TimelineVisualCacheLimit = 64;
    private readonly Dictionary<Guid, TimelineVisualEntry> _timelineVisualCache = [];
    private Guid[] _timelineVisualWanted = [];
    private VideoWaveformRequest[] _timelineWaveformWanted = [];
    private readonly Dictionary<VideoWaveformRequest, VideoWaveformSlice> _timelineWaveforms = [];
    private Guid _timelineVisualProjectId;
    private long _timelineVisualRevision = -1;
    private long _timelineVisualVersion;
    private long _timelineVisualTouch;
    private bool _timelineVisualLoading;
    private CancellationTokenSource? _timelineVisualCancellation;

    // 타임라인의 가시 원본 요청과 제한된 이미지·파형 캐시를 연결합니다.
    private void InitializeTimelineVisuals()
    {
        Timeline.AssetThumbnail = GetTimelineThumbnail;
        Timeline.AssetWaveform = GetTimelineWaveform;
        Timeline.WaveformSlice = request => _timelineWaveforms.GetValueOrDefault(request);
        Timeline.VisibleAssetsChanged += TimelineVisibleAssetsChanged;
        Closed += TimelineVisualsClosed;
    }

    // 가시 구간이 바뀌면 새로 필요한 원본만 준비하도록 예약합니다.
    private void TimelineVisibleAssetsChanged(object? sender, EventArgs e) => QueueTimelineVisuals();

    // 같은 프로젝트·가시 구간의 중복 요청을 합치고 이전 준비 작업을 취소합니다.
    private void QueueTimelineVisuals()
    {
        if (_closed || _lifetime.IsCancellationRequested) return;
        var projectId = _editor.Project.ProjectId;
        var wanted = Timeline.VisibleAssetIds.Take(TimelineVisualCacheLimit).ToArray();
        var waves = Timeline.WaveformRequests.Distinct().Take(TimelineVisualCacheLimit).ToArray();
        if (_timelineVisualProjectId == projectId && _timelineVisualRevision == _revision &&
            _timelineVisualWanted.SequenceEqual(wanted) && _timelineWaveformWanted.SequenceEqual(waves)) return;
        if (_timelineVisualProjectId != projectId) { _timelineVisualCache.Clear(); _timelineWaveforms.Clear(); }
        _timelineVisualProjectId = projectId;
        _timelineVisualRevision = _revision;
        _timelineVisualWanted = wanted;
        _timelineWaveformWanted = waves;
        foreach (var key in _timelineWaveforms.Keys.Where(key => !waves.Contains(key)).Take(Math.Max(0, _timelineWaveforms.Count - 128)).ToArray())
            _timelineWaveforms.Remove(key);
        _timelineVisualVersion++;
        _timelineVisualCancellation?.Cancel();
        foreach (var id in _timelineVisualCache.Keys.Where(id => FindAsset(id) is null).ToArray())
            _timelineVisualCache.Remove(id);
        if (_timelineVisualLoading) return;
        _timelineVisualLoading = true;
        _ = PrepareTimelineVisualsAsync();
    }

    // 단일 작업자가 최신 가시 목록을 처리해 동시에 여러 원본을 디코딩하지 않습니다.
    private async Task PrepareTimelineVisualsAsync()
    {
        long processedVersion = -1;
        try
        {
            while (!_closed && !_lifetime.IsCancellationRequested && processedVersion != _timelineVisualVersion)
            {
                var version = _timelineVisualVersion;
                var projectId = _timelineVisualProjectId;
                var wanted = _timelineVisualWanted;
                var waves = _timelineWaveformWanted;
                processedVersion = version;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _timelineVisualCancellation = cancellation;
                try
                {
                    foreach (var id in wanted)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        var asset = FindAsset(id);
                        if (asset is null) continue;
                        var entry = await PrepareTimelineVisualAsync(asset, cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (_closed || version != _timelineVisualVersion || projectId != _editor.Project.ProjectId || FindAsset(id) != asset)
                            break;
                        entry.LastUsed = ++_timelineVisualTouch;
                        _timelineVisualCache[id] = entry;
                        while (_timelineVisualCache.Count > TimelineVisualCacheLimit)
                        {
                            var oldest = _timelineVisualCache.MinBy(pair => pair.Value.LastUsed).Key;
                            _timelineVisualCache.Remove(oldest);
                        }
                        Timeline.RefreshVisuals();
                    }
                    foreach (var request in waves)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (_timelineWaveforms.ContainsKey(request) || FindAsset(request.AssetId) is not { } asset) continue;
                        VideoWaveformSlice slice;
                        try
                        {
                            using var lease = _library.AcquireLease(asset.Id);
                            slice = await Task.Run(() => _media.GetWaveformSliceAsync(asset, request, cancellation.Token), cancellation.Token);
                        }
                        catch (Exception ex) when (IsTimelineVisualFailure(ex))
                        {
                            slice = new(request, [], Failed: true);
                        }
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (_closed || version != _timelineVisualVersion) break;
                        _timelineWaveforms[request] = slice;
                        Timeline.RefreshVisuals();
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    // 스크롤·프로젝트 교체로 취소한 결과는 표시하거나 캐시에 추가하지 않습니다.
                }
                finally
                {
                    if (ReferenceEquals(_timelineVisualCancellation, cancellation)) _timelineVisualCancellation = null;
                }
            }
        }
        finally { _timelineVisualLoading = false; }
    }

    // 원본 사용권을 유지하며 썸네일 한 장을 비동기로 준비합니다.
    private async Task<TimelineVisualEntry> PrepareTimelineVisualAsync(VideoAsset asset, CancellationToken cancellationToken)
    {
        var entry = new TimelineVisualEntry(asset);
        try
        {
            using var lease = _library.AcquireLease(asset.Id);
            var available = await Task.Run(() => VideoLibraryStore.IsAvailable(asset), cancellationToken);
            if (!available) return entry;
            if (_timelineVisualCache.TryGetValue(asset.Id, out var existing) && existing.Available && existing.Asset == asset)
                return existing;
            entry.Available = true;
            try
            {
                var path = await Task.Run(() => _media.EnsureThumbnailAsync(asset, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var file = await StorageFile.GetFileFromPathAsync(path);
                using var stream = await file.OpenReadAsync();
                cancellationToken.ThrowIfCancellationRequested();
                var bitmap = new BitmapImage { DecodePixelWidth = 160, DecodePixelHeight = 90 };
                await bitmap.SetSourceAsync(stream);
                cancellationToken.ThrowIfCancellationRequested();
                entry.Thumbnail = bitmap;
            }
            catch (Exception ex) when (IsTimelineVisualFailure(ex))
            {
                // 이미지 준비 실패는 클립 이름 표시를 유지하고 파형 준비와 편집을 막지 않습니다.
            }
            return entry;
        }
        catch (Exception ex) when (IsTimelineVisualFailure(ex))
        {
            // 원본 누락이나 삭제 경합은 자리 표시자로 남기고 실제 편집 상태는 보존합니다.
            return entry;
        }
    }

    // 부가 시각 자료 실패만 처리하고 작업 취소는 호출자에게 전달합니다.
    private static bool IsTimelineVisualFailure(Exception exception) => exception is IOException or
        UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException or NotSupportedException or
        System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException;

    // 메타데이터가 일치하는 현재 원본의 대표 이미지만 반환합니다.
    private ImageSource? GetTimelineThumbnail(Guid id)
    {
        if (!_timelineVisualCache.TryGetValue(id, out var entry) || entry.Asset != FindAsset(id)) return null;
        entry.LastUsed = ++_timelineVisualTouch;
        return entry.Thumbnail;
    }

    // 메타데이터가 일치하는 현재 원본의 고정 크기 파형만 반환합니다.
    private IReadOnlyList<float>? GetTimelineWaveform(Guid id)
    {
        if (!_timelineVisualCache.TryGetValue(id, out var entry) || entry.Asset != FindAsset(id)) return null;
        entry.LastUsed = ++_timelineVisualTouch;
        return entry.Waveform;
    }

    // 종료 시 대기 작업과 이미지 참조를 해제하고 오래된 완료 콜백을 무효화합니다.
    private void TimelineVisualsClosed(object sender, WindowEventArgs args)
    {
        Closed -= TimelineVisualsClosed;
        _timelineVisualVersion++;
        _timelineVisualCancellation?.Cancel();
        _timelineVisualWanted = [];
        _timelineVisualCache.Clear();
        Timeline.VisibleAssetsChanged -= TimelineVisibleAssetsChanged;
        Timeline.AssetThumbnail = null;
        Timeline.AssetWaveform = null;
        Timeline.WaveformSlice = null;
        _timelineWaveforms.Clear();
    }

    private sealed class TimelineVisualEntry
    {
        public VideoAsset Asset { get; }
        public BitmapImage? Thumbnail { get; set; }
        public float[]? Waveform { get; set; }
        public bool Available { get; set; }
        public long LastUsed { get; set; }

        // 원본 메타데이터와 작은 시각 자료만 보관하는 캐시 항목을 만듭니다.
        public TimelineVisualEntry(VideoAsset asset) => Asset = asset;
    }
}
