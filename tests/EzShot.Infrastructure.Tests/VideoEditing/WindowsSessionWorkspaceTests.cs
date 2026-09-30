using System.Text.Json;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class WindowsSessionWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot-session-tests-" + Guid.NewGuid().ToString("N"));
    private string Workspace => Path.Combine(_root, "VideoEditor");
    private string Recordings => Path.Combine(_root, "Recordings");
    private string State => Path.Combine(Workspace, "windows-session.json");
    private string LibraryRoot => Path.Combine(Workspace, "MediaLibrary");

    // 첫 도입과 같은 Windows에서의 앱 재실행에는 기존 목록과 편집을 유지한다.
    [Fact]
    public async Task FirstAdoptionAndSameBoot_PreserveWorkspace()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var asset = await library.ImportRecordingAsync(CreateAsset());
        var project = Write("VideoEditor/current-project.json", "편집 내용");
        await CreateSession(library).InitializeAsync("boot-a");
        await CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-a");
        Assert.True(File.Exists(asset.VideoPath));
        Assert.Equal("편집 내용", File.ReadAllText(project));
        await library.LoadAsync();
        Assert.Single(library.Assets);
    }

    // 새 부팅은 앱 소유 파일과 복구본을 지우지만 외부 원본·출력·설정은 유지한다.
    [Fact]
    public async Task ChangedBoot_CleansOwnedDataAndBackups_PreservesUserFiles()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var input = CreateAsset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = Write("input.wav") };
        var managed = await library.ImportRecordingAsync(input);
        var external = await library.AddExternalAsync(CreateAsset());
        await CreateSession(library).InitializeAsync("boot-a");
        var guid = Guid.NewGuid().ToString("N");
        var hash = new string('a', 64);
        var generated = new[]
        {
            "VideoEditor/current-project.json", "VideoEditor/current-project.json.bak",
            $"VideoEditor/current-project.json.{guid}.tmp", $"VideoEditor/Projects/{guid}.json",
            $"VideoEditor/Projects/{guid}.json.bak", $"VideoEditor/Cache/{hash}.mp4",
            $"VideoEditor/Cache/{hash}.thumbnail.png", $"VideoEditor/Cache/{hash}.waveform.json",
            $"VideoEditor/Cache/{hash}.wav", $"VideoEditor/Cache/{hash}.{guid}.mp4",
            $"VideoEditor/Cache/.ezshot-export-{guid}/mix-0.w64", $"VideoEditor/Cache/.ezshot-export-{guid}/result.wav",
            $"Recordings/{guid}.raw", $"Recordings/{guid}.capture.mkv", $"Recordings/{guid}.preview.mp4",
            $"Recordings/{guid}.system.wav", $"VideoEditor/MediaLibrary/library.{guid}.tmp"
        }.Select(path => Write(path)).ToArray();
        var preserved = new[] { "내보낸 영상.mp4", "저장한 이미지.png", "settings.json",
            "VideoEditor/Cache/직접 저장.mp4", "VideoEditor/Projects/직접 저장.json", "Recordings/외부 영상.mp4" }
            .Select(path => Write(path)).ToArray();
        var configuration = File.ReadAllText(Path.Combine(LibraryRoot, "library-storage.json"));

        await CreateSession(library).InitializeAsync("boot-b");

        Assert.All(generated, path => Assert.False(File.Exists(path), path));
        Assert.All(preserved, path => Assert.True(File.Exists(path), path));
        Assert.False(File.Exists(managed.VideoPath));
        Assert.False(File.Exists(managed.AudioPath));
        Assert.True(File.Exists(input.VideoPath));
        Assert.True(File.Exists(input.AudioPath));
        Assert.True(File.Exists(external.VideoPath));
        Assert.Empty(library.Assets);
        Assert.Equal(configuration, File.ReadAllText(Path.Combine(LibraryRoot, "library-storage.json")));
        Assert.Empty(JsonSerializer.Deserialize<VideoAsset[]>(File.ReadAllText(Path.Combine(LibraryRoot, "library.json.bak")))!);
        File.Delete(Path.Combine(LibraryRoot, "library.json"));
        var recovered = new VideoLibraryStore(LibraryRoot);
        await recovered.LoadAsync();
        Assert.Empty(recovered.Assets);
    }

    // 별도 디스크의 관리 녹화도 정리하고 사용자가 지정한 저장 위치는 유지한다.
    [Fact]
    public async Task ChangedBoot_CleansRegisteredRoots_PreservesStoragePreference()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var first = await library.ImportRecordingAsync(CreateAsset());
        await library.ChangeRecordingDirectoryAsync(Path.Combine(_root, "다른 저장소"));
        var second = await library.ImportRecordingAsync(CreateAsset());
        var current = library.CurrentRecordingDirectory;
        var neighbour = Write("다른 저장소/보관 영상.mp4");
        await CreateSession(library).InitializeAsync("boot-a");
        await CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-b");
        var reopened = new VideoLibraryStore(LibraryRoot);
        await reopened.LoadAsync();
        Assert.Equal(current, reopened.CurrentRecordingDirectory);
        Assert.Empty(reopened.Assets);
        Assert.False(File.Exists(first.VideoPath));
        Assert.False(File.Exists(second.VideoPath));
        Assert.True(File.Exists(neighbour));
    }

    // 사용 중인 원본을 지우지 못하면 세션을 확정하지 않고 다음 실행에서 다시 정리한다.
    [Fact]
    public async Task LockedRecording_RetriesBeforeAdvancingSession()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var asset = await library.ImportRecordingAsync(CreateAsset());
        await CreateSession(library).InitializeAsync("boot-a");
        var state = File.ReadAllText(State);
        using (var locked = new FileStream(asset.VideoPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CreateSession(library).InitializeAsync("boot-b"));
            Assert.Equal(state, File.ReadAllText(State));
            Assert.True(File.Exists(asset.VideoPath));
        }
        await CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-b");
        Assert.False(File.Exists(asset.VideoPath));
        Assert.NotEqual(state, File.ReadAllText(State));
    }

    // 원본 정리 후 캐시 삭제가 실패한 부분 완료 상태도 다음 실행에서 마저 정리한다.
    [Fact]
    public async Task LockedCache_RetriesPartiallyCompletedCleanup()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var asset = await library.ImportRecordingAsync(CreateAsset());
        await CreateSession(library).InitializeAsync("boot-a");
        var cache = Write($"VideoEditor/Cache/{new string('b', 64)}.mp4");
        var state = File.ReadAllText(State);
        using (var locked = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CreateSession(library).InitializeAsync("boot-b"));
            Assert.False(File.Exists(asset.VideoPath));
            Assert.Equal(state, File.ReadAllText(State));
        }
        await CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-b");
        Assert.False(File.Exists(cache));
        Assert.NotEqual(state, File.ReadAllText(State));
    }

    // 재생 사용권이 남은 경우에는 초기화를 차단하고 기존 파일을 보존한다.
    [Fact]
    public async Task ActiveLease_PreventsCleanup()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        var asset = await library.ImportRecordingAsync(CreateAsset());
        await CreateSession(library).InitializeAsync("boot-a");
        using (library.AcquireLease(asset.Id))
            await Assert.ThrowsAsync<InvalidOperationException>(() => CreateSession(library).InitializeAsync("boot-b"));
        Assert.True(File.Exists(asset.VideoPath));
    }

    // 손상된 세션 기록으로 삭제를 추측하지 않고 기존 작업을 유지한다.
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"Version\":2,\"BootIdentity\":\"boot-a\"}")]
    [InlineData("{\"Version\":1,\"BootIdentity\":\"\"}")]
    public async Task InvalidState_DoesNotDelete(string state)
    {
        var project = Write("VideoEditor/current-project.json");
        Write("VideoEditor/windows-session.json", state);
        await Assert.ThrowsAnyAsync<Exception>(() => CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-b"));
        Assert.True(File.Exists(project));
        Assert.Equal(state, File.ReadAllText(State));
    }

    // 취소된 준비는 기존 세션과 작업 파일을 변경하지 않는다.
    [Fact]
    public async Task CancelledInitialization_PreservesState()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        await CreateSession(library).InitializeAsync("boot-a");
        var state = File.ReadAllText(State);
        var project = Write("VideoEditor/current-project.json");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSession(library).InitializeAsync("boot-b", new CancellationToken(true)));
        Assert.True(File.Exists(project));
        Assert.Equal(state, File.ReadAllText(State));
    }

    // 캐시가 다른 폴더로 연결되면 삭제 전에 멈추고 연결 대상의 원본을 보존한다.
    [Fact]
    public async Task LinkedCache_RejectsCleanupWithoutTouchingTarget()
    {
        var library = new VideoLibraryStore(LibraryRoot);
        await CreateSession(library).InitializeAsync("boot-a");
        var target = Write($"outside/{new string('c', 64)}.mp4");
        var link = Path.Combine(Workspace, "Cache");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(target)!);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CreateSession(library).InitializeAsync("boot-b"));
            Assert.True(File.Exists(target));
        }
        finally { Directory.Delete(link); }
    }

    // 대상이 없는 연결 파일에도 상태 기록을 쓰지 않아 외부 경로 생성을 막는다.
    [Fact]
    public async Task DanglingStateLink_RejectsWriteOutsideWorkspace()
    {
        Directory.CreateDirectory(Workspace);
        var target = Path.Combine(_root, "생성하면 안 되는 파일.json");
        var link = State + ".tmp";
        File.CreateSymbolicLink(link, target);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CreateSession(new VideoLibraryStore(LibraryRoot)).InitializeAsync("boot-a"));
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(State));
        }
        finally { File.Delete(link); }
    }

    // 시험 폴더 경로만 사용하는 세션 관리자를 생성한다.
    private WindowsSessionWorkspace CreateSession(VideoLibraryStore library) => new(Workspace, Recordings, library);

    // 원본 파일과 유효한 영상 메타데이터를 생성한다.
    private VideoAsset CreateAsset() => new()
    {
        VideoPath = Write($"sources/{Guid.NewGuid():N}.mp4"), Duration = TimeSpan.FromSeconds(1),
        Width = 320, Height = 240, FrameRateNumerator = 30, Name = "세션 검사"
    };

    // 이 시험의 전용 루트 안에만 작은 파일을 생성한다.
    private string Write(string relative, string contents = "검사 자료")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    // 시험에서 생성한 전용 루트만 제거한다.
    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
