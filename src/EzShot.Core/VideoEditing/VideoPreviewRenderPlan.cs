using System.Text.Json;

namespace EzShot.Core.VideoEditing;

public sealed record VideoPreviewProfile(int Width, int Height, int FrameRateNumerator, int FrameRateDenominator, int Divisor)
{
    public long FrameBytes => checked((long)Width * Height * 4);
}

public readonly record struct VideoPreviewFrameKey(Guid ProjectId, VideoPreviewProfile Profile, string SegmentToken, long FrameIndex);

public sealed class VideoPreviewRenderPlan
{
    private readonly Guid _projectId;
    private readonly long[] _boundaries;
    private readonly string[] _tokens;
    private readonly Dictionary<string, Guid[]> _sources = new();
    public VideoPreviewProfile Profile { get; }
    public long TotalFrames { get; }

    // 픽셀에 영향을 주는 상태만 불변 구간 서술자로 고정한다.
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
        TotalFrames = Math.Max(Math.Max(1, FrameIndex(VideoTimelineLayout.GetDuration(project))),
            project.Effects.Count == 0 ? 0 : project.Effects.Max(e => EffectFrameIndex(e.End)));
        var clips = project.Tracks.SelectMany(t => project.Clips.Where(c => c.TrackId == t.Id)).ToArray();
        var entries = clips.Select(c => new
        {
            TrackId = c.TrackId,
            Start = FrameIndex(VideoTimelineLayout.GetClipStart(project, c)),
            End = FrameIndex(VideoTimelineLayout.GetClipEnd(project, c)),
            Descriptor = JsonSerializer.Serialize(new
            {
                c.AssetId, Version = sourceVersions.TryGetValue(c.AssetId, out var version) ? version : throw new ArgumentException("원본 버전이 없습니다."),
                SourceOrigin = VideoPreviewCanonicalizer.SourceOriginTicks(c),
                Speed = VideoTimelineLayout.GetEffectiveSpeed(project, c),
                Placement = VideoPreviewCanonicalizer.PixelPlacement(project.Placements.Single(p => p.Id == c.PlacementId))
            })
        }).ToArray();
        var effects = project.EffectTracks.Where(t => t.IsVisible).SelectMany(t => project.Effects.Where(e => e.TrackId == t.Id && e.IsVisible && e.Style.Opacity > 0)).Select(e => new
        {
            TrackId = e.TrackId,
            Start = EffectFrameIndex(e.Start), End = EffectFrameIndex(e.End),
            Descriptor = JsonSerializer.Serialize(VideoPreviewCanonicalizer.PixelEffect(e))
        }).ToArray();
        _boundaries = entries.Concat(effects).SelectMany(c => new[] { c.Start, c.End }).Append(0).Append(TotalFrames)
            .Where(f => f >= 0 && f <= TotalFrames).Distinct().Order().ToArray();
        var global = JsonSerializer.Serialize(new { Canvas = project.CanvasBounds, project.Settings.PlaybackSpeed, project.BackgroundColor });
        var layerEntries = entries.Concat(effects).ToLookup(c => c.TrackId);
        _tokens = _boundaries.Take(_boundaries.Length - 1).Select(start => JsonSerializer.Serialize(new
        {
            Global = global,
            Layers = project.LayerOrder.SelectMany(id => layerEntries[id].Where(c =>
                c.Start <= start && start < c.End).Select(c => c.Descriptor)).ToArray()
        })).ToArray();
        for (var i = 0; i < _tokens.Length; i++)
            _sources[_tokens[i]] = clips.Where(c => FrameIndex(VideoTimelineLayout.GetClipStart(project, c)) <= _boundaries[i] &&
                _boundaries[i] < FrameIndex(VideoTimelineLayout.GetClipEnd(project, c))).Select(c => c.AssetId).Distinct().ToArray();
    }

    // 전체 구간을 비교하여 해시 충돌 없이 같은 픽셀 시간축인지 판정합니다.
    public bool HasSamePixels(VideoPreviewRenderPlan other) => _projectId == other._projectId && Profile == other.Profile &&
        TotalFrames == other.TotalFrames && _boundaries.SequenceEqual(other._boundaries) && _tokens.SequenceEqual(other._tokens);

    // 캐시가 원본 삭제 시 과거 계획의 버퍼까지 정확하게 제거할 수 있도록 사용 원본을 반환합니다.
    public IReadOnlyList<Guid> GetSources(VideoPreviewFrameKey key) => _sources.TryGetValue(key.SegmentToken, out var sources) ? sources : [];

    // 효과 경계를 실제 표시 시각 이상인 첫 프레임으로 변환한다.
    private long EffectFrameIndex(TimeSpan time) => VideoEffectTiming.GetBoundaryFrame(
        time, Profile.FrameRateNumerator, Profile.FrameRateDenominator);

    // 기존 프레임 공급자와 같은 중간값 올림으로 출력 프레임 번호를 계산한다.
    public long FrameIndex(TimeSpan position) => checked((long)decimal.Round((decimal)position.Ticks * Profile.FrameRateNumerator /
        Profile.FrameRateDenominator / TimeSpan.TicksPerSecond, 0, MidpointRounding.AwayFromZero));

    // 재생 시계와 같은 버림으로 정수 프레임의 표시 시각을 계산한다.
    public TimeSpan PositionAt(long frameIndex) => TimeSpan.FromTicks(checked((long)decimal.Floor(
        (decimal)frameIndex * Profile.FrameRateDenominator * TimeSpan.TicksPerSecond / Profile.FrameRateNumerator)));

    // 정렬된 경계를 이진 검색하여 정확한 내용 서술자를 키에 담는다.
    public VideoPreviewFrameKey GetKey(long frameIndex)
    {
        if (frameIndex < 0 || frameIndex >= TotalFrames) throw new ArgumentOutOfRangeException(nameof(frameIndex));
        var index = Array.BinarySearch(_boundaries, frameIndex);
        if (index < 0) index = ~index - 1;
        return new(_projectId, Profile, _tokens[index], frameIndex);
    }

    // 해시 충돌과 무관하게 현재 구간의 전체 키가 일치하는지 확인한다.
    public bool IsValid(VideoPreviewFrameKey key) => key.FrameIndex >= 0 && key.FrameIndex < TotalFrames &&
        key.ProjectId == _projectId && key.Profile == Profile && GetKey(key.FrameIndex) == key;
}
