using EzShot.Core.VideoEditing;

namespace EzShot.App.Views;

public sealed partial class VideoTimelineControl
{
    private readonly HashSet<Guid> _expandedAudioTracks = [];
    private readonly HashSet<Guid> _selectedPlacementClipIds = [];
    private VideoTimelineRows _rows = new([]);
    private double? _pendingVerticalOffset;
    private List<VideoWaveformRequest> _waveformRequests = [];
    public IReadOnlyList<VideoWaveformRequest> WaveformRequests => _waveformRequests;
    public Func<VideoWaveformRequest, VideoWaveformSlice?>? WaveformSlice { get; set; }

    // 기존 호출은 주 선택을 유지하면서 현재 시각의 선택 클립만 갱신합니다.
    public void SetSelectedPlacementIds(IReadOnlyCollection<Guid> ids) => SetSelectedPlacementIds(ids, _selected);

    // 공유 배치의 다른 컷은 제외하고 주 선택과 현재 활성인 복수 선택 클립만 강조합니다.
    public void SetSelectedPlacementIds(IReadOnlyCollection<Guid> ids, Guid? selectedClip)
    {
        var primaryPlacement = _project.Clips.FirstOrDefault(clip => clip.Id == selectedClip)?.PlacementId;
        var clipIds = VideoTimelineLayout.GetActiveClips(_project, Playhead)
            .Where(clip => clip.PlacementId != primaryPlacement && ids.Contains(clip.PlacementId))
            .Select(clip => clip.Id).ToHashSet();
        if (_selected == selectedClip && _selectedPlacementClipIds.SetEquals(clipIds)) return;
        _selected = selectedClip;
        _selectedPlacementClipIds.Clear();
        _selectedPlacementClipIds.UnionWith(clipIds);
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
    private void RebuildRows() => _rows = new(_project, _expandedAudioTracks, EffectsCollapsed);
    // 오디오가 없는 트랙의 펼침 입력을 비활성화합니다.
    private bool TrackHasAudio(Guid id) => (_trackClips.GetValueOrDefault(id) ?? []).Any(clip => AssetHasAudio?.Invoke(clip.AssetId) == true);
    // 원본이나 공유 배치가 같아도 개별 컷의 식별자로만 선택 테두리를 판별합니다.
    private bool IsClipSelected(VideoTimelineClip clip) => _explicitSelection ? Selection.SelectedClipIds.Contains(clip.Id) : clip.Id == _selected || _selectedPlacementClipIds.Contains(clip.Id);
}
