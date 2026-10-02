namespace EzShot.Core.VideoEditing;

public sealed class VideoTimelineSelection
{
    internal VideoTimelineProject Snapshot { get; }
    public IReadOnlyList<Guid> AssetIds { get; }

    // 선택한 조각의 불변 편집값만 보관하고 영상 픽셀이나 파일을 복사하지 않습니다.
    internal VideoTimelineSelection(VideoTimelineProject snapshot)
    {
        Snapshot = snapshot;
        AssetIds = Array.AsReadOnly(snapshot.Clips.Select(clip => clip.AssetId).Distinct().ToArray());
    }
}
