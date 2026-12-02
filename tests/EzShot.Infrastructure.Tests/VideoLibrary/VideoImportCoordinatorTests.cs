using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed class VideoImportCoordinatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
    // 실제 사용자 원본과 분리된 테스트 폴더를 만든다.
    public VideoImportCoordinatorTests() => Directory.CreateDirectory(_root);

    [Fact]
    // 같은 파일은 재사용하고 변경 파일은 다시 검사하며 잘못된 파일은 부분 실패로 남긴다.
    public async Task Import_ReusesOnlyUnchangedFilesAndPreservesBytes()
    {
        var path = Path.Combine(_root, "한글 영상.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var library = new VideoLibraryStore(Path.Combine(_root, "목록"));
        var calls = 0;
        var coordinator = new VideoImportCoordinator(library, file => { calls++; return Task.FromResult(Asset(file)); });
        var first = await coordinator.ImportAsync([path, path, Path.Combine(_root, "지원하지 않음.txt")]);
        Assert.Equal(2, first.Assets.Count); Assert.Single(first.Failures); Assert.Equal(1, calls);
        Assert.Equal(first.Assets[0].Id, first.Assets[1].Id);
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        var changed = await coordinator.ImportAsync([path]);
        Assert.Equal(2, calls); Assert.NotEqual(first.Assets[0].Id, changed.Assets[0].Id);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(path));
        File.Delete(path);
        await library.RemoveMissingFromLibraryAsync(changed.Assets[0].Id);
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
        var restored = await coordinator.ImportAsync([path]);
        Assert.NotEqual(changed.Assets[0].Id, restored.Assets[0].Id);
    }

    [Fact]
    // 메타데이터 판독 중 취소하면 늦게 완료되어도 목록에 등록하지 않는다.
    public async Task Cancellation_DoesNotRegisterLateProbe()
    {
        var path = Path.Combine(_root, "취소.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        var library = new VideoLibraryStore(Path.Combine(_root, "목록"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new TaskCompletionSource<VideoAsset>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new VideoImportCoordinator(library, _ => { entered.SetResult(); return probe.Task; });
        using var cancel = new CancellationTokenSource();
        var pending = coordinator.ImportAsync([path], cancel.Token);
        await entered.Task;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        probe.SetResult(Asset(path));
        Assert.Empty(library.Assets);
    }

    [Fact]
    // 후보 검사와 저장 실패는 목록과 외부 원본 바이트를 그대로 유지합니다.
    public async Task PreparedOpen_RollsBackFailedSaveAndPreservesSource()
    {
        var path = Path.Combine(_root, "외부.mp4");
        byte[] original = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(path, original);
        var libraryRoot = Path.Combine(_root, "목록");
        var library = new VideoLibraryStore(libraryRoot);
        var coordinator = new VideoImportCoordinator(library, file => Task.FromResult(Asset(file)));
        var candidate = await coordinator.PrepareAsync(path);
        Assert.Empty(library.Assets);
        await Assert.ThrowsAsync<IOException>(() => library.CommitExternalOpenAsync(candidate,
            _ => Task.FromException(new IOException("저장 실패"))));
        Assert.Empty(library.Assets);
        var reloaded = new VideoLibraryStore(libraryRoot);
        await reloaded.LoadAsync();
        Assert.Empty(reloaded.Assets);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        await library.CommitExternalOpenAsync(candidate, _ => Task.CompletedTask);
        Assert.Equal(candidate.Id, Assert.Single(library.Assets).Id);
        Assert.Equal(VideoAssetOwnership.External, library.Assets[0].Ownership);
    }

    [Fact]
    // 후보 검사 후 원본이 바뀌면 프로젝트 저장과 등록을 모두 거부합니다.
    public async Task PreparedOpen_RejectsChangedSourceBeforeSaving()
    {
        var path = Path.Combine(_root, "변경.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        var library = new VideoLibraryStore(Path.Combine(_root, "목록"));
        var coordinator = new VideoImportCoordinator(library, file => Task.FromResult(Asset(file)));
        var candidate = await coordinator.PrepareAsync(path);
        await File.WriteAllBytesAsync(path, [1, 2]);
        var saved = false;
        await Assert.ThrowsAsync<IOException>(() => library.CommitExternalOpenAsync(candidate,
            _ => { saved = true; return Task.CompletedTask; }));
        Assert.False(saved);
        Assert.Empty(library.Assets);
    }

    // 미디어 판독과 무관한 보관소 정책 검사용 메타데이터를 만든다.
    private static VideoAsset Asset(string path) => new() { VideoPath = path, Name = "검사", Duration = TimeSpan.FromSeconds(2), Width = 320, Height = 240, FrameRateNumerator = 30, Ownership = VideoAssetOwnership.External };
    // 검사 소유 임시 폴더만 정리한다.
    public void Dispose() => Directory.Delete(_root, true);
}
