namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private long _cacheIndicatorRevision = -1;
    private long _nextCacheIndicatorUpdate;
    private long _cacheIndicatorGeneration;
    private Task _cacheIndicatorUpdateTask = Task.CompletedTask;

    // 초당 다섯 번 이하로 하나의 백그라운드 구간 병합만 예약합니다.
    private void UpdatePreviewCacheIndicator(bool force = false)
    {
        if (_closed) return;
        var now = Environment.TickCount64;
        if (!force && now < _nextCacheIndicatorUpdate) return;
        _nextCacheIndicatorUpdate = now + 200;
        if (_showingSource || _frameCoordinator is null)
        {
            Timeline.SetCachedFrames([]);
            _cacheIndicatorRevision = -1;
            return;
        }
        if (!_cacheIndicatorUpdateTask.IsCompleted) return;
        _cacheIndicatorUpdateTask = RefreshPreviewCacheIndicatorAsync(_cacheIndicatorGeneration, _cacheIndicatorRevision);
    }

    // 복사와 병합을 UI 밖에서 수행하고 현재 계획의 최신 결과만 화면에 전달합니다.
    private async Task RefreshPreviewCacheIndicatorAsync(long generation, long revision)
    {
        var snapshot = await Task.Run(() => _previewFrameCache.GetSnapshot(revision));
        if (_closed || _showingSource || generation != _cacheIndicatorGeneration || snapshot is null ||
            !ReferenceEquals(snapshot.Plan, _frameCoordinator?.Plan) || snapshot.Revision != _previewFrameCache.Revision) return;
        _cacheIndicatorRevision = snapshot.Revision;
        Timeline.SetCachedFrames(snapshot.Ranges);
    }

    // 소스나 편집본이 교체되는 즉시 이전 미리보기의 캐시 표시를 지웁니다.
    private void ResetPreviewCacheIndicator()
    {
        _cacheIndicatorRevision = -1;
        _cacheIndicatorGeneration++;
        _nextCacheIndicatorUpdate = 0;
        Timeline.SetCachedFrames([]);
    }
}
