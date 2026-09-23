namespace EzShot.Core.VideoEditing;

public sealed record VideoTimelineClip(Guid Id, Guid AssetId, TimeSpan SourceIn, TimeSpan SourceOut);

public sealed record VideoProjectSettings(int Width = 1920, int Height = 1080,
    int FrameRateNumerator = 30, int FrameRateDenominator = 1, double PlaybackSpeed = 1);

public sealed class VideoTimelineProject
{
    public const int CurrentSchemaVersion = 1;
    public Guid ProjectId { get; }
    public int SchemaVersion { get; }
    public VideoProjectSettings Settings { get; }
    public IReadOnlyList<VideoTimelineClip> Clips { get; }
    public TimeSpan Playhead { get; }
    public double PixelsPerSecond { get; }

    // 외부 목록의 변경과 분리된 프로젝트 스냅샷을 생성한다.
    public VideoTimelineProject(Guid projectId, int schemaVersion, VideoProjectSettings settings,
        IReadOnlyList<VideoTimelineClip> clips, TimeSpan playhead, double pixelsPerSecond)
    {
        ProjectId = projectId;
        SchemaVersion = schemaVersion;
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Clips = Array.AsReadOnly((clips ?? throw new ArgumentNullException(nameof(clips))).ToArray());
        Playhead = playhead;
        PixelsPerSecond = pixelsPerSecond;
    }

    // 기본 출력 설정의 빈 프로젝트를 생성한다.
    public static VideoTimelineProject Create(VideoProjectSettings? settings = null) =>
        new(Guid.NewGuid(), CurrentSchemaVersion, settings ?? new(), [], TimeSpan.Zero, 80);
}
