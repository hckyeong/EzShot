using System.Text.Json;
using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed record VideoPreviewProfile(int Width, int Height, int FrameRateNumerator, int FrameRateDenominator, int Divisor)
{
    public long FrameBytes => checked((long)Width * Height * 4);
}

public readonly record struct VideoPreviewFrameKey(Guid ProjectId, VideoPreviewProfile Profile, string SegmentToken, long FrameIndex);

public sealed class VideoPreviewRenderPlan
{
    private readonly Guid _projectId;
    private readonly NativePreviewPlan _native;
    private readonly NativeFrameCachePlan _cachePlan;
    private readonly Dictionary<string, IReadOnlyList<Guid>> _sources = new();
    public VideoPreviewProfile Profile { get; }
    public long TotalFrames { get; }

    // 생성 시 한 번 전달받은 불변 구간을 캐시 연결에 재사용합니다.
    public NativeFrameCachePlan ExportCachePlan() => _cachePlan;

    // 기존 정규화·서술자 형식을 유지하고 구간·키 생성은 Rust 계획에 연결합니다.
    public VideoPreviewRenderPlan(VideoTimelineProject project, int width, int height, int divisor,
        IReadOnlyDictionary<Guid, string> sourceVersions)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sourceVersions);
        if (width <= 0 || height <= 0 || (long)width * height > VideoPreviewQuality.MaximumFrameBytes / 4 ||
            divisor is not (1 or 2 or 4 or 8) || project.Settings.FrameRateNumerator <= 0 || project.Settings.FrameRateDenominator <= 0)
            throw new ArgumentException("미리보기 프로필이 허용 범위를 벗어납니다.");
        _projectId = project.ProjectId;
        project = VideoPreviewCanonicalizer.Normalize(project);
        Profile = new(width, height, project.Settings.FrameRateNumerator, project.Settings.FrameRateDenominator, divisor);
        var clips = project.Tracks.SelectMany(t => project.Clips.Where(c => c.TrackId == t.Id)).ToArray();
        var entries = clips.Select(c => new NativePreviewPlanEntry(c.TrackId, c.AssetId,
            VideoTimelineLayout.GetClipStart(project, c).Ticks, VideoTimelineLayout.GetClipEnd(project, c).Ticks,
            false, JsonSerializer.Serialize(new
            {
                c.AssetId, Version = sourceVersions.TryGetValue(c.AssetId, out var version) ? version : throw new ArgumentException("원본 버전이 없습니다."),
                SourceOrigin = VideoPreviewCanonicalizer.SourceOriginTicks(c),
                Speed = VideoTimelineLayout.GetEffectiveSpeed(project, c),
                Placement = VideoPreviewCanonicalizer.PixelPlacement(project.Placements.Single(p => p.Id == c.PlacementId))
            }))).ToArray();
        var effects = project.EffectTracks.Where(t => t.IsVisible)
            .SelectMany(t => project.Effects.Where(e => e.TrackId == t.Id && e.IsVisible && e.Style.Opacity > 0))
            .Select(e => new NativePreviewPlanEntry(e.TrackId, Guid.Empty, e.Start.Ticks, e.End.Ticks, true,
                JsonSerializer.Serialize(VideoPreviewCanonicalizer.PixelEffect(e))));
        var global = JsonSerializer.Serialize(new { Canvas = project.CanvasBounds, project.Settings.PlaybackSpeed, project.BackgroundColor });
        var identity = new NativeFrameCacheIdentity(_projectId, width, height, Profile.FrameRateNumerator, Profile.FrameRateDenominator, divisor);
        _native = new(identity, VideoTimelineLayout.GetDuration(project).Ticks, global, entries.Concat(effects).ToArray(),
            project.LayerOrder.ToArray(), project.Effects.Select(effect => effect.End.Ticks).ToArray());
        try
        {
            TotalFrames = _native.TotalFrames;
            foreach (var segment in _native.Segments) _sources[segment.Token] = segment.Sources;
            _cachePlan = new(identity, TotalFrames, Array.AsReadOnly(_native.Segments.Select(segment =>
                new NativeFrameCacheSegment(segment.Start, segment.End, segment.Token, _sources[segment.Token])).ToArray()));
        }
        catch { _native.Dispose(); throw; }
    }

    // 불변 Rust 계획의 전체 구간을 비교하며 해시만으로 동일성을 판단하지 않습니다.
    public bool HasSamePixels(VideoPreviewRenderPlan other) => _native.HasSamePixels(other._native);

    // 캐시가 원본 삭제 시 과거 계획의 버퍼까지 정확하게 제거할 수 있도록 사용 원본을 반환합니다.
    public IReadOnlyList<Guid> GetSources(VideoPreviewFrameKey key) => _sources.TryGetValue(key.SegmentToken, out var sources) ? sources : [];

    // 공급자와 같은 반올림을 Rust 시간 계산으로 처리합니다.
    public long FrameIndex(TimeSpan position) => NativePreviewTime.Calculate(NativePreviewTimeKind.SampleFrame,
        position.Ticks, Profile.FrameRateNumerator, Profile.FrameRateDenominator);

    // 재생 시계와 같은 내림을 Rust에서 계산하고 기존 시각 형식으로 반환합니다.
    public TimeSpan PositionAt(long frameIndex) => TimeSpan.FromTicks(NativePreviewTime.Calculate(NativePreviewTimeKind.PresentationTicks,
        frameIndex, Profile.FrameRateNumerator, Profile.FrameRateDenominator));

    // Rust가 찾은 구간의 기존 문자열을 그대로 사용해 프레임별 재생성을 피합니다.
    public VideoPreviewFrameKey GetKey(long frameIndex)
    {
        if (frameIndex < 0 || frameIndex >= TotalFrames) throw new ArgumentOutOfRangeException(nameof(frameIndex));
        var index = _native.SegmentIndex(frameIndex);
        return new(_projectId, Profile, _native.Segments[index].Token, frameIndex);
    }

    // 해시 충돌과 무관하게 현재 구간의 전체 키가 일치하는지 확인한다.
    public bool IsValid(VideoPreviewFrameKey key) => key.FrameIndex >= 0 && key.FrameIndex < TotalFrames &&
        key.ProjectId == _projectId && key.Profile == Profile && GetKey(key.FrameIndex) == key;
}
