namespace EzShot.Core.VideoEditing;

// 출력 프로젝트를 보존하면서 미리보기 전용 프레임률 상한을 적용합니다.
public static class VideoPreviewFrameRate
{
    public const int DefaultLimit = 0;
    public const int MaximumLimit = 120;

    // 이전 설정의 누락·범위 오류는 원본 프레임률 사용으로 복원합니다.
    public static int Normalize(int limit) => limit is >= 0 and <= MaximumLimit ? limit : DefaultLimit;

    // 원본보다 높은 프레임률은 만들지 않고 분수 프레임률도 그대로 보존합니다.
    public static VideoTimelineProject CreateProject(VideoTimelineProject project, int limit)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (limit is < 0 or > MaximumLimit) throw new ArgumentOutOfRangeException(nameof(limit));
        var settings = project.Settings;
        if (settings.FrameRateNumerator <= 0 || settings.FrameRateDenominator <= 0)
            throw new ArgumentException("원본 프레임률이 유효하지 않습니다.", nameof(project));
        if (limit == 0 || (long)limit * settings.FrameRateDenominator >= settings.FrameRateNumerator) return project;
        return new(project.ProjectId, project.SchemaVersion,
            settings with { FrameRateNumerator = limit, FrameRateDenominator = 1 },
            project.Clips, project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
            project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
    }
}
