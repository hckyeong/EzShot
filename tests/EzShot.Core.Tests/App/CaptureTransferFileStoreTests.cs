using EzShot.App.Services;
using EzShot.Core.History;

namespace EzShot.Core.Tests.App;

public sealed class CaptureTransferFileStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot-transfer-tests", Guid.NewGuid().ToString("N"));

    // 메모리의 편집본을 표시 순서대로 전달하고 중복 식별자는 한 번만 기록합니다.
    [Fact]
    public async Task SelectedEditedImagesAreWrittenInOrder()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var a = Item([1, 2]);
        var b = Item([3]) with { EditedPngBytes = [4, 5] };
        var paths = await store.PrepareAsync([b, a, b]);
        Assert.Equal(2, paths.Length);
        Assert.Equal(new byte[] { 4, 5 }, await File.ReadAllBytesAsync(paths[0]));
        Assert.Equal(a.PngBytes, await File.ReadAllBytesAsync(paths[1]));
        Assert.All(paths, path => Assert.EndsWith(".png", path));
        Assert.Equal(new byte[] { 3 }, b.PngBytes);
    }

    // 같은 이미지는 재사용하고 편집 뒤에는 이전 전달 파일을 덮어쓰지 않습니다.
    [Fact]
    public async Task ContentIsReusedAndPreviousSnapshotsRemainReadable()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var item = Item([1, 2]);
        var first = (await store.PrepareAsync([item]))[0];
        var stamp = File.GetLastWriteTimeUtc(first);
        Assert.Equal(first, (await store.PrepareAsync([item]))[0]);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(first));
        var second = (await store.PrepareAsync([item with { EditedPngBytes = [9] }]))[0];
        Assert.NotEqual(first, second);
        Assert.Equal(item.PngBytes, await File.ReadAllBytesAsync(first));
    }

    // 같은 시각에 같은 이미지가 여러 번 캡처되어도 각각의 파일을 전달합니다.
    [Fact]
    public async Task IdenticalCapturesRemainSeparateFiles()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var paths = await store.PrepareAsync([Item([1, 2]), Item([1, 2])]);
        Assert.Equal(2, paths.Distinct().Count());
        Assert.All(paths, path => Assert.True(path.Length < 260));
    }

    // Windows 전달이 읽지 못하는 긴 경로는 파일을 기록하기 전에 명확히 거부합니다.
    [Fact]
    public async Task OverlongTransferPathFailsBeforeWriting()
    {
        var store = new CaptureTransferFileStore(Path.Combine(_root, new string('a', 160)));
        await store.InitializeAsync("부팅 1");
        var error = await Assert.ThrowsAsync<IOException>(() => store.PrepareAsync([Item([1])]));
        Assert.Contains("길이", error.Message);
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    // 앱 재실행에는 파일을 유지하고 부팅 변경 때 앱 파일만 정리합니다.
    [Fact]
    public async Task RebootCleanupPreservesUnknownFilesAndUserDirectories()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var path = (await store.PrepareAsync([Item([1])]))[0];
        var unknown = Path.Combine(Path.GetDirectoryName(path)!, "사용자.txt");
        await File.WriteAllTextAsync(unknown, "유지");
        var userDirectory = Path.Combine(_root, "사용자 폴더");
        Directory.CreateDirectory(userDirectory);
        var saved = Path.Combine(userDirectory, Path.GetFileName(path));
        File.Copy(path, saved);
        var restarted = new CaptureTransferFileStore(_root);
        await restarted.InitializeAsync("부팅 1");
        Assert.True(File.Exists(path));
        await restarted.InitializeAsync("부팅 2");
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(unknown));
        Assert.True(File.Exists(saved));
    }

    // 외부에서 바뀐 캐시를 다른 앱에 전달하거나 조용히 덮어쓰지 않습니다.
    [Fact]
    public async Task AlteredTransferFileIsRejected()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var item = Item([1, 2]);
        var path = (await store.PrepareAsync([item]))[0];
        await File.WriteAllBytesAsync(path, [2, 1]);
        await Assert.ThrowsAsync<IOException>(() => store.PrepareAsync([item]));
        Assert.Equal(new byte[] { 2, 1 }, await File.ReadAllBytesAsync(path));
    }

    // 동시에 같은 묶음을 준비해도 완성된 파일을 공유하고 중간 파일을 남기지 않습니다.
    [Fact]
    public async Task ConcurrentPreparationsShareCompleteFiles()
    {
        var store = new CaptureTransferFileStore(_root);
        await store.InitializeAsync("부팅 1");
        var item = Item(new byte[1_000_000]);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.PrepareAsync([item])));
        Assert.All(results, result => Assert.Equal(results[0], result));
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    // 세션 준비 없이 임의 경로에 쓰지 않으며 빈 선택은 파일을 만들지 않습니다.
    [Fact]
    public async Task RequiresSessionAndDoesNotWriteEmptySelection()
    {
        var store = new CaptureTransferFileStore(_root);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareAsync([Item([1])]));
        await store.InitializeAsync("부팅 1");
        Assert.Empty(await store.PrepareAsync([]));
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    // 검사용 기록은 동일 시각이어도 고유 식별자를 갖도록 만듭니다.
    private static ScreenshotHistoryItem Item(byte[] png) => ScreenshotHistoryItem.Create("검사", png, false, new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero));

    // 이 검사에서 생성한 고유 임시 폴더만 정리합니다.
    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
