using System.Text.Json;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Settings;

public sealed class NativeAtomicFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot.Tests", "원자 저장-" + Guid.NewGuid().ToString("N"));
    // 모든 검사는 사용자 파일과 분리한 전용 경로에서만 수행합니다.
    public NativeAtomicFileTests() => Directory.CreateDirectory(_root);

    // 여러 청크·빈 파일과 각 교체 정책의 대상·백업 바이트를 확인합니다.
    [Theory]
    [InlineData(NativeFileCommitMode.MoveNew, 0)]
    [InlineData(NativeFileCommitMode.MoveOverwrite, 131123)]
    [InlineData(NativeFileCommitMode.Replace, 1)]
    [InlineData(NativeFileCommitMode.ReplaceWithBackup, 131123)]
    public async Task CommitPreservesBytesAndBackupPolicy(NativeFileCommitMode mode, int length)
    {
        var path = Path.Combine(_root, "한글 설정.json");
        if (mode != NativeFileCommitMode.MoveNew) await File.WriteAllBytesAsync(path, [1, 2, 3]);
        await File.WriteAllBytesAsync(path + ".bak", [4, 5, 6]);
        var bytes = new byte[length]; new Random(123).NextBytes(bytes);
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream =>
        {
            for (var offset = 0; offset < bytes.Length; offset += 173)
                stream.Write(bytes.AsSpan(offset, Math.Min(173, bytes.Length - offset)));
        }, writeThrough: true))
        { await file.CommitAsync(mode); }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.Equal(mode == NativeFileCommitMode.ReplaceWithBackup ? new byte[] { 1, 2, 3 } : [4, 5, 6], await File.ReadAllBytesAsync(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    // 비동기 기존 직렬화와 한글·이스케이프·시간·실수의 최종 JSON 바이트가 일치합니다.
    [Fact]
    public async Task JsonMatchesExistingAsyncSerializer()
    {
        var path = Path.Combine(_root, "project.json");
        var value = new { Text = "한글\n따옴표\" 경로\\", Number = 1.23456789, When = DateTimeOffset.UnixEpoch,
            Values = Enumerable.Range(0, 3000).Select(i => new { Index = i, Name = "내용" + i }).ToArray() };
        var options = new JsonSerializerOptions { WriteIndented = true };
        using var reference = new MemoryStream(); await JsonSerializer.SerializeAsync(reference, value, options);
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream => JsonSerializer.Serialize(stream, value, options)))
            await file.CommitAsync(NativeFileCommitMode.MoveNew);
        Assert.Equal(reference.ToArray(), await File.ReadAllBytesAsync(path));
        var nativeBytes = await NativeFileReader.ReadAsync(path, stream =>
        {
            Assert.Equal(reference.Length, stream.Length);
            using var result = new MemoryStream(); stream.CopyTo(result); return result.ToArray();
        });
        Assert.Equal(reference.ToArray(), nativeBytes);
    }

    // 읽기 중 취소·파싱 예외 뒤에도 핸들이 닫혀 파일을 즉시 교체할 수 있습니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReaderFailureReleasesFile(bool cancel)
    {
        var path = Path.Combine(_root, "read.json"); await File.WriteAllBytesAsync(path, new byte[131072]);
        using var cancellation = new CancellationTokenSource();
        var error = await Record.ExceptionAsync(() => NativeFileReader.ReadAsync(path, stream =>
        {
            Assert.Equal(1, stream.Read(new byte[1]));
            if (!cancel) throw new InvalidDataException("파싱 실패");
            cancellation.Cancel(); return stream.Read(new byte[1]);
        }, cancellation.Token));
        if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.IsType<InvalidDataException>(error);
        await File.WriteAllTextAsync(path, "교체됨");
        Assert.Equal("교체됨", await File.ReadAllTextAsync(path));
    }

    // 원래 저장기가 허용하던 비동기 열거 직렬화 계약도 네이티브 스트림에서 유지합니다.
    [Fact]
    public async Task AsyncSerializationContractIsPreserved()
    {
        var path = Path.Combine(_root, "async.json");
        using (var file = await NativeAtomicFile.PrepareAsync(path,
            (stream, token) => JsonSerializer.SerializeAsync(stream, AsyncValues(), cancellationToken: token)))
            await file.CommitAsync(NativeFileCommitMode.MoveNew);
        var restored = await NativeFileReader.ReadAsync(path, (stream, token) => JsonSerializer.DeserializeAsync<int[]>(stream, cancellationToken: token));
        Assert.Equal(new[] { 1, 2, 3 }, restored);
    }
    // 비동기 직렬화 전용 값을 만들어 동기 전용 API로 대체되지 않았는지 확인합니다.
    private static async IAsyncEnumerable<int> AsyncValues()
    {
        for (var i = 1; i <= 3; i++) { await Task.Yield(); yield return i; }
    }

    // 직렬화 중 취소와 예외가 기존 파일·백업을 바꾸거나 임시 파일을 남기지 않습니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task InterruptedPreparationPreservesExistingFiles(bool cancel)
    {
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, "현재"); await File.WriteAllTextAsync(path + ".bak", "백업");
        using var cancellation = new CancellationTokenSource();
        var error = await Record.ExceptionAsync(async () =>
        {
            using var file = await NativeAtomicFile.PrepareAsync(path, stream =>
            {
                stream.Write(new byte[131072]);
                if (!cancel) throw new InvalidDataException("직렬화 실패");
                cancellation.Cancel(); stream.Write(new byte[1]);
            }, token: cancellation.Token);
        });
        if (cancel) Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(error).CancellationToken);
        else Assert.IsType<InvalidDataException>(error);
        Assert.Equal("현재", await File.ReadAllTextAsync(path)); Assert.Equal("백업", await File.ReadAllTextAsync(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    // 디스크 기록 후 교체 직전 취소에서도 기존 데이터와 백업을 보존합니다.
    [Fact]
    public async Task CanceledCommitPreservesTargetAndCleansTemporary()
    {
        var path = Path.Combine(_root, "settings.json"); await File.WriteAllTextAsync(path, "현재");
        using var cancellation = new CancellationTokenSource();
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream => stream.Write(new byte[100])))
        {
            Assert.Single(Directory.GetFiles(_root, "*.tmp"));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.CommitAsync(NativeFileCommitMode.ReplaceWithBackup, cancellation.Token));
        }
        Assert.Equal("현재", await File.ReadAllTextAsync(path)); Assert.False(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    // 교체를 막는 열린 핸들은 IO 오류로 전달되고 대상과 마지막 백업이 유지됩니다.
    [Fact]
    public async Task LockedTargetPreservesBothFiles()
    {
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, "현재"); await File.WriteAllTextAsync(path + ".bak", "백업");
        using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream => stream.Write(new byte[100])))
            await Assert.ThrowsAsync<IOException>(() => file.CommitAsync(NativeFileCommitMode.ReplaceWithBackup));
        Assert.Equal("현재", await File.ReadAllTextAsync(path)); Assert.Equal("백업", await File.ReadAllTextAsync(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    // 긴 경로와 폴더 생성 정책을 확인하고 동일 경로로 다시 저장합니다.
    [Fact]
    public async Task LongPathAndMissingDirectoryMatchFilePolicy()
    {
        var path = Path.Combine(_root, new string('가', 100), new string('나', 100), "파일.json");
        Assert.True(path.Length > 260);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => NativeAtomicFile.PrepareAsync(path, stream => stream.WriteByte(1)));
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream => stream.WriteByte(1), createDirectory: true))
            await file.CommitAsync(NativeFileCommitMode.MoveNew);
        using (var file = await NativeAtomicFile.PrepareAsync(path, stream => stream.WriteByte(2)))
            await file.CommitAsync(NativeFileCommitMode.ReplaceWithBackup);
        Assert.Equal(new byte[] { 2 }, await File.ReadAllBytesAsync(path));
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(path + ".bak"));
    }

    // 검사 전용 폴더만 정리하며 실제 설정·영상 경로는 사용하지 않습니다.
    public void Dispose() => Directory.Delete(_root, true);
}
