namespace EzShot.Core.VideoEditing;

public enum VideoTimelineRowKind { Video, Effect, EffectSummary }
public sealed record VideoTimelineRow(Guid TrackId, VideoTimelineRowKind Kind, int LayerIndex, double Height);

public sealed class VideoTimelineRows
{
    public const double EffectRowHeight = 28;
    private readonly double[] _tops;
    public IReadOnlyList<VideoTimelineRow> Items { get; }
    public int Count => _tops.Length - 1;
    public int EffectCount { get; }
    public double EffectHeight => EffectCount * EffectRowHeight;
    public double Height => _tops[^1];

    // 축소된 효과 행과 묶음 간격 뒤에 영상 행의 공통 누적 좌표를 만듭니다.
    public VideoTimelineRows(IEnumerable<bool> expanded, int effectTrackCount = 0, bool effectsCollapsed = false)
    {
        var states = expanded.ToArray();
        EffectCount = effectsCollapsed ? 0 : Math.Max(0, effectTrackCount);
        var tops = new List<double> { EffectCount > 0 ? EffectHeight + 8 : 0 };
        foreach (var value in states) tops.Add(tops[^1] + (value ? 132 : 84));
        _tops = tops.ToArray();
        Items = states.Select((value, index) => new VideoTimelineRow(Guid.Empty, VideoTimelineRowKind.Video, states.Length - 1 - index, value ? 132 : 84)).ToArray();
    }

    // 혼합 레이어의 표시·입력 좌표를 만들고 효과와 요약 행에는 같은 축소 높이를 적용합니다.
    public VideoTimelineRows(VideoTimelineProject project, IReadOnlySet<Guid> expanded, bool effectsCollapsed = false)
    {
        var videos = project.Tracks.Select(track => track.Id).ToHashSet();
        var effects = project.EffectTracks.Select(track => track.Id).ToHashSet();
        var items = new List<VideoTimelineRow>();
        var summaryAdded = false;
        for (var index = project.LayerOrder.Count - 1; index >= 0; index--)
        {
            var id = project.LayerOrder[index];
            if (videos.Contains(id)) items.Add(new(id, VideoTimelineRowKind.Video, index, expanded.Contains(id) ? 132 : 84));
            else if (effects.Contains(id))
            {
                if (!effectsCollapsed) items.Add(new(id, VideoTimelineRowKind.Effect, index, EffectRowHeight));
                else if (!summaryAdded) { items.Add(new(Guid.Empty, VideoTimelineRowKind.EffectSummary, index, EffectRowHeight)); summaryAdded = true; }
            }
        }
        Items = items.ToArray();
        EffectCount = items.Count(item => item.Kind != VideoTimelineRowKind.Video);
        var tops = new List<double> { 0 };
        foreach (var item in items) tops.Add(tops[^1] + item.Height);
        _tops = tops.ToArray();
    }

    // 트랙 식별자를 표시 중인 혼합 행 번호로 바꿉니다.
    public int FindTrack(Guid id) => Items.ToList().FindIndex(item => item.TrackId == id);

    // 펼친 혼합 행 경계를 아래에서 위로 저장되는 삽입 인덱스로 바꿉니다.
    public int LayerBoundary(int boundary) => boundary >= Count ? 0 : Items[Math.Max(0, boundary)].LayerIndex + 1;

    // 마지막 경계까지 포함한 영상 행 시작 좌표를 반환합니다.
    public double Top(int row) => _tops[Math.Clamp(row, 0, Count)];
    // 지정 영상 행의 영상·오디오·간격을 합한 높이를 반환합니다.
    public double RowHeight(int row) => Top(row + 1) - Top(row);
    // 효과 영역과 묶음 간격을 제외하고 경계에서는 아래 영상 행을 선택합니다.
    public int Hit(double y)
    {
        if (y < _tops[0] || y >= Height) return -1;
        var found = Array.BinarySearch(_tops, y);
        return found >= 0 ? found : ~found - 1;
    }
    // 포인터와 가장 가까운 영상 삽입 경계를 반환합니다.
    public int NearestBoundary(double y)
    {
        var row = Hit(y);
        if (row < 0) return y < _tops[0] ? 0 : Count;
        return y - Top(row) <= Top(row + 1) - y ? row : row + 1;
    }
    // 효과 행의 시작 좌표를 영상과 동일한 기준으로 반환합니다.
    public double EffectTop(int row) => Math.Clamp(row, 0, EffectCount) * EffectRowHeight;
    // 효과 묶음 내부에서만 행을 선택합니다.
    public int EffectHit(double y) => y >= 0 && y < EffectHeight ? (int)(y / EffectRowHeight) : -1;
    // 효과 트랙 재정렬과 신규 삽입에 같은 경계를 사용합니다.
    public int EffectNearestBoundary(double y) => Math.Clamp((int)Math.Floor((y + EffectRowHeight / 2) / EffectRowHeight), 0, EffectCount);
}
