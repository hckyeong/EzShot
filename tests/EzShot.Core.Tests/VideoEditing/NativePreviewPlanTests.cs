using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativePreviewPlanTests
{
    // 겹침·빈 구간·효과 종류·소수 FPS의 전체 구간과 프레임 키를 이전 구현과 비교합니다.
    [Theory]
    [InlineData(24, 1)]
    [InlineData(30000, 1001)]
    [InlineData(60000, 1001)]
    public void LayerIntervalsAndKeysMatchPreviousImplementation(int numerator, int denominator)
    {
        var random = new Random(4917);
        var tracks = Enumerable.Range(0, 4).Select(i => new VideoTimelineTrack(Guid.NewGuid(), $"영상 {i}")).ToArray();
        var placements = Enumerable.Range(0, 3).Select(i => new VideoPlacement(Guid.NewGuid(), i * 20 - 11.5,
            i * 10, 90.25 + i, 60.75, Crop: new(.1, .05, .9, .95))).ToArray();
        var assets = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var clips = Enumerable.Range(0, 16).Select(i => new VideoTimelineClip(Guid.NewGuid(), assets[i % 2],
            TimeSpan.FromTicks(i * 12345), TimeSpan.FromTicks(i * 12345 + random.Next(1, 18) * 1_000_000),
            TrackId: tracks[i % 4].Id, PlacementId: placements[i % 3].Id,
            Start: TimeSpan.FromTicks(random.Next(0, 25) * 1_000_001), PlaybackSpeed: i % 3 == 0 ? 1.37 : 1)).ToArray();
        var effectTracks = new[] { new VideoEffectTrack(Guid.NewGuid(), "표시"), new VideoEffectTrack(Guid.NewGuid(), "숨김", false) };
        var effects = Enumerable.Range(0, 14).Select(i => new VideoEffect(Guid.NewGuid(), effectTracks[i % 2].Id,
            (VideoEffectKind)(i % 7), TimeSpan.FromTicks((i - 1) * 500001), TimeSpan.FromTicks((i + 3) * 1000001),
            i, i + 1, 20, 30, new(Text: "한글 \"<>&+` 😀\n", Opacity: i == 4 ? 0 : .75),
            IsVisible: i != 5, FlipX: i % 2 == 0, FlipY: true)).ToArray();
        var layers = new[] { effectTracks[0].Id, tracks[2].Id, tracks[0].Id, effectTracks[1].Id, tracks[3].Id, tracks[1].Id };
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion,
            new(100, 100, numerator, denominator, 1.13), clips, TimeSpan.Zero, 80, tracks, placements,
            effects: effects, effectTracks: effectTracks, layerOrder: layers);
        Compare(project);
        Compare(new(project.ProjectId, project.SchemaVersion, project.Settings, [], TimeSpan.Zero, 80,
            effects: effects, effectTracks: effectTracks, layerOrder: layers));
        Compare(VideoTimelineProject.Create(project.Settings));
    }

    // 정규화되는 연속 컷과 숨긴 효과의 끝 프레임도 기존 계획과 동일하게 유지합니다.
    [Fact]
    public void CutsAndHiddenEffectEndMatchPreviousImplementation()
    {
        var original = VideoTimelineTestProject.Sequential(new(100, 100, 30000, 1001),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2))]);
        var clip = original.Clips[0];
        var track = new VideoEffectTrack(Guid.NewGuid(), "숨김", false);
        var effect = new VideoEffect(Guid.NewGuid(), track.Id, VideoEffectKind.Blur, TimeSpan.Zero,
            TimeSpan.FromTicks(30_000_001), 0, 0, 10, 10, new());
        Compare(new(original.ProjectId, original.SchemaVersion, original.Settings,
            [clip with { SourceOut = TimeSpan.FromSeconds(1) }, clip with { Id = Guid.NewGuid(),
                SourceIn = TimeSpan.FromSeconds(1), Start = TimeSpan.FromSeconds(1) }],
            TimeSpan.Zero, 80, original.Tracks, original.Placements, effects: [effect], effectTracks: [track]));
    }

    // 네이티브 문자열 이스케이프가 제어 문자·한글·서로게이트까지 기본 JSON 규칙을 보존합니다.
    [Fact]
    public void NativeEscapingMatchesDefaultJsonEncoder()
    {
        var text = new string(Enumerable.Range(0, 128).Select(i => (char)i).ToArray()) + "한글😀\u2028\u2029\ud800x\udfff";
        var layer = Guid.NewGuid();
        var source = Guid.NewGuid();
        using var plan = new NativePreviewPlan(new(Guid.NewGuid(), 2, 2, 30, 1, 1), TimeSpan.TicksPerSecond,
            text, [new(layer, source, 0, TimeSpan.TicksPerSecond, false, text)], [layer], []);
        Assert.Equal(JsonSerializer.Serialize(new { Global = text, Layers = new[] { text } }), plan.Segments[0].Token);
        Assert.Equal(new[] { source }, plan.Segments[0].Sources);
    }

    // 구간 경계·원본 순서와 모든 프레임의 키를 원본 계산 결과와 대조합니다.
    private static void Compare(VideoTimelineProject project)
    {
        var versions = project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, _ => "원본<&>+\"\\😀");
        var before = new ReferencePreviewRenderPlan(project, 100, 100, 4, versions);
        var after = new VideoPreviewRenderPlan(project, 100, 100, 4, versions);
        Assert.Equal(before.TotalFrames, after.TotalFrames);
        var expected = before.ExportCachePlan();
        var actual = after.ExportCachePlan();
        Assert.Equal(expected.Identity, actual.Identity);
        Assert.Equal(expected.Segments.Count, actual.Segments.Count);
        for (var index = 0; index < expected.Segments.Count; index++)
        {
            Assert.Equal(expected.Segments[index].Start, actual.Segments[index].Start);
            Assert.Equal(expected.Segments[index].End, actual.Segments[index].End);
            Assert.Equal(expected.Segments[index].Token, actual.Segments[index].Token);
            Assert.Equal(expected.Segments[index].Sources, actual.Segments[index].Sources);
        }
        for (var frame = 0L; frame < after.TotalFrames; frame++)
        {
            Assert.Equal(before.GetKey(frame), after.GetKey(frame));
            Assert.Equal(before.GetSources(before.GetKey(frame)), after.GetSources(after.GetKey(frame)));
        }
        Assert.True(after.HasSamePixels(new(project, 100, 100, 4, versions)));
    }
}
