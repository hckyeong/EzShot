using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed class NativeLibraryValidationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EzShot-native-validation-tests", Guid.NewGuid().ToString("N"));

    // 검사는 사용자 원본과 분리된 임시 저장소에서만 실행합니다.
    public NativeLibraryValidationTests() => Directory.CreateDirectory(_directory);

    // 정상 원본 DTO를 만들어 각 검증 경계에서 한 필드만 변경합니다.
    private VideoAsset Asset() => new() { VideoPath = Path.Combine(_directory, "video.mkv"), Name = "한글 원본",
        Duration = TimeSpan.FromSeconds(1), Width = 16, Height = 16, FrameRateNumerator = 30 };

    // 필수 값과 삭제·오디오 불변식의 기존 예외 문구를 보존합니다.
    [Fact]
    public void AssetValidationPreservesFieldAndStateErrors()
    {
        Asset().Validate();
        Assert.Equal("영상 원본 정보가 올바르지 않습니다.", Assert.Throws<ArgumentException>(() => (Asset() with { Name = "\u0085\u3000" }).Validate()).Message);
        Assert.Equal("영구 삭제 기록은 목록에서 제외한 캡처 원본에만 사용할 수 있습니다.", Assert.Throws<ArgumentException>(() => (Asset() with { SourceDeleted = true }).Validate()).Message);
        Assert.Equal("별도 오디오 파일 경로가 올바르지 않습니다.", Assert.Throws<ArgumentException>(() => (Asset() with {
            AudioKind = VideoAudioKind.Sidecar, AudioPath = Path.Combine(_directory, "child", "..", "VIDEO.mkv") }).Validate()).Message);
        Assert.Equal("별도 오디오가 없는 영상에는 오디오 경로와 보정값을 지정할 수 없습니다.", Assert.Throws<ArgumentException>(() => (Asset() with { AudioPath = "" }).Validate()).Message);
    }

    // Windows 경로의 절대 경로 판정은 기존 공개 DTO 계약과 차등 비교합니다.
    [Theory]
    [InlineData(@"C:\video.mp4")]
    [InlineData(@"C:video.mp4")]
    [InlineData(@"\video.mp4")]
    [InlineData(@"\\server\share\video.mp4")]
    [InlineData(@"\\server")]
    [InlineData(@"\\?\C:\video.mp4")]
    [InlineData(@"\\.\C:\video.mp4")]
    [InlineData("")]
    public void AssetPathQualificationMatchesManagedContract(string path)
    {
        var asset = Asset() with { VideoPath = path };
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            Assert.Throws<ArgumentException>(asset.Validate);
        else asset.Validate();
    }

    // 존재·길이·크기 제한 및 누락 파일 오류가 실제 임시 파일과 일치합니다.
    [Fact]
    public void AvailabilityAndMetadataLimitsUseActualFiles()
    {
        var asset = Asset();
        Assert.False(NativeLibraryValidation.IsAvailable(asset.VideoPath, null, false, false));
        File.WriteAllBytes(asset.VideoPath, [1, 2, 3]);
        Assert.Equal(3, NativeLibraryValidation.Length(asset.VideoPath));
        Assert.Equal("크기 제한", Assert.Throws<InvalidDataException>(() => NativeLibraryValidation.Length(asset.VideoPath, 2, "크기 제한")).Message);
        NativeLibraryValidation.EnsureAvailable(asset.VideoPath, null, false, false);
        Assert.False(NativeLibraryValidation.IsAvailable(asset.VideoPath, null, false, true));
        Assert.Throws<FileNotFoundException>(() => NativeLibraryValidation.EnsureAvailable(asset.VideoPath, Path.Combine(_directory, "audio.wav"), true, false));
        File.WriteAllBytes(asset.VideoPath, []);
        Assert.True(NativeLibraryValidation.IsAvailable(asset.VideoPath, null, false, false));
        Assert.Throws<FileNotFoundException>(() => NativeLibraryValidation.EnsureAvailable(asset.VideoPath, null, false, false));
    }

    // 설정·소유 정보의 누락 필드와 복구 저널의 다른 폴더를 거부합니다.
    [Fact]
    public void RequiredMetadataAndJournalOwnershipRemainStrict()
    {
        var id = Guid.NewGuid();
        NativeLibraryValidation.ValidateConfiguration(id, _directory, []);
        Assert.Throws<InvalidDataException>(() => NativeLibraryValidation.ValidateConfiguration(id, _directory, null));
        Assert.Throws<InvalidDataException>(() => NativeLibraryValidation.ValidateConfiguration(id, _directory, ["\u3000"]));
        Assert.Throws<InvalidDataException>(() => NativeLibraryValidation.ValidateOwner(Guid.Empty, _directory));
        NativeLibraryValidation.ValidateJournal(Asset().VideoPath, Path.Combine(_directory, ".import.json"), id, id, 0);
        Assert.Throws<InvalidDataException>(() => NativeLibraryValidation.ValidateJournal(Asset().VideoPath, Path.Combine(_directory, "other", ".import.json"), id, id, 0));
    }

    // 등록 파일 열거·백업 덮어쓰기·취소는 원본을 보존하는 경계를 유지합니다.
    [Fact]
    public void RootFileOperationsPreserveBackupAndCancellation()
    {
        using var roots = new NativeLibraryRoots(Path.Combine(_directory, "assets"));
        var registry = Path.Combine(_directory, "registry");
        roots.CreateDirectory(registry);
        var source = Path.Combine(registry, "source.JSON");
        var target = Path.Combine(registry, "target.json");
        File.WriteAllText(source, "백업");
        File.WriteAllText(target, "손상");
        roots.RestoreBackup(source, target);
        Assert.Equal("백업", File.ReadAllText(source));
        Assert.Equal("백업", File.ReadAllText(target));
        Assert.Equal(2, roots.GetRegistryFiles(registry).Length);
        Assert.False(roots.FileExists(""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => roots.GetRegistryFiles(registry, cancellation.Token));
        Assert.Equal("백업", File.ReadAllText(source));
    }

    // 같은 길이의 수정과 파일 삭제도 분석 후 변경으로 판정하고 확장자 계약을 유지합니다.
    [Fact]
    public void ImportFingerprintRejectsModifiedAndMissingSources()
    {
        var path = Path.Combine(_directory, "한글.MP4");
        File.WriteAllBytes(path, [1, 2, 3]);
        var (length, modified) = NativeLibraryValidation.ReadImportFingerprint(path);
        Assert.Equal(new FileInfo(path).LastWriteTimeUtc, modified);
        NativeLibraryValidation.EnsureUnchanged(path, length, modified, "변경됨");
        Assert.Equal("변경됨", Assert.Throws<IOException>(() => NativeLibraryValidation.EnsureUnchanged(path, null, modified, "변경됨")).Message);
        File.SetLastWriteTimeUtc(path, modified.AddSeconds(2));
        Assert.Throws<IOException>(() => NativeLibraryValidation.EnsureUnchanged(path, length, modified, "변경됨"));
        File.Delete(path);
        Assert.Throws<IOException>(() => NativeLibraryValidation.EnsureUnchanged(path, length, modified, "변경됨"));
        Assert.Throws<FileNotFoundException>(() => NativeLibraryValidation.ReadImportFingerprint(path));
        Assert.Equal("MP4 영상만 가져올 수 있습니다.", Assert.Throws<InvalidOperationException>(() => NativeLibraryValidation.ReadImportFingerprint(Path.ChangeExtension(path, ".mkv"))).Message);
    }

    // 이번 검사에서 생성한 고유 임시 폴더만 정리합니다.
    public void Dispose() => Directory.Delete(_directory, true);
}
