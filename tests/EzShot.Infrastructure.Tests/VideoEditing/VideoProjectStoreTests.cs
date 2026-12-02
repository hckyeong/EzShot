using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using System.Text.Json;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoProjectStoreTests
{
    // 이전 절대 시간 형식의 배속·배치·뷰 보존과 파일 무변경을 확인합니다.
    [Theory]
    [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public async Task LegacyAbsoluteProjectsKeepSupportedFields(int schema)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            Directory.CreateDirectory(directory);
            var track = new VideoTimelineTrack(Guid.NewGuid(), "이전 영상");
            var placement = new VideoPlacement(Guid.NewGuid(), -10, 20, 320, 240, Stretch: false);
            var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5),
                Start: TimeSpan.FromSeconds(2), TrackId: track.Id, PlacementId: placement.Id, PlaybackSpeed: 1.5);
            var view = new VideoCompositionView(.75, 12, -24);
            var legacy = new VideoTimelineProject(Guid.NewGuid(), schema, new(320, 240), [clip], TimeSpan.FromSeconds(1), 97,
                [track], [placement], view);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(legacy));
            var original = await File.ReadAllBytesAsync(path);
            var loaded = (await new VideoProjectStore(path).LoadAsync())!;
            Assert.Equal(7, loaded.SchemaVersion);
            Assert.Equal(legacy.ProjectId, loaded.ProjectId);
            Assert.Equal(clip with { PlaybackSpeed = schema == 3 ? 1 : clip.PlaybackSpeed }, Assert.Single(loaded.Clips));
            Assert.Equal(track, Assert.Single(loaded.Tracks));
            Assert.Equal(placement, Assert.Single(loaded.Placements));
            Assert.Equal(view, loaded.CompositionView);
            Assert.Equal(legacy.Playhead, loaded.Playhead);
            Assert.Equal(97, loaded.PixelsPerSecond);
            Assert.Empty(loaded.Effects);
            Assert.Empty(loaded.EffectTracks);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 이전 형식은 원본 파일을 수정하지 않고 여백이 없는 현재 편집본으로 읽는다.
    [Fact]
    public async Task LegacyProjectLoadsWithoutRewritingAndNewGapsRoundTrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            Directory.CreateDirectory(directory);
            var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
            var legacy = new VideoTimelineProject(Guid.NewGuid(), 1, new(), [clip], TimeSpan.Zero, 80);
            var json = JsonSerializer.SerializeToNode(legacy)!;
            json["Clips"]![0]!.AsObject().Remove("GapBefore");
            await File.WriteAllTextAsync(path, json.ToJsonString());
            var original = await File.ReadAllBytesAsync(path);
            var store = new VideoProjectStore(path);
            var loaded = (await store.LoadAsync())!;
            Assert.Equal(VideoTimelineProject.CurrentSchemaVersion, loaded.SchemaVersion);
            Assert.Equal(TimeSpan.Zero, loaded.Clips[0].GapBefore);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            var editor = new VideoTimelineEditor(loaded);
            editor.Move(clip.Id, TimeSpan.FromSeconds(3));
            await store.SaveAsync(editor.Project);
            var reopened = (await store.LoadAsync())!;
            Assert.Equal(TimeSpan.FromSeconds(3), reopened.Clips[0].Start);
            Assert.Equal(TimeSpan.FromSeconds(5), new VideoTimelineEditor(reopened).Duration);
            Assert.Equal(original, await File.ReadAllBytesAsync(path + ".bak"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 직전 정상 스냅샷을 보존하고 손상된 현재 파일에서 복구하는지 확인한다.
    [Fact]
    public async Task SaveAndRecoverBackupPreservesMissingAssetReferences()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
            var asset = Guid.NewGuid();
            editor.Insert(asset, TimeSpan.FromSeconds(4), TimeSpan.Zero);
            await store.SaveAsync(editor.Project);
            editor.Split(TimeSpan.FromSeconds(2));
            await store.SaveAsync(editor.Project);
            Assert.Equal(2, (await store.LoadAsync())!.Clips.Count);
            await File.WriteAllTextAsync(path, "손상된 저장 파일");
            var recovered = await store.LoadAsync();
            Assert.Single(recovered!.Clips);
            Assert.Equal(asset, recovered.Clips[0].AssetId);
            await store.SaveAsync(recovered);
            Assert.Single((await store.LoadAsync())!.Clips);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 저장 취소가 기존 정상 파일을 변경하지 않는지 확인한다.
    [Fact]
    public async Task CanceledSavePreservesExistingProject()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            var project = VideoTimelineProject.Create();
            await store.SaveAsync(project);
            var original = await File.ReadAllBytesAsync(path);
            using var source = new CancellationTokenSource();
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(VideoTimelineProject.Create(), source.Token));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 교체 실패가 현재 파일과 백업을 보존하고 임시 파일을 정리하는지 확인한다.
    [Fact]
    public async Task FailedSavePreservesProjectAndBackup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            await store.SaveAsync(VideoTimelineProject.Create());
            await store.SaveAsync(VideoTimelineProject.Create());
            var current = await File.ReadAllBytesAsync(path);
            var backup = await File.ReadAllBytesAsync(path + ".bak");
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(VideoTimelineProject.Create()));
            Assert.Equal(current, await File.ReadAllBytesAsync(path));
            Assert.Equal(backup, await File.ReadAllBytesAsync(path + ".bak"));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 미래 버전 파일은 백업으로 조용히 대체하거나 저장으로 덮어쓰지 않는다.
    [Fact]
    public async Task FutureVersionIsPreservedDuringLoadAndSave()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            var supported = VideoTimelineProject.Create();
            await store.SaveAsync(supported);
            await store.SaveAsync(supported);
            var future = new VideoTimelineProject(Guid.NewGuid(), 99, new(), [], TimeSpan.Zero, 80);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(future));
            var currentBytes = await File.ReadAllBytesAsync(path);
            var backupBytes = await File.ReadAllBytesAsync(path + ".bak");
            await Assert.ThrowsAsync<NotSupportedException>(() => store.LoadAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(supported));
            await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(future));
            Assert.Equal(currentBytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(backupBytes, await File.ReadAllBytesAsync(path + ".bak"));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 손상된 주 파일을 읽는 복구와 취소가 디스크의 파일을 변경하지 않는지 확인한다.
    [Fact]
    public async Task BackupReadAndCanceledLoadDoNotRewriteDisk()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            var project = VideoTimelineProject.Create();
            await store.SaveAsync(project);
            await store.SaveAsync(project);
            await File.WriteAllTextAsync(path, "{\"손상\":");
            var currentBytes = await File.ReadAllBytesAsync(path);
            var backupBytes = await File.ReadAllBytesAsync(path + ".bak");
            Assert.Equal(project.ProjectId, (await store.LoadAsync())!.ProjectId);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(cancel.Token));
            Assert.Equal(currentBytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(backupBytes, await File.ReadAllBytesAsync(path + ".bak"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    // 주 파일이 없으면 백업을 읽고 취소된 최초 저장은 새 파일을 만들지 않는다.
    [Fact]
    public async Task MissingPrimaryAndCanceledFirstSavePreserveBackup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            var store = new VideoProjectStore(path);
            Assert.Null(await store.LoadAsync());
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(VideoTimelineProject.Create(), cancel.Token));
            Assert.False(File.Exists(path));
            var original = VideoTimelineProject.Create();
            await store.SaveAsync(original);
            File.Move(path, path + ".bak");
            var bytes = await File.ReadAllBytesAsync(path + ".bak");
            Assert.Equal(original.ProjectId, (await store.LoadAsync())!.ProjectId);
            Assert.False(File.Exists(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path + ".bak"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    // 이전 빈 구간을 누적 시작으로 이관하고 화면 객체를 원본 비율 유지로 복구한다.
    [Fact]
    public async Task VersionTwoGapsBecomeAbsoluteStartsWithoutChangingSourceFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotProjectTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "project.json");
        try
        {
            Directory.CreateDirectory(directory);
            var clips = new VideoTimelineClip[] {
                new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)),
                new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2)) };
            var legacy = new VideoTimelineProject(Guid.NewGuid(), 2, new(640, 480, PlaybackSpeed: 2), clips, TimeSpan.Zero, 80);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(legacy));
            var bytes = await File.ReadAllBytesAsync(path);
            var store = new VideoProjectStore(path);
            var loaded = (await store.LoadAsync())!;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Equal(new[] { 3d, 7d }, loaded.Clips.Select(c => c.Start.TotalSeconds));
            Assert.All(loaded.Clips, c => Assert.Equal(TimeSpan.Zero, c.GapBefore));
            Assert.Single(loaded.Tracks);
            Assert.Equal(2, loaded.Placements.Count);
            Assert.All(loaded.Placements, p => { Assert.False(p.Stretch); Assert.Equal(640, p.Width); Assert.Equal(480, p.Height); });
            Assert.Equal(TimeSpan.FromSeconds(5.5), VideoTimelineLayout.GetDuration(loaded));
            await store.SaveAsync(loaded);
            var reopened = (await store.LoadAsync())!;
            Assert.Equal(loaded.Clips, reopened.Clips);
            Assert.Equal(loaded.Placements, reopened.Placements);
            Assert.Equal(loaded.Tracks, reopened.Tracks);
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.False(saved.RootElement.TryGetProperty("CanvasBounds", out _));
            Assert.False(saved.RootElement.TryGetProperty("RawDuration", out _));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
