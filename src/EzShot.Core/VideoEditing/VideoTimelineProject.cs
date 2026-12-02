using System.Text.Json.Serialization;

using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed record VideoTimelineClip(Guid Id, Guid AssetId, TimeSpan SourceIn, TimeSpan SourceOut,
    TimeSpan GapBefore = default, Guid TrackId = default, Guid PlacementId = default, TimeSpan Start = default, double PlaybackSpeed = 1);
public sealed record VideoTimelineTrack(Guid Id, string Name, bool IsMuted = false);
public sealed record VideoPlacement(Guid Id, double X, double Y, double Width, double Height,
    bool PreserveAspect = true, bool Stretch = true, VideoSourceCrop? Crop = null);
public sealed record VideoSourceCrop(double Left = 0, double Top = 0, double Right = 1, double Bottom = 1);
public sealed record VideoCanvasBounds(double X, double Y, int Width, int Height);
public sealed record VideoCompositionView(double Zoom = 1, double OffsetX = 0, double OffsetY = 0);
public sealed record VideoProjectSettings(int Width = 1920, int Height = 1080,
    int FrameRateNumerator = 30, int FrameRateDenominator = 1, double PlaybackSpeed = 1);

public sealed class VideoTimelineProject
{
    public const int CurrentSchemaVersion = 7;
    public Guid ProjectId { get; }
    public int SchemaVersion { get; }
    public VideoProjectSettings Settings { get; }
    public IReadOnlyList<VideoTimelineClip> Clips { get; }
    public IReadOnlyList<VideoTimelineTrack> Tracks { get; }
    public IReadOnlyList<VideoPlacement> Placements { get; }
    public VideoCompositionView CompositionView { get; }
    public IReadOnlyList<VideoEffect> Effects { get; }
    public IReadOnlyList<VideoEffectTrack> EffectTracks { get; }
    public IReadOnlyList<Guid> LayerOrder { get; }
    public string BackgroundColor { get; }
    public VideoCanvasBounds? RetainedCanvasBounds { get; }
    [JsonIgnore] public bool HasContent => Clips.Count > 0 || Effects.Count > 0;
    public TimeSpan Playhead { get; }
    public double PixelsPerSecond { get; }
    [JsonIgnore] public VideoCanvasBounds CanvasBounds => VideoTimelineLayout.GetCanvasBounds(this);
    // 전체 배속 이전 길이를 중간 오버플로를 보존하는 네이티브 집계로 계산합니다.
    [JsonIgnore] public TimeSpan RawDuration => TimeSpan.FromTicks(NativeTimelineTime.Duration(VideoNativeTimeline.Clips(Clips), [], 1, raw: true));

    // 외부 목록의 변경과 분리된 프로젝트 스냅샷을 생성한다.
    public VideoTimelineProject(Guid projectId, int schemaVersion, VideoProjectSettings settings,
        IReadOnlyList<VideoTimelineClip> clips, TimeSpan playhead, double pixelsPerSecond,
        IReadOnlyList<VideoTimelineTrack>? tracks = null, IReadOnlyList<VideoPlacement>? placements = null,
        VideoCompositionView? compositionView = null, IReadOnlyList<VideoEffect>? effects = null,
        IReadOnlyList<VideoEffectTrack>? effectTracks = null, string backgroundColor = "#FF000000",
        VideoCanvasBounds? retainedCanvasBounds = null, IReadOnlyList<Guid>? layerOrder = null)
    {
        ProjectId = projectId;
        SchemaVersion = schemaVersion;
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Clips = Array.AsReadOnly((clips ?? throw new ArgumentNullException(nameof(clips))).ToArray());
        Tracks = Array.AsReadOnly((tracks ?? []).ToArray());
        Placements = Array.AsReadOnly((placements ?? []).ToArray());
        CompositionView = compositionView ?? new();
        Effects = Array.AsReadOnly((effects ?? []).ToArray());
        EffectTracks = Array.AsReadOnly((effectTracks ?? []).ToArray());
        LayerOrder = Array.AsReadOnly((layerOrder ?? Tracks.Where(t => t is not null).Select(t => t.Id)
            .Concat(EffectTracks.Where(t => t is not null).Select(t => t.Id)).ToArray()).ToArray());
        BackgroundColor = backgroundColor;
        RetainedCanvasBounds = retainedCanvasBounds;
        Playhead = playhead;
        PixelsPerSecond = pixelsPerSecond;
        if (schemaVersion == CurrentSchemaVersion && Clips.Count > 0 && Placements.Count > 0)
        {
            var bounds = CanvasBounds;
            Settings = settings with { Width = bounds.Width, Height = bounds.Height };
        }
    }

    // 기본 출력 설정의 빈 프로젝트를 생성한다.
    public static VideoTimelineProject Create(VideoProjectSettings? settings = null) =>
        new(Guid.NewGuid(), CurrentSchemaVersion, settings ?? new(), [], TimeSpan.Zero, 80);
}

public static class VideoTimelineLayout
{
    // 배치·참조 값을 전달하고 Rust가 검증한 짝수 캔버스 경계를 반환합니다.
    public static VideoCanvasBounds GetCanvasBounds(VideoTimelineProject project)
    {
        var placements = project.Placements.Select(VideoNativeGeometry.Spatial).ToArray();
        var referenced = project.Clips.Where(c => c is not null).Select(c => c.PlacementId).ToArray();
        var fallback = project.HasContent ? project.RetainedCanvasBounds ?? new(0, 0, project.Settings.Width, project.Settings.Height) : new(0, 0, 0, 0);
        var result = EzShot.NativeBridge.NativePlacementGeometry.CanvasBounds(placements, referenced,
            new(fallback.X, fallback.Y, fallback.Width, fallback.Height));
        return new(result.X, result.Y, checked((int)result.Width), checked((int)result.Height));
    }

    // 편집 명령의 소수 틱에 Rust 공통 배속·반올림 규칙을 적용합니다.
    internal static TimeSpan OutputTime(decimal ticks, double speed) => TimeSpan.FromTicks(NativeTimelineTime.OutputTime(ticks, speed));

    // 클립 시작 시각을 네이티브 시간 계산에서 받습니다.
    public static TimeSpan GetClipStart(VideoTimelineProject project, VideoTimelineClip clip) => TimeSpan.FromTicks(
        NativeTimelineTime.Calculate(NativeTimelineTimeKind.Start, VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed));
    // 클립 끝의 중간 합과 전체 배속을 Rust에서 계산합니다.
    public static TimeSpan GetClipEnd(VideoTimelineProject project, VideoTimelineClip clip) => TimeSpan.FromTicks(
        NativeTimelineTime.Calculate(NativeTimelineTimeKind.End, VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed));
    // 개별 배속이 적용된 원본 길이를 Rust에서 계산합니다.
    public static TimeSpan GetClipBaseDuration(VideoTimelineClip clip) => TimeSpan.FromTicks(
        NativeTimelineTime.Calculate(NativeTimelineTimeKind.BaseDuration, VideoNativeTimeline.Clip(clip)));
    // 두 단계 배속의 기존 반올림 순서를 네이티브 계산에서 유지합니다.
    public static TimeSpan GetClipDuration(VideoTimelineProject project, VideoTimelineClip clip) => TimeSpan.FromTicks(
        NativeTimelineTime.Calculate(NativeTimelineTimeKind.Duration, VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed));
    // 개별·전체 배속의 유효성 확인과 곱을 Rust에서 처리합니다.
    public static double GetEffectiveSpeed(VideoTimelineProject project, VideoTimelineClip clip) =>
        NativeTimelineTime.EffectiveSpeed(VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed);
    // 원본 시각 역변환과 경계 제한을 한 번의 네이티브 호출로 계산합니다.
    public static TimeSpan GetSourceTime(VideoTimelineProject project, VideoTimelineClip clip, TimeSpan outputTime) => TimeSpan.FromTicks(
        NativeTimelineTime.Calculate(NativeTimelineTimeKind.SourceTime, VideoNativeTimeline.Clip(clip), project.Settings.PlaybackSpeed, outputTime.Ticks));
    // 전체 클립·효과의 끝 시각을 네이티브에서 집계합니다.
    public static TimeSpan GetDuration(VideoTimelineProject project) => TimeSpan.FromTicks(NativeTimelineTime.Duration(
        VideoNativeTimeline.Clips(project.Clips), project.Effects.Select(e => e.End.Ticks).ToArray(), project.Settings.PlaybackSpeed));
    // Rust가 판정한 활성 효과 인덱스를 원래 객체와 레이어 순서에 연결합니다.
    public static IReadOnlyList<VideoEffect> GetActiveEffects(VideoTimelineProject project, TimeSpan outputTime)
    {
        var settings = project.Settings;
        var items = project.Effects.Select(e => e is null ? new NativeTimelineQueryItem(default, default, isNull: true)
            : new NativeTimelineQueryItem(e.TrackId, new(0, e.Start.Ticks, e.End.Ticks, 1), e.IsVisible)).ToArray();
        var tracks = project.EffectTracks.Select(t => t is null ? new NativeTimelineQueryTrack(default, false, true)
            : new NativeTimelineQueryTrack(t.Id, t.IsVisible)).ToArray();
        return NativeTimelineQuery.Active(items, project.LayerOrder.ToArray(), tracks, settings.PlaybackSpeed, outputTime.Ticks,
            settings.FrameRateNumerator, settings.FrameRateDenominator, effects: true).Select(index => project.Effects[checked((int)index)]).ToArray();
    }
    // 트랙별 조회와 시간 비교를 한 번의 Rust 호출로 처리하고 원래 영상 객체를 반환합니다.
    public static IReadOnlyList<VideoTimelineClip> GetActiveClips(VideoTimelineProject project, TimeSpan outputTime)
    {
        var settings = project.Settings;
        var items = project.Clips.Select(c => c is null ? new NativeTimelineQueryItem(default, default, isNull: true)
            : new NativeTimelineQueryItem(c.TrackId, VideoNativeTimeline.Clip(c))).ToArray();
        return NativeTimelineQuery.Active(items, project.LayerOrder.ToArray(), [], settings.PlaybackSpeed, outputTime.Ticks,
            settings.FrameRateNumerator, settings.FrameRateDenominator, effects: false).Select(index => project.Clips[checked((int)index)]).ToArray();
    }
    // 잘린 원본 비율에 맞춘 영상 표시 영역을 Rust에서 계산합니다.
    public static VideoPlacement GetContentBounds(VideoPlacement placement, int sourceWidth, int sourceHeight)
    {
        var result = EzShot.NativeBridge.NativePlacementGeometry.ContentBounds(VideoNativeGeometry.Rect(placement),
            VideoNativeGeometry.Crop(placement.Crop), placement.Stretch, sourceWidth, sourceHeight);
        return placement.Stretch ? placement : VideoNativeGeometry.Apply(placement, result);
    }
}
