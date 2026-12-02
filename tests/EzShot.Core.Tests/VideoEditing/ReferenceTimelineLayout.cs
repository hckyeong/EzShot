using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;
internal static class ReferenceTimelineLayout
{
    // 기존 공간 계산을 독립 비교 구현에 연결합니다.
    public static VideoCanvasBounds GetCanvasBounds(VideoTimelineProject project) => ReferenceSpatialGeometry.GetCanvasBounds(project);

    // 배속을 적용한 시간을 표현 가능 범위 안에서 계산한다.
    internal static TimeSpan OutputTime(decimal ticks, double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("배속은 유한한 양수여야 합니다.");
        if (ticks == 0) return TimeSpan.Zero;
        try { return TimeSpan.FromTicks(checked((long)decimal.Round(ticks / (decimal)speed))); }
        catch (Exception ex) when (ex is OverflowException or DivideByZeroException)
        { throw new ArgumentException("배속 적용 길이가 표현 가능한 시간 범위를 벗어납니다.", ex); }
    }

    // 클립의 절대 시작에 전체 배속을 적용한다.
    public static TimeSpan GetClipStart(VideoTimelineProject project, VideoTimelineClip clip) => OutputTime(clip.Start.Ticks, project.Settings.PlaybackSpeed);
    // 클립의 절대 끝에 전체 배속을 적용한다.
    public static TimeSpan GetClipEnd(VideoTimelineProject project, VideoTimelineClip clip) => OutputTime((decimal)clip.Start.Ticks + GetClipBaseDuration(clip).Ticks, project.Settings.PlaybackSpeed);
    // 클립 배속만 적용한 전체 배속 이전 길이를 계산한다.
    public static TimeSpan GetClipBaseDuration(VideoTimelineClip clip) => OutputTime((clip.SourceOut - clip.SourceIn).Ticks, clip.PlaybackSpeed);
    // 클립과 전체 배속을 함께 적용한 출력 길이를 계산한다.
    public static TimeSpan GetClipDuration(VideoTimelineProject project, VideoTimelineClip clip) => OutputTime(GetClipBaseDuration(clip).Ticks, project.Settings.PlaybackSpeed);
    // 클립과 전체 배속의 곱이 유한한 양수인지 확인한다.
    public static double GetEffectiveSpeed(VideoTimelineProject project, VideoTimelineClip clip)
    {
        var speed = clip.PlaybackSpeed * project.Settings.PlaybackSpeed;
        if (!double.IsFinite(clip.PlaybackSpeed) || clip.PlaybackSpeed <= 0 || !double.IsFinite(speed) || speed <= 0)
            throw new ArgumentException("클립 배속이 유효하지 않습니다.");
        return speed;
    }
    // 출력 시각을 두 배속과 절대 시작을 반영한 원본 시각으로 변환한다.
    public static TimeSpan GetSourceTime(VideoTimelineProject project, VideoTimelineClip clip, TimeSpan outputTime)
    {
        _ = GetEffectiveSpeed(project, clip);
        if (outputTime <= GetClipStart(project, clip)) return clip.SourceIn;
        if (outputTime >= GetClipEnd(project, clip)) return clip.SourceOut;
        try
        {
            var ticks = clip.SourceIn.Ticks + decimal.Round(((decimal)outputTime.Ticks * (decimal)project.Settings.PlaybackSpeed - clip.Start.Ticks) * (decimal)clip.PlaybackSpeed);
            return TimeSpan.FromTicks((long)Math.Clamp(ticks, clip.SourceIn.Ticks, clip.SourceOut.Ticks));
        }
        catch (OverflowException ex) { throw new ArgumentException("원본 시각이 표현 가능한 범위를 벗어납니다.", ex); }
    }
    // 가장 늦게 끝나는 클립까지의 출력 시간을 계산한다.
    public static TimeSpan GetDuration(VideoTimelineProject project) => TimeSpan.FromTicks(Math.Max(
        OutputTime(RawDuration(project).Ticks, project.Settings.PlaybackSpeed).Ticks,
        project.Effects.Count == 0 ? 0 : project.Effects.Max(e => e.End.Ticks)));
    // 공통 레이어 순서에서 표시 중인 효과를 출력 프레임 기준으로 반환한다.
    public static IReadOnlyList<VideoEffect> GetActiveEffects(VideoTimelineProject project, TimeSpan outputTime)
    {
        var n = project.Settings.FrameRateNumerator;
        var d = project.Settings.FrameRateDenominator;
        var frame = VideoEffectTiming.GetSampleFrame(outputTime, n, d);
        return project.LayerOrder.Select(id => project.EffectTracks.FirstOrDefault(t => t.Id == id)).Where(t => t is { IsVisible: true }).SelectMany(t => project.Effects.Where(e =>
            e.TrackId == t!.Id && e.IsVisible && VideoEffectTiming.GetBoundaryFrame(e.Start, n, d) <= frame &&
            frame < VideoEffectTiming.GetBoundaryFrame(e.End, n, d))).ToArray();
    }
    // 공통 레이어 순서에서 출력 시각에 활성인 영상만 아래부터 반환한다.
    public static IReadOnlyList<VideoTimelineClip> GetActiveClips(VideoTimelineProject project, TimeSpan outputTime) =>
        project.LayerOrder.SelectMany(id => project.Clips.Where(c => c.TrackId == id && GetClipStart(project, c) <= outputTime && outputTime < GetClipEnd(project, c))).ToArray();
    // 기존 영상 정렬 계산을 독립 비교 구현에 연결합니다.
    public static VideoPlacement GetContentBounds(VideoPlacement placement, int width, int height) => ReferenceSpatialGeometry.GetContentBounds(placement, width, height);
    // 원래 전체 배속 이전 길이를 독립 비교용으로 보존합니다.
    internal static TimeSpan RawDuration(VideoTimelineProject project) => TimeSpan.FromTicks(project.Clips.Count == 0 ? 0 :
        checked((long)project.Clips.Max(c => (decimal)c.Start.Ticks + GetClipBaseDuration(c).Ticks)));
}
