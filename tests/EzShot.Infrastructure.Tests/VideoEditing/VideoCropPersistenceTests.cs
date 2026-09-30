using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoCropPersistenceTests
{
    // 자르기 있는 현재 형식과 자르기 필드가 없는 이전 형식을 원본 파일 변경 없이 읽습니다.
    [Theory]
    [InlineData(4)] [InlineData(5)]
    public async Task CropRoundTripsAndPreviousVersionKeepsSpeed(int version)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotCropTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
            editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 400, 200, 0, 0);
            editor.SetClipPlaybackSpeed(editor.Project.Clips[0].Id, 1.37);
            if (version == 5) editor.UpdatePlacement(VideoPlacementCrop.Transform(editor.Project.Placements[0], 0, 100, 50));
            var json = JsonSerializer.SerializeToNode(editor.Project)!;
            json["SchemaVersion"] = version;
            if (version == 4) json["Placements"]![0]!.AsObject().Remove("Crop");
            var path = Path.Combine(directory, "project.json");
            await File.WriteAllTextAsync(path, json.ToJsonString());
            var bytes = await File.ReadAllBytesAsync(path);
            var store = new VideoProjectStore(path);
            var loaded = (await store.LoadAsync())!;
            Assert.Equal(VideoTimelineProject.CurrentSchemaVersion, loaded.SchemaVersion);
            Assert.Equal(editor.Project.Placements, loaded.Placements);
            Assert.Equal(1.37, loaded.Clips[0].PlaybackSpeed);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            await store.SaveAsync(loaded);
            Assert.Equal(loaded.Placements, (await store.LoadAsync())!.Placements);
        }
        finally { Directory.Delete(directory, true); }
    }
}
