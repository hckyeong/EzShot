namespace EzShot.Core.VideoEditing;

// 출력 프로젝트를 보존하면서 미리보기 전용 프레임률 상한을 적용합니다.
public static class VideoPreviewFrameRate
{
    public const int DefaultLimit = 0;
    public const int MaximumLimit = 120;

    // 앱 설정과 같은 Rust 정책으로 범위 오류를 원본 프레임률 사용으로 복원합니다.
    public static int Normalize(int limit) => EzShot.NativeBridge.NativeSettingsPolicy.NormalizeValue(1, limit);

    // Rust가 제한 필요성을 판단하고 원본 모델·분수 FPS는 필요한 경우에만 복사합니다.
    public static VideoTimelineProject CreateProject(VideoTimelineProject project, int limit)
    {
        ArgumentNullException.ThrowIfNull(project);
        var settings = project.Settings;
        if (!EzShot.NativeBridge.NativeSettingsPolicy.LimitPreview(settings.FrameRateNumerator, settings.FrameRateDenominator, limit)) return project;
        return new(project.ProjectId, project.SchemaVersion,
            settings with { FrameRateNumerator = limit, FrameRateDenominator = 1 },
            project.Clips, project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
            project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
    }
}
