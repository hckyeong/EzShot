using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 목록에서 제외하거나 삭제한 원본의 클립을 현재 편집과 양쪽 이력에서 함께 제거합니다.
    public bool ForgetAssets(IReadOnlySet<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        if (!UsedAssetIds.Overlaps(assetIds)) return false;
        project = WithoutAssets(project, assetIds);
        RewriteHistoryWithoutAssets(undo, assetIds);
        RewriteHistoryWithoutAssets(redo, assetIds);
        CurrentHistoryId = Interlocked.Increment(ref nextHistoryId);
        return true;
    }

    // 다른 영상·효과·배치 시각은 보존하며 삭제 원본의 빈 트랙과 화면 객체만 정리합니다.
    public static VideoTimelineProject WithoutAssets(VideoTimelineProject source, IReadOnlySet<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(assetIds);
        var clips = source.Clips.Where(clip => !assetIds.Contains(clip.AssetId)).ToArray();
        if (clips.Length == source.Clips.Count) return source;
        var editor = new ReferenceTimelineEditor(source);
        editor.project = editor.Copy(clips: clips,
            tracks: source.Tracks.Where(track => clips.Any(clip => clip.TrackId == track.Id)).ToArray(),
            placements: source.Placements.Where(placement => clips.Any(clip => clip.PlacementId == placement.Id)).ToArray());
        editor.SetViewState(source.Playhead, source.PixelsPerSecond);
        return editor.Project;
    }

    // 스택 순서와 다른 편집의 이력 식별자를 유지하면서 삭제된 원본 참조만 제거합니다.
    private static void RewriteHistoryWithoutAssets(Stack<HistoryEntry> history, IReadOnlySet<Guid> assetIds)
    {
        var entries = history.Reverse().Select(entry => entry with { Project = WithoutAssets(entry.Project, assetIds) }).ToArray();
        history.Clear();
        foreach (var entry in entries) history.Push(entry);
    }
}
