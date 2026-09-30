using EzShot.Core.VideoEditing;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private readonly HashSet<Guid> _expandedAudioTracks = [];
    private readonly HashSet<Guid> _selectedPlacements = [];
    private VideoTimelineRows _rows = new([]);
    private double? _pendingVerticalOffset;
    private List<VideoWaveformRequest> _waveformRequests = [];
    public IReadOnlyList<VideoWaveformRequest> WaveformRequests => _waveformRequests;
    public Func<VideoWaveformRequest, VideoWaveformSlice?>? WaveformSlice { get; set; }

    // 캔버스 복수 선택을 클립 테두리에 반영합니다.
    public void SetSelectedPlacementIds(IReadOnlyCollection<Guid> ids)
    {
        if (_selectedPlacements.SetEquals(ids)) return;
        _selectedPlacements.Clear();
        _selectedPlacements.UnionWith(ids);
        Render();
    }

    // 오디오가 있는 트랙만 창 안에서 펼치고 최상단 트랙의 화면 위치를 보존합니다.
    public void ToggleTrackAudio(Guid trackId)
    {
        if (IsInteracting || !TrackHasAudio(trackId)) return;
        var anchorRow = Math.Max(0, _rows.Hit(_scroll.VerticalOffset));
        var anchorOffset = _scroll.VerticalOffset - _rows.Top(anchorRow);
        if (!_expandedAudioTracks.Add(trackId)) _expandedAudioTracks.Remove(trackId);
        RebuildRows();
        _pendingVerticalOffset = _rows.Top(anchorRow) + anchorOffset;
        Render();
        _scroll.InvalidateMeasure();
    }

    // 가시 행의 높이를 하나의 공통 누적 좌표로 갱신합니다.
    private void RebuildRows() => _rows = new(_project.Tracks.Reverse().Select(track => _expandedAudioTracks.Contains(track.Id)));
    // 오디오가 없는 트랙의 펼침 입력을 비활성화합니다.
    private bool TrackHasAudio(Guid id) => (_trackClips.GetValueOrDefault(id) ?? []).Any(clip => AssetHasAudio?.Invoke(clip.AssetId) == true);
    // 단일 선택과 캔버스 복수 선택의 강조를 함께 판별합니다.
    private bool IsClipSelected(VideoTimelineClip clip) => clip.Id == _selected || _selectedPlacements.Contains(clip.PlacementId);
}
