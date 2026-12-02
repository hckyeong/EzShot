namespace EzShot.Core.VideoEditing;

public static class VideoTimelineInsertion
{
    // Rust가 고른 빈 구간의 기본 시간축 시작을 전달받습니다.
    public static TimeSpan FindStart(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime) =>
        Find(project, trackId, duration, requestedTime, preview: false);

    // 공개 인수 계약을 유지하고 후보 탐색·배속 계산은 네이티브에 맡깁니다.
    private static TimeSpan Find(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime, bool preview)
    {
        if (!project.Tracks.Any(track => track.Id == trackId)) throw new ArgumentException("삽입할 트랙을 찾을 수 없습니다.", nameof(trackId));
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        return TimeSpan.FromTicks(EzShot.NativeBridge.NativeTimelineCommands.InsertStart(VideoNativeTimeline.EditItems(project.Clips),
            trackId, duration.Ticks, requestedTime.Ticks, project.Settings.PlaybackSpeed, preview));
    }

    // 같은 Rust 탐색 결과를 드롭 미리보기의 출력 시간축으로 받습니다.
    public static TimeSpan GetPreviewTime(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime) =>
        Find(project, trackId, duration, requestedTime, preview: true);
}
