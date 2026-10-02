using System.Text.Json.Serialization;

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
    [JsonIgnore] public TimeSpan RawDuration => TimeSpan.FromTicks(Clips.Count == 0 ? 0 :
        checked((long)Clips.Max(c => (decimal)c.Start.Ticks + VideoTimelineLayout.GetClipBaseDuration(c).Ticks)));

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
    // 자르기 영역을 검증하고 보이는 객체의 합집합을 출력 가능한 짝수 크기로 계산한다.
    public static VideoCanvasBounds GetCanvasBounds(VideoTimelineProject project)
    {
        var referencedIds = project.Clips.Where(c => c is not null).Select(c => c.PlacementId).ToHashSet();
        var placements = project.Placements.Where(p => p is not null && referencedIds.Contains(p.Id)).ToArray();
        foreach (var p in project.Placements)
        {
            if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Width) ||
                !double.IsFinite(p.Height) || p.Width <= 0 || p.Height <= 0 ||
                !double.IsFinite(p.X + p.Width) || !double.IsFinite(p.Y + p.Height))
                throw new ArgumentException("화면 배치가 유효하지 않습니다.");
            VideoPlacementCrop.Validate(p.Crop);
            if (p.Crop is not null) _ = VideoPlacementCrop.GetFullBounds(p);
        }
        if (placements.Length == 0) return project.HasContent
            ? project.RetainedCanvasBounds ?? new(0, 0, project.Settings.Width, project.Settings.Height) : new(0, 0, 0, 0);
        var x = Math.Floor(placements.Min(p => p.X));
        var y = Math.Floor(placements.Min(p => p.Y));
        return new(x, y, EvenSize(Math.Ceiling(placements.Max(p => p.X + p.Width)) - x),
            EvenSize(Math.Ceiling(placements.Max(p => p.Y + p.Height)) - y));
    }

    // 정수 올림한 크기를 짝수로 맞추고 정수 범위를 확인한다.
    private static int EvenSize(double size)
    {
        var result = Math.Ceiling(size / 2) * 2;
        if (!double.IsFinite(result) || result <= 0 || result > int.MaxValue)
            throw new ArgumentException("캔버스 크기가 표현 가능한 범위를 벗어납니다.");
        return (int)result;
    }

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
        OutputTime(project.RawDuration.Ticks, project.Settings.PlaybackSpeed).Ticks,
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
    // 원본 비율 유지 모드에서는 잘린 원본의 비율로 실제 영상 영역을 중앙 정렬한다.
    public static VideoPlacement GetContentBounds(VideoPlacement placement, int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) throw new ArgumentException("원본 크기가 유효하지 않습니다.");
        if (placement.Stretch) return placement;
        var crop = placement.Crop ?? new();
        var visibleWidth = sourceWidth * (crop.Right - crop.Left);
        var visibleHeight = sourceHeight * (crop.Bottom - crop.Top);
        var scale = Math.Min(placement.Width / visibleWidth, placement.Height / visibleHeight);
        var width = visibleWidth * scale;
        var height = visibleHeight * scale;
        return placement with { X = placement.X + (placement.Width - width) / 2, Y = placement.Y + (placement.Height - height) / 2, Width = width, Height = height };
    }
}
