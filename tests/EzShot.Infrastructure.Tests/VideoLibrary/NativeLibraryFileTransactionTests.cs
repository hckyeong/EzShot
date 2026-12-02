using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed class NativeLibraryFileTransactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot-library-native-tests", Guid.NewGuid().ToString("N"));

    // 각 검사에 격리된 경로를 만들며 실제 캡처·설정에는 접근하지 않습니다.
    public NativeLibraryFileTransactionTests() => Directory.CreateDirectory(_root);

    // 고유 항목 폴더와 일정한 원본 바이트를 준비합니다.
    private (string Source, string Video, byte[] Bytes) Input()
    {
        var source = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".mkv");
        var bytes = Enumerable.Range(0, 200_003).Select(value => (byte)(value % 251)).ToArray();
        File.WriteAllBytes(source, bytes);
        return (source, Path.Combine(_root, Guid.NewGuid().ToString("N"), "video.mkv"), bytes);
    }

    // 복사 준비 중 새로 생긴 다른 파일은 중단 정리에서 제거하지 않습니다.
    [Fact]
    public async Task AbortedImportPreservesSourceAndUnownedFiles()
    {
        var (source, video, bytes) = Input();
        var folder = Path.GetDirectoryName(video)!;
        var pending = await NativeLibraryFileTransaction.PrepareImportAsync(video, null, source, null, bytes.Length, null, "처음"u8.ToArray(), "준비"u8.ToArray());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(video));
        Assert.Equal("준비"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(folder, ".import.json")));
        var unrelated = Path.Combine(folder, "사용자 파일.txt");
        await File.WriteAllTextAsync(unrelated, "유지");
        pending.Dispose();
        pending.Dispose();
        Assert.False(File.Exists(video));
        Assert.False(File.Exists(Path.Combine(folder, ".import.json")));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.Equal("유지", await File.ReadAllTextAsync(unrelated));
    }

    // 원본 길이가 메타데이터와 다르면 등록 전에 복사본만 정리합니다.
    [Fact]
    public async Task LengthMismatchRemovesOnlyOwnedCopy()
    {
        var (source, video, bytes) = Input();
        await Assert.ThrowsAsync<IOException>(() => NativeLibraryFileTransaction.PrepareImportAsync(video, null, source, null,
            bytes.Length + 1, null, "{}"u8.ToArray(), "{}"u8.ToArray()));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.False(Directory.Exists(Path.GetDirectoryName(video)));
    }

    // 삭제 확정은 대기 파일만 제거하고 같은 이름으로 새로 만들어진 원본은 보존합니다.
    [Fact]
    public async Task CommittedDeletePreservesRecreatedOriginal()
    {
        var (source, video, bytes) = Input();
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.Copy(source, video);
        using (var pending = await NativeLibraryFileTransaction.PrepareDeleteAsync(video, null, "{}"u8.ToArray()))
        {
            Assert.False(File.Exists(video));
            await File.WriteAllBytesAsync(video, [8, 9, 10]);
            await pending.CommitAsync();
        }
        Assert.Equal(new byte[] { 8, 9, 10 }, await File.ReadAllBytesAsync(video));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(video)!, ".delete-video.mkv")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(video)!, ".delete.json")));
    }

    // 복원 위치 충돌은 덮어쓰지 않고 대기 파일과 저널을 남겨 후속 복구를 허용합니다.
    [Fact]
    public async Task FailedRollbackRetainsJournalAndStagedOriginal()
    {
        var (source, video, bytes) = Input();
        var folder = Path.GetDirectoryName(video)!;
        Directory.CreateDirectory(folder);
        File.Copy(source, video);
        var pending = await NativeLibraryFileTransaction.PrepareDeleteAsync(video, null, "{}"u8.ToArray());
        await File.WriteAllBytesAsync(video, [4, 5, 6]);
        Assert.Throws<IOException>(pending.Dispose);
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(video));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(folder, ".delete-video.mkv")));
        Assert.True(File.Exists(Path.Combine(folder, ".delete.json")));
        File.Delete(video);
        NativeLibraryFileTransaction.Recover(video, null, NativeLibraryRecovery.RestoreDeletion);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(video));
        Assert.False(File.Exists(Path.Combine(folder, ".delete.json")));
    }

    // 관리 항목 폴더 밖의 오디오 경로는 삭제 준비 전에 거부합니다.
    [Fact]
    public async Task OutsideAudioPathIsRejectedBeforeMutation()
    {
        var (source, video, bytes) = Input();
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.Copy(source, video);
        var audio = Path.Combine(_root, "audio.wav");
        await File.WriteAllBytesAsync(audio, [1, 2, 3]);
        await Assert.ThrowsAsync<InvalidDataException>(() => NativeLibraryFileTransaction.PrepareDeleteAsync(video, audio, "{}"u8.ToArray()));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(video));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(audio));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(video)!, ".delete.json")));
    }

    // 미리 취소된 준비는 관리 폴더를 생성하거나 원본을 변경하지 않습니다.
    [Fact]
    public async Task CancelledPreparationDoesNotCreateDestination()
    {
        var (source, video, bytes) = Input();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeLibraryFileTransaction.PrepareImportAsync(video, null, source, null,
            bytes.Length, null, "{}"u8.ToArray(), "{}"u8.ToArray(), cancellation.Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.False(Directory.Exists(Path.GetDirectoryName(video)));
    }

    // 관리 폴더처럼 보이는 연결 경로도 대상 파일을 이동하기 전에 차단합니다.
    [Fact]
    public async Task LinkedAssetDirectoryIsRejectedWithoutTouchingTarget()
    {
        var (source, _, bytes) = Input();
        var outside = Path.Combine(_root, "원본 유지");
        Directory.CreateDirectory(outside);
        var original = Path.Combine(outside, "video.mkv");
        File.Copy(source, original);
        var link = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateSymbolicLink(link, outside);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => NativeLibraryFileTransaction.PrepareDeleteAsync(Path.Combine(link, "video.mkv"), null, "{}"u8.ToArray()));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(original));
            Assert.False(File.Exists(Path.Combine(outside, ".delete.json")));
        }
        finally { Directory.Delete(link); }
    }

    // 대상이 없는 삭제 대기 연결 파일도 무시하지 않고 삭제 시작 전에 차단합니다.
    [Fact]
    public async Task DanglingStagedLinkIsRejectedBeforeMutation()
    {
        var (source, video, bytes) = Input();
        var folder = Path.GetDirectoryName(video)!;
        Directory.CreateDirectory(folder);
        File.Copy(source, video);
        var outside = Path.Combine(_root, "생성 금지.mkv");
        var link = Path.Combine(folder, ".delete-video.mkv");
        File.CreateSymbolicLink(link, outside);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => NativeLibraryFileTransaction.PrepareDeleteAsync(video, null, "{}"u8.ToArray()));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(video));
            Assert.False(File.Exists(outside));
            Assert.False(File.Exists(Path.Combine(folder, ".delete.json")));
        }
        finally { File.Delete(link); }
    }

    // 검사에서 만든 고유 폴더 범위를 확인한 뒤에만 정리합니다.
    public void Dispose()
    {
        var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "EzShot-library-native-tests")) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(_root);
        if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("검사 경로 범위를 벗어났습니다.");
        Directory.Delete(target, true);
    }
}
