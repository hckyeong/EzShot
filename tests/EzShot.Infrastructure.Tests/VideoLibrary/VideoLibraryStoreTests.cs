using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed partial class VideoLibraryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EzShot-library-tests-" + Guid.NewGuid().ToString("N"));

    // 각 검사에서 사용할 독립 임시 작업 폴더를 생성한다.
    public VideoLibraryStoreTests() => Directory.CreateDirectory(_directory);

    // 녹화 원본을 보존하면서 영상과 별도 오디오를 복사하고 재시작한다.
    [Fact]
    public async Task ImportRecording_PreservesSourcesAndRecoversMetadata()
    {
        var input = CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("audio.wav"), AudioOffset = TimeSpan.FromMilliseconds(42) };
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var imported = await store.ImportRecordingAsync(input);
        Assert.True(File.Exists(input.VideoPath));
        Assert.True(File.Exists(input.AudioPath));
        Assert.NotEqual(input.VideoPath, imported.VideoPath);
        Assert.Equal(File.ReadAllBytes(input.VideoPath), File.ReadAllBytes(imported.VideoPath));
        Assert.Equal(File.ReadAllBytes(input.AudioPath!), File.ReadAllBytes(imported.AudioPath!));
        Assert.Equal(VideoAssetOwnership.Managed, imported.Ownership);
        var restarted = new VideoLibraryStore(Path.Combine(_directory, "library"));
        await restarted.LoadAsync();
        Assert.Equal(imported, Assert.Single(restarted.Assets));
    }

    // 외부 원본 삭제는 메타데이터만 제거한다.
    [Fact]
    public async Task DeleteExternal_LeavesExternalFile()
    {
        var input = CreateAsset();
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        await store.AddExternalAsync(input);
        Assert.True(await store.DeleteAsync(input.Id, new HashSet<Guid>()));
        Assert.True(File.Exists(input.VideoPath));
        Assert.Empty(store.Assets);
    }

    // 프로젝트 참조와 사용권이 활성 상태이면 관리 파일 삭제를 차단한다.
    [Fact]
    public async Task DeleteManaged_RespectsReferencesAndLeases()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid> { asset.Id }));
        using (store.AcquireLease(asset.Id))
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.True(await store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.False(File.Exists(asset.VideoPath));
    }

    // 운영체제 파일 잠금으로 삭제가 실패하면 목록과 관리 원본을 모두 유지한다.
    [Fact]
    public async Task DeleteManaged_LockedFilePreservesMetadata()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        using (var held = new FileStream(asset.VideoPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.Equal(asset, Assert.Single(store.Assets));
        Assert.True(File.Exists(asset.VideoPath));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(asset, Assert.Single(restarted.Assets));
    }

    // 다른 항목이 같은 파일을 외부 원본으로 참조하면 관리 원본의 물리 삭제를 막는다.
    [Fact]
    public async Task DeleteManaged_SharedExternalPathPreservesFile()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        await store.AddExternalAsync(asset with { Id = Guid.NewGuid() });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.Equal(2, store.Assets.Count);
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 별도 오디오 잠금으로 두 번째 이동이 실패하면 먼저 이동한 영상도 되돌린다.
    [Fact]
    public async Task DeleteManaged_LockedAudioRestoresVideo()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var input = CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("sidecar.wav") };
        var asset = await store.ImportRecordingAsync(input);
        using (var held = new FileStream(asset.AudioPath!, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.Equal(asset, Assert.Single(store.Assets));
        Assert.True(File.Exists(asset.VideoPath));
        Assert.True(File.Exists(asset.AudioPath));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(asset.VideoPath)!, ".delete-video.mkv")));
    }

    // 삭제 중 목록 저장이 잠금으로 실패해도 원본 파일 위치와 목록을 복원한다.
    [Fact]
    public async Task DeleteManaged_MetadataCommitFailureRestoresFiles()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        using (var held = new FileStream(Path.Combine(root, "library.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.Equal(asset, Assert.Single(store.Assets));
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 재시작은 목록 확정 전 중단된 삭제를 원래 영상 경로로 복구한다.
    [Fact]
    public async Task Load_InterruptedDeletionRestoresIndexedAsset()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        var folder = Path.GetDirectoryName(asset.VideoPath)!;
        await WriteJournalAsync(Path.Combine(folder, ".delete.json"), asset, 0, true);
        File.Move(asset.VideoPath, Path.Combine(folder, ".delete-video.mkv"));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(asset, Assert.Single(restarted.Assets));
        Assert.True(File.Exists(asset.VideoPath));
        Assert.False(File.Exists(Path.Combine(folder, ".delete.json")));
    }

    // 재시작은 목록에서 삭제가 확정된 대기 파일만 정리한다.
    [Fact]
    public async Task Load_CommittedDeletionCleansOnlyStagedFiles()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var input = CreateAsset();
        var asset = await store.ImportRecordingAsync(input);
        var folder = Path.GetDirectoryName(asset.VideoPath)!;
        await WriteJournalAsync(Path.Combine(folder, ".delete.json"), asset, 0, true);
        var staged = Path.Combine(folder, ".delete-video.mkv");
        File.Move(asset.VideoPath, staged);
        var unrelated = Path.Combine(folder, "keep.txt");
        await File.WriteAllTextAsync(unrelated, "유지");
        await File.WriteAllTextAsync(Path.Combine(root, "library.json"), "[]");
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Empty(restarted.Assets);
        Assert.False(File.Exists(staged));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(input.VideoPath));
    }

    // 복사가 완전히 끝난 뒤 등록 직전에 중단된 관리 원본은 목록에 복구한다.
    [Fact]
    public async Task Load_CompletedUnindexedImportRecoversRegistration()
    {
        var root = Path.Combine(_directory, "library");
        var input = CreateAsset();
        var folder = Path.Combine(root, "assets", input.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        var asset = input with { Ownership = VideoAssetOwnership.Managed, VideoPath = Path.Combine(folder, "video.mkv") };
        File.Copy(input.VideoPath, asset.VideoPath);
        await WriteJournalAsync(Path.Combine(folder, ".import.json"), asset, 4, true);
        var store = new VideoLibraryStore(root);
        await store.LoadAsync();
        Assert.Equal(asset, Assert.Single(store.Assets));
        Assert.True(File.Exists(input.VideoPath));
        Assert.False(File.Exists(Path.Combine(folder, ".import.json")));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(asset, Assert.Single(restarted.Assets));
    }

    // 완료 전 중단된 복사본만 정리하며 입력 원본과 소유 근거 없는 폴더는 유지한다.
    [Fact]
    public async Task Load_IncompleteImportRemovesOnlyOwnedPartialCopy()
    {
        var root = Path.Combine(_directory, "library");
        var input = CreateAsset();
        var folder = Path.Combine(root, "assets", input.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        var asset = input with { Ownership = VideoAssetOwnership.Managed, VideoPath = Path.Combine(folder, "video.mkv") };
        await File.WriteAllBytesAsync(asset.VideoPath, new byte[2]);
        await WriteJournalAsync(Path.Combine(folder, ".import.json"), asset, 4, false);
        var unknown = Path.Combine(root, "assets", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(unknown);
        var kept = Path.Combine(unknown, "video.mkv");
        await File.WriteAllBytesAsync(kept, new byte[2]);
        var store = new VideoLibraryStore(root);
        await store.LoadAsync();
        Assert.Empty(store.Assets);
        Assert.False(File.Exists(asset.VideoPath));
        Assert.True(File.Exists(input.VideoPath));
        Assert.True(File.Exists(kept));
        Assert.Equal(input.Id, (await store.ImportRecordingAsync(input)).Id);
    }

    // 외부 파일을 가리키도록 조작된 복구 기록은 실제 파일을 삭제하지 못한다.
    [Fact]
    public async Task Load_UnsafeDeletionJournalPreservesExternalFile()
    {
        var root = Path.Combine(_directory, "library");
        var asset = CreateAsset() with { Ownership = VideoAssetOwnership.Managed };
        var folder = Path.Combine(root, "assets", asset.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        await WriteJournalAsync(Path.Combine(folder, ".delete.json"), asset, 0, true);
        var store = new VideoLibraryStore(root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 삭제할 원본의 이전 가져오기 기록이 남아도 다음 시작에서 재등록하지 않는다.
    [Fact]
    public async Task DeleteManaged_RemovesStaleImportJournalBeforeDeletion()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        await WriteJournalAsync(Path.Combine(Path.GetDirectoryName(asset.VideoPath)!, ".import.json"), asset, 4, true);
        Assert.True(await store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Empty(restarted.Assets);
    }

    // 저장 위치 변경은 이후 녹화에만 적용되고 기존 원본과 카탈로그는 이동하지 않는다.
    [Fact]
    public async Task RecordingDirectory_ChangesOnlyFutureImportsAndPersists()
    {
        var root = Path.Combine(_directory, "library");
        var selected = Path.Combine(_directory, "selected-disk");
        Directory.CreateDirectory(selected);
        var unrelated = Path.Combine(selected, "user-video.mp4");
        await File.WriteAllBytesAsync(unrelated, new byte[9]);
        var store = new VideoLibraryStore(root);
        var original = await store.ImportRecordingAsync(CreateAsset());
        var oldDirectory = store.CurrentRecordingDirectory;
        await store.ChangeRecordingDirectoryAsync(selected);
        var current = store.CurrentRecordingDirectory;
        Assert.StartsWith(Path.Combine(selected, "EzShotRecordings") + Path.DirectorySeparatorChar, current);
        var next = await store.ImportRecordingAsync(CreateAsset());
        Assert.StartsWith(current + Path.DirectorySeparatorChar, next.VideoPath);
        Assert.StartsWith(oldDirectory + Path.DirectorySeparatorChar, original.VideoPath);
        Assert.True(File.Exists(original.VideoPath));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(Path.Combine(root, "library.json")));
        Assert.False(File.Exists(Path.Combine(current, "library.json")));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(current, restarted.CurrentRecordingDirectory);
        Assert.Equal(2, restarted.Assets.Count);
        await restarted.ChangeRecordingDirectoryAsync(oldDirectory);
        Assert.Equal(oldDirectory, restarted.CurrentRecordingDirectory);
        Assert.True(File.Exists(next.VideoPath));
        Assert.True(await restarted.DeleteAsync(original.Id, new HashSet<Guid>()));
        Assert.True(await restarted.DeleteAsync(next.Id, new HashSet<Guid>()));
        Assert.True(File.Exists(unrelated));
    }

    // 보관 용량은 모든 관리 루트의 영상과 별도 오디오만 계산하고 외부 참조를 중복 합산하지 않는다.
    [Fact]
    public async Task ManagedStorageBytes_CountsManagedFilesAcrossRootsOnly()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var first = await store.ImportRecordingAsync(CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("volume.wav") });
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "other-disk"));
        var second = await store.ImportRecordingAsync(CreateAsset());
        await store.AddExternalAsync(first with { Id = Guid.NewGuid() });
        await store.AddExternalAsync(CreateAsset());
        Assert.Equal(12, store.ManagedStorageBytes);
        File.Delete(second.VideoPath);
        Assert.Equal(8, store.ManagedStorageBytes);
    }

    // 폴더 변경이 취소되거나 설정 저장에 실패하면 이전 현재 위치와 모든 원본을 유지한다.
    [Fact]
    public async Task RecordingDirectory_CancellationAndCommitFailurePreserveSelection()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.ImportRecordingAsync(CreateAsset());
        var previous = store.CurrentRecordingDirectory;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "cancelled"), cancellation.Token));
        using (var held = new FileStream(Path.Combine(root, "library-storage.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAnyAsync<IOException>(() => store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "blocked")));
        Assert.Equal(previous, store.CurrentRecordingDirectory);
        Assert.True(File.Exists(asset.VideoPath));
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(previous, restarted.CurrentRecordingDirectory);
        Assert.Equal(asset, Assert.Single(restarted.Assets));
    }

    // 설정의 이전 백업을 복원해도 누적 루트 기록으로 새 디스크의 기존 원본을 인식한다.
    [Fact]
    public async Task RecordingDirectory_BackupRecoveryRetainsNewRootOwnership()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        await store.LoadAsync();
        var originalDirectory = store.CurrentRecordingDirectory;
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "new-disk"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        await File.WriteAllTextAsync(Path.Combine(root, "library-storage.json"), "{broken");
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(originalDirectory, restarted.CurrentRecordingDirectory);
        Assert.Equal(asset, Assert.Single(restarted.Assets));
        Assert.True(await restarted.DeleteAsync(asset.Id, new HashSet<Guid>()));
    }

    // 소유 표시가 제거된 사용자 디스크 폴더는 원본 삭제와 새 가져오기를 허용하지 않는다.
    [Fact]
    public async Task RecordingDirectory_MissingOwnershipMarkerPreservesSources()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "disk"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        File.Delete(Path.Combine(store.CurrentRecordingDirectory, ".ezshot-owner.json"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        var input = CreateAsset();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportRecordingAsync(input));
        Assert.True(File.Exists(asset.VideoPath));
        Assert.True(File.Exists(input.VideoPath));
        Assert.Equal(asset, Assert.Single(store.Assets));
    }

    // 같은 사용자 폴더를 골라도 서로 다른 카탈로그의 원본 영역은 분리한다.
    [Fact]
    public async Task RecordingDirectory_DifferentCatalogsHaveDistinctOwnedSubfolders()
    {
        var selected = Path.Combine(_directory, "shared-selection");
        var first = new VideoLibraryStore(Path.Combine(_directory, "library1"));
        var second = new VideoLibraryStore(Path.Combine(_directory, "library2"));
        await first.ChangeRecordingDirectoryAsync(selected);
        await second.ChangeRecordingDirectoryAsync(selected);
        Assert.NotEqual(first.CurrentRecordingDirectory, second.CurrentRecordingDirectory);
        var firstAsset = await first.ImportRecordingAsync(CreateAsset());
        var secondAsset = await second.ImportRecordingAsync(CreateAsset());
        Assert.True(await first.DeleteAsync(firstAsset.Id, new HashSet<Guid>()));
        Assert.True(File.Exists(secondAsset.VideoPath));
    }

    // 선택한 디스크의 완료된 가져오기 저널도 기본 루트와 동일하게 복구한다.
    [Fact]
    public async Task RecordingDirectory_NewRootImportJournalRecovers()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "journal-disk"));
        var input = CreateAsset();
        var folder = Path.Combine(store.CurrentRecordingDirectory, input.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        var asset = input with { VideoPath = Path.Combine(folder, "video.mkv"), Ownership = VideoAssetOwnership.Managed };
        File.Copy(input.VideoPath, asset.VideoPath);
        await WriteJournalAsync(Path.Combine(folder, ".import.json"), asset, 4, true);
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(asset, Assert.Single(restarted.Assets));
        Assert.True(File.Exists(input.VideoPath));
    }

    // 손상된 기본 목록 뒤의 백업도 외부 경로를 관리 파일로 가장할 수 없다.
    [Fact]
    public async Task Load_UnsafeManagedBackupPreservesExternalFile()
    {
        var root = Path.Combine(_directory, "library");
        Directory.CreateDirectory(root);
        var asset = CreateAsset() with { Ownership = VideoAssetOwnership.Managed };
        await File.WriteAllTextAsync(Path.Combine(root, "library.json"), "{broken");
        await File.WriteAllTextAsync(Path.Combine(root, "library.json.bak"), System.Text.Json.JsonSerializer.Serialize(new[] { asset }));
        var store = new VideoLibraryStore(root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 손상된 기본 메타데이터는 직전 유효한 백업에서 복구한다.
    [Fact]
    public async Task Load_CorruptMetadataUsesBackup()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var first = await store.AddExternalAsync(CreateAsset());
        await store.AddExternalAsync(CreateAsset());
        await File.WriteAllTextAsync(Path.Combine(root, "library.json"), "{broken");
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(first, Assert.Single(restarted.Assets));
        await restarted.AddExternalAsync(CreateAsset());
        Assert.Equal(first.Id, (System.Text.Json.JsonSerializer.Deserialize<VideoAsset[]>(await File.ReadAllTextAsync(Path.Combine(root, "library.json.bak"))))![0].Id);
    }

    // 누락된 원본과 미완료 복사 잔여물은 재시작 시 삭제하지 않는다.
    [Fact]
    public async Task Load_MissingSourcesAndInterruptedFilesArePreserved()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.AddExternalAsync(CreateAsset());
        File.Delete(asset.VideoPath);
        var orphan = Path.Combine(root, "library.interrupted.tmp");
        await File.WriteAllTextAsync(orphan, "partial");
        var restarted = new VideoLibraryStore(root);
        await restarted.LoadAsync();
        Assert.Equal(asset, Assert.Single(restarted.Assets));
        Assert.False(VideoLibraryStore.IsAvailable(asset));
        Assert.True(File.Exists(orphan));
    }

    // 사전 취소 요청은 원본이나 보관소 메타데이터를 변경하지 않는다.
    [Fact]
    public async Task Import_CancellationLeavesSourceAndNoRegistration()
    {
        var input = CreateAsset();
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ImportRecordingAsync(input, source.Token));
        Assert.True(File.Exists(input.VideoPath));
        Assert.Empty(store.Assets);
    }

    // 메타데이터 쓰기 실패 후에도 입력 원본과 기존 목록을 유지한다.
    [Fact]
    public async Task Import_IndexCommitFailurePreservesOriginal()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        await store.LoadAsync();
        Directory.CreateDirectory(Path.Combine(root, "library.json"));
        var input = CreateAsset();
        await Assert.ThrowsAnyAsync<IOException>(() => store.ImportRecordingAsync(input));
        Assert.True(File.Exists(input.VideoPath));
        Assert.Empty(store.Assets);
        Assert.False(Directory.Exists(Path.Combine(root, "assets", input.Id.ToString("N"))));
    }

    // 기존 미완료 원본 폴더와 관계없는 파일은 중복 가져오기 실패로 삭제하지 않는다.
    [Fact]
    public async Task Import_ExistingAssetDirectoryIsNeverDeleted()
    {
        var root = Path.Combine(_directory, "library");
        var input = CreateAsset();
        var existing = Path.Combine(root, "assets", input.Id.ToString("N"));
        Directory.CreateDirectory(existing);
        var sentinel = Path.Combine(existing, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep");
        var store = new VideoLibraryStore(root);
        await Assert.ThrowsAsync<IOException>(() => store.ImportRecordingAsync(input));
        Assert.True(File.Exists(sentinel));
    }

    // 조작된 관리 경로는 거부하고 외부 원본은 보존한다.
    [Fact]
    public async Task Load_ManagedPathOutsideLibraryIsRejected()
    {
        var root = Path.Combine(_directory, "library");
        Directory.CreateDirectory(root);
        var asset = CreateAsset() with { Ownership = VideoAssetOwnership.Managed };
        await File.WriteAllTextAsync(Path.Combine(root, "library.json"), System.Text.Json.JsonSerializer.Serialize(new[] { asset }));
        var store = new VideoLibraryStore(root);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 목록 스냅샷은 다음 등록 이후에도 바뀌지 않는다.
    [Fact]
    public async Task Assets_AreImmutableSnapshots()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        await store.AddExternalAsync(CreateAsset());
        var snapshot = store.Assets;
        await store.AddExternalAsync(CreateAsset());
        Assert.Single(snapshot);
        Assert.Equal(2, store.Assets.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<VideoAsset>)snapshot).Clear());
    }

    // 여러 등록과 재로드가 겹쳐도 사용권과 모든 등록을 유지한다.
    [Fact]
    public async Task ConcurrentLoadsAndWrites_PreserveLeaseAndRegistrations()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.AddExternalAsync(CreateAsset());
        using var lease = store.AcquireLease(asset.Id);
        var descriptors = Enumerable.Range(0, 8).Select(_ => CreateAsset()).ToArray();
        await Task.WhenAll(descriptors.Select(item => store.AddExternalAsync(item)).Cast<Task>()
            .Concat(Enumerable.Range(0, 8).Select(_ => store.LoadAsync())));
        Assert.Equal(9, store.Assets.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
    }

    // 영상 복사 후 별도 오디오 열기에 실패해도 입력 원본을 모두 보존한다.
    [Fact]
    public async Task Import_AudioCopyFailureLeavesSourcesAndNoPartialManagedFiles()
    {
        var root = Path.Combine(_directory, "library");
        var input = CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("locked.wav") };
        var store = new VideoLibraryStore(root);
        using (var locked = new FileStream(input.AudioPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => store.ImportRecordingAsync(input));
        Assert.True(File.Exists(input.VideoPath));
        Assert.True(File.Exists(input.AudioPath));
        Assert.Empty(store.Assets);
        Assert.False(Directory.Exists(Path.Combine(root, "assets", input.Id.ToString("N"))));
    }

    // 잘못된 길이와 프레임률 및 오디오 조합을 등록 전에 거부한다.
    [Fact]
    public void Validate_RejectsInvalidDescriptor()
    {
        var asset = CreateAsset();
        Assert.Throws<ArgumentException>(() => (asset with { Duration = TimeSpan.Zero }).Validate());
        Assert.Throws<ArgumentException>(() => (asset with { Width = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (asset with { FrameRateDenominator = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (asset with { AudioKind = VideoAudioKind.Sidecar }).Validate());
        Assert.Throws<ArgumentException>(() => (asset with { AudioPath = CreateFile("invalid.wav") }).Validate());
    }

    // 관리 루트가 이동하면 기존 물리 삭제 경로가 실패하는 원인을 재현한다.
    [Fact]
    public async Task MissingManagedRoot_ReproducesDeletionFailure()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset());
        var managedRoot = Path.GetDirectoryName(Path.GetDirectoryName(asset.VideoPath))!;
        Directory.Move(managedRoot, managedRoot + "-moved");
        await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(asset.Id, new HashSet<Guid>()));
        Assert.Contains(store.Assets, item => item.Id == asset.Id);
        Assert.False(Directory.Exists(managedRoot));
        using var lease = store.AcquireLease(asset.Id);
        Assert.True(await store.RemoveMissingFromLibraryAsync(asset.Id));
        Assert.True(Assert.Single(store.Assets).RemovedFromLibrary);
        Assert.False(Directory.Exists(managedRoot));
        var restarted = new VideoLibraryStore(Path.Combine(_directory, "library"));
        await restarted.LoadAsync();
        Assert.Equal(asset with { RemovedFromLibrary = true }, Assert.Single(restarted.Assets));
    }

    // 오디오만 누락된 항목을 제외해도 남은 영상과 기존 원본은 변경하지 않는다.
    [Fact]
    public async Task RemoveMissingSidecar_PreservesVideoAndRejectsAvailableAsset()
    {
        var store = new VideoLibraryStore(Path.Combine(_directory, "library"));
        var asset = await store.ImportRecordingAsync(CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = CreateFile("missing-audio.wav") });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveMissingFromLibraryAsync(asset.Id));
        File.Delete(asset.AudioPath!);
        var bytes = File.ReadAllBytes(asset.VideoPath);
        Assert.True(await store.RemoveMissingFromLibraryAsync(asset.Id));
        Assert.False(await store.RemoveMissingFromLibraryAsync(asset.Id));
        Assert.Equal(bytes, File.ReadAllBytes(asset.VideoPath));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(asset.VideoPath)!, ".delete.json")));
    }

    // 인덱스 교체가 실패하면 누락 항목도 계속 목록에 남는다.
    [Fact]
    public async Task RemoveMissing_IndexFailurePreservesVisibility()
    {
        var root = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(root);
        var asset = await store.AddExternalAsync(CreateAsset());
        File.Delete(asset.VideoPath);
        using var held = new FileStream(Path.Combine(root, "library.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        await Assert.ThrowsAnyAsync<IOException>(() => store.RemoveMissingFromLibraryAsync(asset.Id));
        Assert.False(Assert.Single(store.Assets).RemovedFromLibrary);
    }

    // 유효한 영상 메타데이터와 입력 파일을 구성한다.
    private VideoAsset CreateAsset() => new()
    {
        VideoPath = CreateFile(Guid.NewGuid().ToString("N") + ".mkv"),
        Duration = TimeSpan.FromSeconds(3), Width = 1280, Height = 720,
        FrameRateNumerator = 30, Name = "검사 영상"
    };

    // 비어 있지 않은 작은 원본 대역 파일을 만든다.
    private string CreateFile(string name)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
        return path;
    }

    // 중단 직후의 원자적 복구 기록을 재현한다.
    private static Task WriteJournalAsync(string path, VideoAsset asset, long length, bool ready) =>
        File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(new
        { Asset = asset, VideoLength = length, AudioLength = (long?)null, Ready = ready }));

    // 현재 검사에서 만든 임시 폴더만 제거한다.
    public void Dispose() => Directory.Delete(_directory, true);
}
