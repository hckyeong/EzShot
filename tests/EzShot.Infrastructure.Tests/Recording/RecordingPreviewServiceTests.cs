using EzShot.Core.Capture;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class RecordingPreviewServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-preview-" + Guid.NewGuid().ToString("N"));
    // 미리보기 원본과 결과는 검사 전용 폴더에만 만듭니다.
    public RecordingPreviewServiceTests() => Directory.CreateDirectory(root);

    // 외부 실행기 없이도 최대 720p·15FPS·무음 미리보기가 실제 디코딩돼야 합니다.
    [Fact]
    public async Task CreatePreviewAsync_UsesNativeEngineAndPreservesPreviewProfile()
    {
        var input = Path.Combine(root, "capture.mkv");
        await NativeRecordingTestMedia.CreateVideoAsync(input);
        var service = new RecordingPreviewService(new TempRecordingStore(root));
        var path = await service.CreatePreviewAsync(input, new ScreenRect(0, 0, 1920, 1080), 30, CancellationToken.None);
        var info = await NativeVideoReader.ProbeAsync(path);
        Assert.EndsWith(".preview.mp4", path);
        Assert.Equal(1280u, info.Width); Assert.Equal(720u, info.Height); Assert.Equal(0u, info.HasAudio);
        Assert.Equal(15u, info.FrameRateNumerator / info.FrameRateDenominator);
    }

    // 손상된 입력으로 실패하면 원본은 남고 부분 미리보기는 남지 않습니다.
    [Fact]
    public async Task CreatePreviewAsync_PreservesInputOnFailure()
    {
        string input = Path.Combine(root, "invalid.mkv"); File.WriteAllText(input, "손상된 입력");
        var service = new RecordingPreviewService(new TempRecordingStore(root));
        await Assert.ThrowsAnyAsync<Exception>(() => service.CreatePreviewAsync(input, new ScreenRect(0, 0, 160, 96), 20, CancellationToken.None));
        Assert.Equal("손상된 입력", File.ReadAllText(input));
        Assert.Empty(Directory.EnumerateFiles(root, "*.preview.mp4"));
    }

    // 취소된 요청도 새 미리보기 파일을 게시하지 않습니다.
    [Fact]
    public async Task CreatePreviewAsync_DoesNotPublishCancelledWork()
    {
        string input = Path.Combine(root, "capture.mkv");
        await NativeRecordingTestMedia.CreateVideoAsync(input);
        using var token = new CancellationTokenSource(); token.Cancel();
        var service = new RecordingPreviewService(new TempRecordingStore(root));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreatePreviewAsync(input, new ScreenRect(0, 0, 160, 96), 20, token.Token));
        Assert.Empty(Directory.EnumerateFiles(root, "*.preview.mp4"));
    }

    // 생성한 합성 파일만 삭제합니다.
    public void Dispose() => Directory.Delete(root, true);
}
