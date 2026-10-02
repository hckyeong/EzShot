using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoLayerOrderStoreTests
{
    // 혼합 레이어를 저장하고 다시 읽어도 정확한 영상·효과 순서를 유지한다.
    [Fact]
    public async Task MixedLayersRoundTrip()
    {
        var editor = Create();
        var path = Path.Combine(Path.GetTempPath(), "EzShotLayerTests", Guid.NewGuid() + ".json");
        try
        {
            var store = new VideoProjectStore(path);
            await store.SaveAsync(editor.Project);
            var loaded = (await store.LoadAsync())!;
            Assert.Equal(7, loaded.SchemaVersion);
            Assert.Equal(editor.Project.LayerOrder, loaded.LayerOrder);
            var reopened = new VideoTimelineEditor(loaded);
            var order = loaded.LayerOrder.ToArray();
            reopened.ReorderLayer(order[0], 2);
            reopened.Undo();
            Assert.Equal(order, reopened.Project.LayerOrder);
        }
        finally { File.Delete(path); }
    }

    // 이전 여섯 번째 형식은 영상 뒤 효과의 기존 합성 순서와 모든 효과 속성을 복원한다.
    [Fact]
    public async Task VersionSixPreservesEffectsAndLegacyStack()
    {
        var p = Create().Project;
        var legacy = new VideoTimelineProject(p.ProjectId, 6, p.Settings, p.Clips, p.Playhead, p.PixelsPerSecond,
            p.Tracks, p.Placements, p.CompositionView, p.Effects, p.EffectTracks, "#FF123456", new(-10, -20, 320, 240));
        var node = JsonSerializer.SerializeToNode(legacy)!.AsObject();
        node.Remove("LayerOrder");
        var path = Path.Combine(Path.GetTempPath(), "EzShotLayerTests", Guid.NewGuid() + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await File.WriteAllTextAsync(path, node.ToJsonString());
            var loaded = (await new VideoProjectStore(path).LoadAsync())!;
            Assert.Equal(7, loaded.SchemaVersion);
            Assert.Equal(p.Tracks.Select(t => t.Id).Concat(p.EffectTracks.Select(t => t.Id)), loaded.LayerOrder);
            Assert.Equal(p.Effects, loaded.Effects);
            Assert.Equal(p.EffectTracks, loaded.EffectTracks);
            Assert.Equal("#FF123456", loaded.BackgroundColor);
            Assert.Equal(legacy.RetainedCanvasBounds, loaded.RetainedCanvasBounds);
        }
        finally { File.Delete(path); }
    }

    // 시험용으로 영상 사이에 효과를 끼운 프로젝트를 구성한다.
    private static VideoTimelineEditor Create()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240)));
        editor.InsertAtLayer(Guid.NewGuid(), TimeSpan.FromSeconds(3), TimeSpan.Zero, 320, 240, 0);
        var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text, TimeSpan.Zero,
            TimeSpan.FromSeconds(3), 0, 0, 100, 40, new(Text: "한글"));
        editor.AddEffectAtLayer(effect, 1);
        editor.InsertAtLayer(Guid.NewGuid(), TimeSpan.FromSeconds(3), TimeSpan.Zero, 320, 240, 2);
        return editor;
    }
}
