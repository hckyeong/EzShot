using System.Text;
using System.Text.Json;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed class NativeLibraryRootsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EzShot-native-roots-tests", Guid.NewGuid().ToString("N"));
    private static readonly Guid LibraryId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    // 사용자 저장소와 분리한 고유 검사 폴더를 만듭니다.
    public NativeLibraryRootsTests() => Directory.CreateDirectory(_directory);

    // Guid 바이트 순서·원래 폴더 이름·중복 제거·미확정 변경 계획을 확인합니다.
    [Fact]
    public void RootPlansPreserveIdentityNamesOrderAndCommittedState()
    {
        var local = Path.Combine(_directory, "library", "assets");
        using var roots = new NativeLibraryRoots(local);
        roots.Reset(LibraryId);
        var selected = Path.Combine(_directory, "한글-Ö원본");
        var target = roots.ResolveTarget(selected);
        Assert.Equal(Path.Combine(selected, "EzShotRecordings", LibraryId.ToString("N")), target);
        Assert.Equal(new[] { local, target }, roots.WithRoot(target));
        Assert.Equal(new[] { local }, roots.GetPaths());
        roots.Register(target);
        roots.Register(Path.Combine(selected.ToUpperInvariant(), "EzShotRecordings", LibraryId.ToString("N").ToUpperInvariant()));
        Assert.Equal(new[] { local, target }, roots.GetPaths());
        Assert.Equal(target, roots.ResolveTarget(target));
        roots.ValidateCurrent(target);
        Assert.Throws<InvalidDataException>(() => roots.ValidateCurrent(target + Path.DirectorySeparatorChar));
        roots.Reset(Guid.NewGuid());
        Assert.Equal(new[] { local }, roots.GetPaths());
    }

    // 사용자 폴더·다른 카탈로그·고정 부모 이름 변경은 등록하지 않습니다.
    [Fact]
    public void UnsafeAndUnregisteredRootsAreRejectedWithoutChangingState()
    {
        var local = Path.Combine(_directory, "assets");
        using var roots = new NativeLibraryRoots(local);
        roots.Reset(LibraryId);
        foreach (var invalid in new[] { _directory, Path.Combine(_directory, "EzShotRecordings", Guid.NewGuid().ToString("N")),
            Path.Combine(_directory, "ezshotrecordings", LibraryId.ToString("N")), "relative" })
            Assert.Throws<InvalidDataException>(() => roots.Register(invalid));
        var valid = roots.ResolveTarget(Path.Combine(_directory, "disk"));
        roots.ValidateRegistered(valid);
        Assert.Throws<InvalidDataException>(() => roots.ValidateCurrent(valid));
        Assert.Equal(new[] { local }, roots.GetPaths());
    }

    // 분리된 디스크는 조회 때 보존하며 실제 쓰기·삭제 때만 존재를 요구합니다.
    [Fact]
    public void MissingRootAndOwnershipChecksMatchOriginalBehavior()
    {
        var local = Path.Combine(_directory, "assets");
        using var roots = new NativeLibraryRoots(local);
        roots.Reset(LibraryId);
        Assert.False(roots.RequiresOwner(local, false));
        Assert.Throws<DirectoryNotFoundException>(() => roots.RequiresOwner(local, true));
        Directory.CreateDirectory(local);
        Assert.False(roots.RequiresOwner(local, true));
        var target = roots.ResolveTarget(_directory);
        Directory.CreateDirectory(target);
        Assert.True(roots.RequiresOwner(target, true));
        roots.ValidateOwner(LibraryId, target.ToUpperInvariant(), target);
        Assert.Throws<InvalidDataException>(() => roots.ValidateOwner(Guid.NewGuid(), target, target));
        Assert.Throws<InvalidDataException>(() => roots.ValidateOwner(LibraryId, target + "\\", target));
    }

    // 관리 파일의 정확한 식별자·직접 부모·고정 이름을 확인하며 다른 파일은 건드리지 않습니다.
    [Fact]
    public void ManagedAssetPathsRequireRegisteredRootIdentityAndExactStems()
    {
        var local = Path.Combine(_directory, "assets");
        using var roots = new NativeLibraryRoots(local);
        roots.Reset(LibraryId);
        var id = Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210");
        var directory = Path.Combine(local, id.ToString("N"));
        var video = Path.Combine(directory, "video.mkv");
        var audio = Path.Combine(directory, "audio.wav");
        roots.ValidateAsset(id, video, audio);
        Assert.Throws<InvalidDataException>(() => roots.ValidateAsset(Guid.NewGuid(), video, audio));
        Assert.Throws<InvalidDataException>(() => roots.ValidateAsset(id, Path.Combine(directory, "VIDEO.mkv"), null));
        Assert.Throws<InvalidDataException>(() => roots.ValidateAsset(id, video, Path.Combine(_directory, "audio.wav")));
        Assert.Throws<InvalidDataException>(() => roots.ValidateAsset(id, Path.Combine(_directory, id.ToString("N"), "video.mkv"), null));
    }

    // 이전 소유 표시의 UTF-16 BOM도 Rust 읽기 연결을 거쳐 동일하게 읽습니다.
    [Fact]
    public async Task OwnershipMarkerWithUtf16BomStillLoads()
    {
        var library = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(library);
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "disk"));
        var marker = Path.Combine(store.CurrentRecordingDirectory, ".ezshot-owner.json");
        var content = File.ReadAllText(marker);
        File.WriteAllText(marker, content, Encoding.Unicode);
        var restarted = new VideoLibraryStore(library);
        await restarted.LoadAsync();
        Assert.Equal(store.CurrentRecordingDirectory, restarted.CurrentRecordingDirectory);
    }

    // 외부 디스크 소유 표시가 손상돼도 사용자 원본은 남기고 로드를 거부합니다.
    [Fact]
    public async Task MismatchedOwnerMarkerRejectsLoadWithoutTouchingFiles()
    {
        var library = Path.Combine(_directory, "library");
        var store = new VideoLibraryStore(library);
        await store.ChangeRecordingDirectoryAsync(Path.Combine(_directory, "disk"));
        var untouched = Path.Combine(store.CurrentRecordingDirectory, "keep.txt");
        File.WriteAllText(untouched, "보존");
        File.WriteAllText(Path.Combine(store.CurrentRecordingDirectory, ".ezshot-owner.json"),
            JsonSerializer.Serialize(new { LibraryId = Guid.NewGuid(), RootDirectory = store.CurrentRecordingDirectory }));
        await Assert.ThrowsAsync<InvalidDataException>(() => new VideoLibraryStore(library).LoadAsync());
        Assert.Equal("보존", File.ReadAllText(untouched));
    }

    // 현재 검사에서 생성한 폴더 범위를 검증한 뒤에만 정리합니다.
    public void Dispose()
    {
        var prefix = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "EzShot-native-roots-tests")) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(_directory);
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("검사 경로 범위를 벗어났습니다.");
        Directory.Delete(target, true);
    }
}
