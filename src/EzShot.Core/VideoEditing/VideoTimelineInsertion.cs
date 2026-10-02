namespace EzShot.Core.VideoEditing;

public static class VideoTimelineInsertion
{
    // 새 소스의 전체 길이가 들어가는 가장 가까운 빈 구간을 기준 시간의 정수 틱으로 찾습니다.
    public static TimeSpan FindStart(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime)
    {
        if (!project.Tracks.Any(track => track.Id == trackId)) throw new ArgumentException("삽입할 트랙을 찾을 수 없습니다.", nameof(trackId));
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        var requested = decimal.Round(Math.Max(0, requestedTime.Ticks) * (decimal)project.Settings.PlaybackSpeed);
        decimal cursor = 0;
        var candidates = new List<decimal>();
        foreach (var clip in project.Clips.Where(clip => clip.TrackId == trackId).OrderBy(clip => clip.Start))
        {
            if (clip.Start.Ticks - cursor >= duration.Ticks)
                candidates.Add(Math.Clamp(requested, cursor, clip.Start.Ticks - (decimal)duration.Ticks));
            cursor = clip.Start.Ticks + (decimal)VideoTimelineLayout.GetClipBaseDuration(clip).Ticks;
        }
        var last = Math.Max(cursor, requested);
        if (last + duration.Ticks <= long.MaxValue) candidates.Add(last);
        if (candidates.Count == 0) throw new ArgumentException("영상을 삽입할 수 있는 시간 범위를 벗어납니다.");
        return TimeSpan.FromTicks(checked((long)candidates.MinBy(value => Math.Abs(value - requested))));
    }

    // 삽입 확정과 같은 빈 구간을 미리보기의 출력 시간축으로 반환합니다.
    public static TimeSpan GetPreviewTime(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime) =>
        TimeSpan.FromTicks(checked((long)decimal.Round(FindStart(project, trackId, duration, requestedTime).Ticks / (decimal)project.Settings.PlaybackSpeed)));
}
