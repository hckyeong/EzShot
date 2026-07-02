using EzShot.Core.Capture;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class RecordingPreviewServiceTests : IDisposable
{
    private readonly string _testDirectory;

    public RecordingPreviewServiceTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task CreatePreviewAsync_Runs_Ffmpeg_With_Preview_Arguments_And_Returns_Path()
    {
        var runner = new FakeRecordingProcessRunner();
        var store = new TempRecordingStore(_testDirectory);
        var service = new RecordingPreviewService(store, runner);
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var previewPath = await service.CreatePreviewAsync(
            "capture.capture.mkv",
            rect,
            sourceFrameRate: 30,
            CancellationToken.None);

        Assert.EndsWith(".preview.mp4", previewPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"capture.capture.mkv\"", runner.Arguments);
        Assert.Contains($"\"{previewPath}\"", runner.Arguments);
        Assert.Contains("-c:v h264_mf", runner.Arguments);
        Assert.Contains("-b:v 2000000", runner.Arguments);
        Assert.DoesNotContain("-f rawvideo", runner.Arguments);
        Assert.DoesNotContain("-pix_fmt bgra", runner.Arguments);
        Assert.DoesNotContain("-s 1920x1080", runner.Arguments);
        Assert.DoesNotContain("libx264", runner.Arguments);
        Assert.DoesNotContain("-preset", runner.Arguments);
        Assert.DoesNotContain("-crf", runner.Arguments);
    }

    [Fact]
    public async Task CreatePreviewAsync_Deletes_Preview_File_When_Ffmpeg_Fails()
    {
        var runner = new FakeRecordingProcessRunner
        {
            OnRun = arguments =>
            {
                var outputPath = arguments.Split('"', StringSplitOptions.RemoveEmptyEntries).Last();
                File.WriteAllText(outputPath, "partial preview");
                throw new InvalidOperationException("preview failed");
            }
        };
        var store = new TempRecordingStore(_testDirectory);
        var service = new RecordingPreviewService(store, runner);
        var rect = new ScreenRect(0, 0, 640, 360);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreatePreviewAsync("capture.capture.mkv", rect, 15, CancellationToken.None));

        Assert.False(Directory.EnumerateFiles(_testDirectory, "*.preview.mp4").Any());
    }

    [Fact]
    public async Task CreatePreviewAsync_Deletes_Preview_File_When_Ffmpeg_Is_Canceled()
    {
        var runner = new FakeRecordingProcessRunner
        {
            OnRun = arguments =>
            {
                var outputPath = arguments.Split('"', StringSplitOptions.RemoveEmptyEntries).Last();
                File.WriteAllText(outputPath, "partial preview");
                throw new OperationCanceledException();
            }
        };
        var store = new TempRecordingStore(_testDirectory);
        var service = new RecordingPreviewService(store, runner);
        var rect = new ScreenRect(0, 0, 640, 360);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.CreatePreviewAsync("capture.capture.mkv", rect, 15, CancellationToken.None));

        Assert.False(Directory.EnumerateFiles(_testDirectory, "*.preview.mp4").Any());
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    private sealed class FakeRecordingProcessRunner : IRecordingProcessRunner
    {
        public string Arguments { get; private set; } = string.Empty;
        public Action<string>? OnRun { get; init; }

        public Task RunAsync(string arguments, CancellationToken cancellationToken)
        {
            Arguments = arguments;
            OnRun?.Invoke(arguments);
            return Task.CompletedTask;
        }
    }
}
