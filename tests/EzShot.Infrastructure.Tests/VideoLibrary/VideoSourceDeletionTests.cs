using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed partial class VideoLibraryStoreTests
{
    [Fact]
    // 외부 파일은 보존하고 재시작 후에도 편집 제외와 새 사용권 차단을 유지합니다.
    public async Task RemoveExternal_PreservesFileAndPersistsTimelineExclusion()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.AddExternalAsync(CreateAsset());
        var bytes = File.ReadAllBytes(asset.VideoPath);
        using var lease = store.AcquireLease(asset.Id);
        Assert.True(await store.RemoveExternalFromLibraryAsync(asset.Id));
        Assert.False(await store.RemoveExternalFromLibraryAsync(asset.Id));
        var reopened = new VideoLibraryStore(root);
        await reopened.LoadAsync();
        var retained = Assert.Single(reopened.Assets);
        Assert.True(retained.RemovedFromLibrary);
        Assert.False(retained.SourceDeleted);
        Assert.True(VideoLibraryStore.IsAvailable(retained));
        Assert.Equal(bytes, File.ReadAllBytes(asset.VideoPath));
        Assert.Contains(asset.Id, reopened.RemovedTimelineSourceIds);
        Assert.Empty(reopened.DeletedSourceIds);
        Assert.Throws<InvalidOperationException>(() => reopened.AcquireLease(asset.Id));
        Assert.Throws<InvalidOperationException>(() => store.AcquireLease(asset.Id));
        var importedAgain = await reopened.AddExternalAsync(asset with { Id = Guid.NewGuid() });
        using var nextLease = reopened.AcquireLease(importedAgain.Id);
        Assert.DoesNotContain(importedAgain.Id, reopened.RemovedTimelineSourceIds);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteCapturedSourceAsync(asset.Id));
    }

    [Fact]
    // 캡처 파일·연결 오디오를 삭제하고 재시작 뒤에도 삭제 기록과 사용권 차단을 유지합니다.
    public async Task DeleteCaptured_RemovesFilesAndPersistsTombstone()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("sidecar.wav") });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveExternalFromLibraryAsync(asset.Id));
        using (store.AcquireLease(asset.Id))
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteCapturedSourceAsync(asset.Id));
        Assert.True(await store.DeleteCapturedSourceAsync(asset.Id));
        Assert.False(File.Exists(asset.VideoPath));
        Assert.False(File.Exists(asset.AudioPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(asset.VideoPath)));
        var reopened = new VideoLibraryStore(root);
        await reopened.LoadAsync();
        Assert.Contains(asset.Id, reopened.DeletedSourceIds);
        Assert.True(Assert.Single(reopened.Assets).RemovedFromLibrary);
        Assert.False(await reopened.DeleteCapturedSourceAsync(asset.Id));
        Assert.Throws<InvalidOperationException>(() => reopened.AcquireLease(asset.Id));
    }

    [Fact]
    // 오디오 잠금으로 삭제가 실패하면 영상 이동·목록·삭제 기록을 모두 원래 상태로 유지합니다.
    public async Task DeleteCaptured_LockedAudioRollsBackFilesAndMetadata()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("locked.wav") });
        using (var held = new FileStream(asset.AudioPath!, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteCapturedSourceAsync(asset.Id));
        Assert.Equal(asset, Assert.Single(store.Assets));
        Assert.True(File.Exists(asset.VideoPath));
        Assert.Empty(store.DeletedSourceIds);
        var reopened = new VideoLibraryStore(root);
        await reopened.LoadAsync();
        Assert.Equal(asset, Assert.Single(reopened.Assets));
    }

    [Fact]
    // 영상 또는 오디오 일부만 남아 있어도 남은 캡처 파일까지 정리합니다.
    public async Task DeleteCaptured_MissingAudioStillDeletesVideo()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("missing.wav") });
        File.Delete(asset.AudioPath!);
        Assert.True(await store.DeleteCapturedSourceAsync(asset.Id));
        Assert.False(File.Exists(asset.VideoPath));
        Assert.Contains(asset.Id, store.DeletedSourceIds);
    }

    [Fact]
    // 보관 폴더 전체가 없어졌어도 폴더를 다시 만들지 않고 영구 삭제 기록을 확정합니다.
    public async Task DeleteCaptured_MissingDirectoryDoesNotRecreateFiles()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        var directory = Path.GetDirectoryName(asset.VideoPath)!;
        Directory.Delete(directory, true);
        Assert.True(await store.DeleteCapturedSourceAsync(asset.Id));
        Assert.False(Directory.Exists(directory));
        Assert.Contains(asset.Id, store.DeletedSourceIds);
    }

    [Fact]
    // 확정 뒤 파일 정리 직전에 중단되어도 삭제 저널을 원본 복구로 잘못 해석하지 않습니다.
    public async Task DeleteCaptured_RecoveryFinalizesCommittedDeletion()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        await store.DeleteCapturedSourceAsync(asset.Id);
        var directory = Path.GetDirectoryName(asset.VideoPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, ".delete-video.mkv"), [1, 2, 3, 4]);
        await WriteJournalAsync(Path.Combine(directory, ".delete.json"), asset, 0, true);
        var reopened = new VideoLibraryStore(root);
        await reopened.LoadAsync();
        Assert.False(File.Exists(asset.VideoPath));
        Assert.False(Directory.Exists(directory));
        Assert.Contains(asset.Id, reopened.DeletedSourceIds);
    }

    [Fact]
    // Windows 세션 정리는 이미 삭제된 폴더를 다시 만들지 않고 외부 원본 파일을 보존합니다.
    public async Task ClearSession_DiscardsDeletionRecordsWithoutRecreatingDirectory()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var captured = await store.ImportRecordingAsync(CreateAsset());
        var external = await store.AddExternalAsync(CreateAsset());
        await store.DeleteCapturedSourceAsync(captured.Id);
        await store.ClearWindowsSessionAsync();
        Assert.Empty(store.Assets);
        Assert.False(Directory.Exists(Path.GetDirectoryName(captured.VideoPath)));
        Assert.True(File.Exists(external.VideoPath));
        var reopened = new VideoLibraryStore(root);
        await reopened.LoadAsync();
        Assert.Empty(reopened.Assets);
    }
}
