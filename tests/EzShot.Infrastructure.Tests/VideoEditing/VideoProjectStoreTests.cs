using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using System.Text.Json;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoProjectStoreTests
{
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
}
