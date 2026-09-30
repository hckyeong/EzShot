using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

internal static class VideoTimelineTestProject
{
    // 과거 순차 클립을 명시적인 단일 트랙 시험 데이터로 변환한다.
    public static VideoTimelineProject Sequential(VideoProjectSettings settings, IReadOnlyList<VideoTimelineClip> source)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "기존 트랙");
        var placements = new List<VideoPlacement>();
        var clips = new List<VideoTimelineClip>();
        var end = TimeSpan.Zero;
        foreach (var clip in source)
        {
            var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, settings.Width, settings.Height, Stretch: false);
            placements.Add(placement);
            var start = end + clip.GapBefore;
            clips.Add(clip with { TrackId = track.Id, PlacementId = placement.Id, Start = start, GapBefore = TimeSpan.Zero });
            end = start + clip.SourceOut - clip.SourceIn;
        }
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, settings, clips, TimeSpan.Zero, 80, [track], placements);
    }
}
