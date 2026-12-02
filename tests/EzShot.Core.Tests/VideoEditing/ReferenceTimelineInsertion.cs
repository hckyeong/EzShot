using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

// Rust 연결 전 빈 구간 알고리듬을 검사에만 보존합니다.
internal static class ReferenceTimelineInsertion
{
    // 가장 가까운 후보를 기존 소수 연산·정렬·동률 규칙으로 찾습니다.
    internal static TimeSpan FindStart(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime)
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
            cursor = clip.Start.Ticks + (decimal)ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
        }
        var last = Math.Max(cursor, requested);
        if (last + duration.Ticks <= long.MaxValue) candidates.Add(last);
        if (candidates.Count == 0) throw new ArgumentException("영상을 삽입할 수 있는 시간 범위를 벗어납니다.");
        return TimeSpan.FromTicks(checked((long)candidates.MinBy(value => Math.Abs(value - requested))));
    }
    // 삽입 위치를 원래 출력 시간축의 반올림으로 변환합니다.
    internal static TimeSpan GetPreviewTime(VideoTimelineProject project, Guid trackId, TimeSpan duration, TimeSpan requestedTime) =>
        TimeSpan.FromTicks(checked((long)decimal.Round(FindStart(project, trackId, duration, requestedTime).Ticks / (decimal)project.Settings.PlaybackSpeed)));
}
