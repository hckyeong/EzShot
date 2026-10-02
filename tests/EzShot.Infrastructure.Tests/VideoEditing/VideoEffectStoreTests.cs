using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using System.Text.Json;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoEffectStoreTests
{
    // 효과와 독립 트랙 및 배경과 보존 영역을 저장 후 동일하게 복구한다.
    [Fact]
    public async Task EffectsRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "EzShotEffectTests", Guid.NewGuid() + ".json");
        var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Arrow, TimeSpan.Zero,
            TimeSpan.FromSeconds(3), -10, 20, 100, 40, new(Text: "한글 효과", ArrowAtStart: true), FlipX: true);
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(), [], TimeSpan.Zero, 80,
            effects: [effect], effectTracks: [new(effect.TrackId, "화살표", false)], backgroundColor: "#FF123456",
            retainedCanvasBounds: new(-50, -60, 640, 480));
        try
        {
            var store = new VideoProjectStore(path);
            await store.SaveAsync(project);
            var restored = (await store.LoadAsync())!;
            Assert.Equal(project.Effects, restored.Effects);
            Assert.Equal(project.EffectTracks, restored.EffectTracks);
            Assert.Equal(project.BackgroundColor, restored.BackgroundColor);
            Assert.Equal(project.RetainedCanvasBounds, restored.RetainedCanvasBounds);
        }
        finally { File.Delete(path); }
    }

    // 이전 다섯 형식은 효과 없는 현재 형식으로 기본 배경을 복원한다.
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public async Task LegacyVersionsMigrate(int version)
    {
        var path = Path.Combine(Path.GetTempPath(), "EzShotEffectTests", Guid.NewGuid() + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var project = new VideoTimelineProject(Guid.NewGuid(), version, new(), [], TimeSpan.Zero, 80);
            var node = JsonSerializer.SerializeToNode(project)!.AsObject();
            foreach (var name in new[] { "Effects", "EffectTracks", "BackgroundColor", "RetainedCanvasBounds" }) node.Remove(name);
            await File.WriteAllTextAsync(path, node.ToJsonString());
            var restored = (await new VideoProjectStore(path).LoadAsync())!;
            Assert.Equal(VideoTimelineProject.CurrentSchemaVersion, restored.SchemaVersion);
            Assert.Empty(restored.Effects);
            Assert.Empty(restored.EffectTracks);
            Assert.Equal("#FF000000", restored.BackgroundColor);
        }
        finally { File.Delete(path); }
    }
}

