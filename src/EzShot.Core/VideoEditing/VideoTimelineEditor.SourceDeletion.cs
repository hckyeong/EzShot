namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // 삭제 원본을 Rust의 현재·과거·다시 실행 상태에서 원자적으로 제거합니다.
    public bool ForgetAssets(IReadOnlySet<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        var changed = history.Forget(assetIds.ToArray());
        if (changed == 0) return false;
        if ((changed & 2) != 0)
        {
            var next = VideoNativeProjectCodec.Decode(history.Read());
            Validate(next);
            project = next;
        }
        return true;
    }

    // 독립 스냅샷 정리도 같은 Rust 삭제 규칙으로 실행합니다.
    public static VideoTimelineProject WithoutAssets(VideoTimelineProject source, IReadOnlySet<Guid> assetIds)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(assetIds);
        if (!source.Clips.Any(clip => assetIds.Contains(clip.AssetId))) return source;
        using var editor = new VideoTimelineEditor(source);
        editor.ForgetAssets(assetIds);
        return editor.Project;
    }
}
