using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineValidationTests
{
    private static readonly Guid TrackId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PlacementId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid EffectTrackId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly VideoTimelineTrack Track = new(TrackId, "영상");
    private static readonly VideoPlacement Placement = new(PlacementId, -20, 10, 1920, 1080);
    private static readonly VideoTimelineClip Clip = new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2), TrackId: TrackId, PlacementId: PlacementId);
    private static readonly VideoEffectTrack EffectTrack = new(EffectTrackId, "효과");
    private static readonly VideoEffect Effect = new(Guid.NewGuid(), EffectTrackId, VideoEffectKind.Text, TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 0, 100, 50, new(Text: "한글"));

    // 실제 공개 생성자를 사용하고 각 검사에서 바꾸는 필드만 명시합니다.
    private static VideoTimelineProject Create(int schema = 7, Guid? id = null, VideoProjectSettings? settings = null,
        IReadOnlyList<VideoTimelineClip>? clips = null, IReadOnlyList<VideoTimelineTrack>? tracks = null,
        IReadOnlyList<VideoPlacement>? placements = null, IReadOnlyList<VideoEffect>? effects = null,
        IReadOnlyList<VideoEffectTrack>? effectTracks = null, IReadOnlyList<Guid>? layers = null,
        string background = "#FF000000", VideoCanvasBounds? retained = null, TimeSpan playhead = default,
        double pixels = 80, VideoCompositionView? view = null) =>
        new(id ?? Guid.NewGuid(), schema, settings ?? new(), clips ?? [Clip], playhead, pixels,
            tracks ?? [Track], placements ?? [Placement], view, effects ?? [Effect], effectTracks ?? [EffectTrack], background, retained, layers);

    // 보존한 기존 구현과 오류 종류·메시지·내부 원인을 비교합니다.
    private static Exception? Same(VideoTimelineProject project)
    {
        var expected = Record.Exception(() => ReferenceTimelineEditor.Validate(project));
        var actual = Record.Exception(() => VideoTimelineEditor.Validate(project));
        Assert.Equal(expected?.GetType(), actual?.GetType());
        Assert.Equal(expected?.Message, actual?.Message);
        Assert.Equal(expected?.InnerException?.GetType(), actual?.InnerException?.GetType());
        return actual;
    }

    // 널 프로젝트와 버전 오류가 다른 잘못된 값보다 먼저 보고되는지 검사합니다.
    [Fact]
    public void NullAndSchemaPreserveErrorPriority()
    {
        Assert.IsType<ArgumentNullException>(Same(null!));
        Assert.IsType<NotSupportedException>(Same(Create(schema: 6, id: Guid.Empty, clips: [null!], effects: [null!], background: null!)));
    }

    // 출력·보기 설정의 유한성·양수·시간 경계를 기존 구현과 비교합니다.
    [Fact]
    public void SettingsAndViewRejectInvalidValues()
    {
        VideoTimelineProject[] values = [Create(id: Guid.Empty), Create(playhead: TimeSpan.FromTicks(-1)), Create(pixels: 0), Create(pixels: double.NaN),
            Create(view: new(0)), Create(view: new(double.PositiveInfinity)), Create(view: new(1, double.NaN)), Create(view: new(1, 0, double.NegativeInfinity)),
            Create(clips: [], settings: new(0)), Create(clips: [], settings: new(1920, -1)), Create(settings: new(FrameRateNumerator: 0)),
            Create(settings: new(FrameRateDenominator: -1)), Create(settings: new(PlaybackSpeed: 0)), Create(settings: new(PlaybackSpeed: double.NaN)),
            Create(settings: new(PlaybackSpeed: double.PositiveInfinity))];
        foreach (var value in values) Assert.IsType<ArgumentException>(Same(value));
    }

    // 빈 항목보다 앞선 설정 검사와 식별자·이름 검사의 순서를 보존합니다.
    [Fact]
    public void NullItemsAndDuplicateIdsMatchReference()
    {
        VideoTimelineProject[] values = [Create(clips: [null!]), Create(tracks: [null!]), Create(clips: [], placements: [null!]),
            Create(tracks: [Track, Track]), Create(placements: [Placement, Placement]), Create(clips: [Clip, Clip]),
            Create(clips: [], tracks: [Track with { Id = Guid.Empty }]), Create(clips: [], placements: [Placement with { Id = Guid.Empty }]),
            Create(tracks: [Track with { Name = null! }]), Create(id: Guid.Empty, clips: [null!]),
            Create(tracks: [Track, Track], effects: [null!])];
        foreach (var value in values) Assert.IsType<ArgumentException>(Same(value));
    }

    // 유니코드 공백과 눈에 보이지 않는 비공백·서로게이트를 구분합니다.
    [Fact]
    public void UnicodeWhitespaceAndNamesPreserveUtf16Rules()
    {
        string[] emptyNames = ["", "\t\r\n", "\u0085\u00a0\u1680", "\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a", "\u2028\u2029\u202f\u205f\u3000"];
        foreach (var name in emptyNames)
        {
            Assert.IsType<ArgumentException>(Same(Create(tracks: [Track with { Name = name }])));
            Assert.IsType<ArgumentException>(Same(Create(effectTracks: [EffectTrack with { Name = name }])));
            Assert.IsType<ArgumentException>(Same(Create(effects: [Effect with { Style = Effect.Style with { FontFamily = name } }])));
        }
        foreach (var name in new[] { "\u200b", "\ufeff", "\0", "\ud800", "한글 영상" })
            Assert.Null(Same(Create(tracks: [Track with { Name = name }], effectTracks: [EffectTrack with { Name = name }])));
    }

    // 클립 참조·구간·배속·한 프레임 길이와 시간 오버플로를 비교합니다.
    [Fact]
    public void ClipValidationMatchesTimeAndReferenceErrors()
    {
        VideoTimelineClip[] values = [Clip with { Id = Guid.Empty }, Clip with { AssetId = Guid.Empty }, Clip with { SourceIn = TimeSpan.FromTicks(-1) },
            Clip with { SourceOut = TimeSpan.Zero }, Clip with { GapBefore = TimeSpan.FromTicks(1) }, Clip with { Start = TimeSpan.FromTicks(-1) },
            Clip with { TrackId = Guid.NewGuid() }, Clip with { PlacementId = Guid.NewGuid() }, Clip with { SourceOut = TimeSpan.FromTicks(1) },
            Clip with { Start = TimeSpan.MaxValue }, Clip with { PlaybackSpeed = 0 }, Clip with { PlaybackSpeed = -1 },
            Clip with { PlaybackSpeed = double.NaN }, Clip with { PlaybackSpeed = double.PositiveInfinity }, Clip with { PlaybackSpeed = 1e-28 }];
        foreach (var value in values) Assert.NotNull(Same(Create(clips: [value])));
        Assert.NotNull(Same(Create(settings: new(PlaybackSpeed: 1e-28))));
        Assert.NotNull(Same(Create(settings: new(PlaybackSpeed: double.MaxValue))));
        foreach (var speed in new[] { 0.5, 1, 1.5, 3.0 })
            foreach (var rate in new[] { (10, 1), (24000, 1001), (30000, 1001) })
                Assert.Null(Same(Create(settings: new(FrameRateNumerator: rate.Item1, FrameRateDenominator: rate.Item2, PlaybackSpeed: speed))));
    }

    // 겹침은 같은 트랙에만 적용하고 맞닿은 경계는 그대로 허용합니다.
    [Fact]
    public void VideoAndEffectOverlapPreserveBoundaries()
    {
        var second = Clip with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(2) };
        Assert.Null(Same(Create(clips: [second, Clip])));
        Assert.IsType<ArgumentException>(Same(Create(clips: [Clip, second with { Start = TimeSpan.FromTicks(second.Start.Ticks - 1) }])));
        Assert.Null(Same(Create(clips: [Clip, second with { Start = TimeSpan.Zero, TrackId = EffectTrackId }],
            tracks: [Track, new(EffectTrackId, "다른 영상")], effects: [], effectTracks: [])));
        var effect = Effect with { Id = Guid.NewGuid(), Start = Effect.End, End = TimeSpan.FromSeconds(2) };
        Assert.Null(Same(Create(effects: [effect, Effect])));
        Assert.IsType<ArgumentException>(Same(Create(effects: [Effect, effect with { Start = TimeSpan.FromTicks(effect.Start.Ticks - 1) }])));
    }

    // 공통 레이어·배경·보존 경계 오류를 효과 항목 오류보다 먼저 확인합니다.
    [Fact]
    public void LayersBackgroundAndRetainedBoundsMatchPriority()
    {
        VideoTimelineProject[] values = [Create(layers: []), Create(layers: [TrackId, TrackId]), Create(layers: [TrackId, Guid.NewGuid()]),
            Create(effectTracks: [EffectTrack, EffectTrack]), Create(effectTracks: [EffectTrack with { Id = TrackId }]),
            Create(layers: [], background: null!, effects: [null!]), Create(background: null!), Create(background: "#FFF"),
            Create(background: "#FF00000Ｇ"), Create(background: "#FF00000z"), Create(background: "#FF000000 "),
            Create(clips: [], retained: new(double.NaN, 0, 1, 1)), Create(clips: [], retained: new(0, double.PositiveInfinity, 1, 1)),
            Create(clips: [], retained: new(0, 0, 0, 1)), Create(clips: [], retained: new(0, 0, 1, -1))];
        foreach (var value in values) Assert.IsType<ArgumentException>(Same(value));
        Assert.Null(Same(Create(background: "#aAbBcCdD", retained: new(-100, -200, 2, 4))));
    }

    // 효과의 널 항목·식별자·시간·도형 경계와 정의되지 않은 종류를 검사합니다.
    [Fact]
    public void EffectItemsAndGeometryMatchReference()
    {
        VideoTimelineProject[] projects = [Create(effects: [null!]), Create(effectTracks: [null!], effects: []),
            Create(effectTracks: [EffectTrack with { Id = Guid.Empty }]), Create(effectTracks: [EffectTrack with { Name = null! }]), Create(effects: [Effect, Effect])];
        foreach (var value in projects) Assert.IsType<ArgumentException>(Same(value));
        VideoEffect[] effects = [Effect with { Id = Guid.Empty }, Effect with { TrackId = Guid.NewGuid() }, Effect with { Kind = (VideoEffectKind)7 },
            Effect with { Kind = (VideoEffectKind)(-1) }, Effect with { Start = TimeSpan.FromTicks(-1) }, Effect with { End = TimeSpan.Zero },
            Effect with { End = TimeSpan.FromTicks(1) }, Effect with { X = double.NaN }, Effect with { Y = double.PositiveInfinity },
            Effect with { Width = 0 }, Effect with { Height = -1 }, Effect with { Width = double.NaN },
            Effect with { X = double.MaxValue, Width = double.MaxValue }, Effect with { Style = null! }];
        foreach (var value in effects) Assert.IsType<ArgumentException>(Same(Create(effects: [value])));
        foreach (var kind in Enum.GetValues<VideoEffectKind>()) Assert.Null(Same(Create(effects: [Effect with { Kind = kind }])));
    }

    // 스타일 필드의 널·색상·숫자·정렬 규칙과 허용 경계를 비교합니다.
    [Fact]
    public void EffectStylesMatchReference()
    {
        var s = Effect.Style;
        VideoEffectStyle[] styles = [s with { StrokeColor = null! }, s with { FillColor = "#FFF" }, s with { StrokeWidth = -1 },
            s with { StrokeWidth = double.NaN }, s with { Opacity = -0.1 }, s with { Opacity = 1.1 }, s with { Opacity = double.NaN },
            s with { FontSize = 0 }, s with { FontSize = double.PositiveInfinity }, s with { FontFamily = null! }, s with { Text = null! },
            s with { TextAlignment = null! }, s with { TextAlignment = "left" }, s with { Strength = 0 }, s with { Strength = double.NaN }];
        foreach (var value in styles) Assert.IsType<ArgumentException>(Same(Create(effects: [Effect with { Style = value }])));
        foreach (var alignment in new[] { "Left", "Center", "Right" }) Assert.Null(Same(Create(effects:
            [Effect with { Style = s with { StrokeWidth = 0, Opacity = 0, Text = "\0\ud800한글", TextAlignment = alignment } }])));
    }

    // 사용하지 않는 배치도 검증하고 자르기·캔버스 크기의 기존 예외를 유지합니다.
    [Fact]
    public void PlacementValidationIncludesUnreferencedItems()
    {
        VideoPlacement[] placements = [Placement with { X = double.NaN }, Placement with { Y = double.PositiveInfinity },
            Placement with { Width = 0 }, Placement with { Height = -1 }, Placement with { Width = double.MaxValue, X = double.MaxValue },
            Placement with { Crop = new(-0.1) }, Placement with { Crop = new(Right: 0) }, Placement with { Crop = new(Bottom: double.NaN) }];
        foreach (var value in placements) Assert.NotNull(Same(Create(clips: [], placements: [value])));
        Assert.Null(Same(Create(clips: [], placements: [Placement with { Crop = new(0.1, 0.2, 0.9, 0.8) }])));
    }

    // 잘린 전달 버퍼·길이·불리언·버전 오류가 의미 검사 전에 안전하게 거부되는지 확인합니다.
    [Fact]
    public void MalformedWireInputIsRejectedWithoutReadingPastEnd()
    {
        using var stream = VideoNativeProjectCodec.Encode(Create()); var bytes = stream.ToArray();
        for (var length = 0; length < bytes.Length; length++)
            Assert.Throws<InvalidDataException>(() => NativeTimelineValidation.Validate(bytes.AsSpan(0, length)));
        var wrongMagic = (byte[])bytes.Clone(); wrongMagic[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => NativeTimelineValidation.Validate(wrongMagic));
        var oversizedText = (byte[])bytes.Clone(); Array.Fill(oversizedText, (byte)0xFE, 88, 4);
        Assert.Throws<InvalidDataException>(() => NativeTimelineValidation.Validate(oversizedText));
        var wrongBoolean = (byte[])bytes.Clone(); wrongBoolean[110] = 2;
        Assert.Throws<InvalidDataException>(() => NativeTimelineValidation.Validate(wrongBoolean));
        Assert.Throws<InvalidDataException>(() => NativeTimelineValidation.Validate([.. bytes, 0]));
    }
}
