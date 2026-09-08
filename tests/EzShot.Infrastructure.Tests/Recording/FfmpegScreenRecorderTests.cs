using System.Diagnostics;
using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegScreenRecorderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_Throws_When_Ffmpeg_Path_Is_Blank(string? ffmpegPath)
    {
        Assert.Throws<ArgumentException>(() => new FfmpegScreenRecorder(ffmpegPath!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StartEncodedVideoRecording_Throws_When_Output_Path_Is_Blank(string? outputPath)
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);
        var options = CreateRealtimeEncodingOptions(30);

        Assert.Throws<ArgumentException>(
            () => recorder.StartEncodedVideoRecording(outputPath!, rect, options));
    }

    [Fact]
    public void StartEncodedVideoRecording_Throws_When_Source_Rect_Is_Empty()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 0, 720);
        var options = CreateRealtimeEncodingOptions(30);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartEncodedVideoRecording("temp.capture.mkv", rect, options));
    }

    [Fact]
    public void StartEncodedVideoRecording_Throws_When_FrameRate_Is_Not_Positive()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);
        var options = CreateRealtimeEncodingOptions(0);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartEncodedVideoRecording("temp.capture.mkv", rect, options));
    }

    [Fact]
    public async Task StopAsync_Writes_Diagnostics_When_Encoded_Recording_Process_Fails()
    {
        var testDirectory = CreateTestDirectory();
        try
        {
            var store = new FfmpegRecordingDiagnosticsStore(
                Path.Combine(testDirectory, "recording-diagnostics.json"));
            var rect = new ScreenRect(10, 20, 640, 360);
            var options = CreateRealtimeEncodingOptions(60);
            var process = StartFailingProcess(7);

            await using var session = new FfmpegRecordingSession(
                process,
                "temp.capture.mkv",
                rect,
                options.FrameRate,
                DateTimeOffset.UtcNow,
                options,
                store);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.StopAsync(CancellationToken.None));
            var entries = await store.ReadAsync();
            var entry = Assert.Single(entries);

            Assert.Contains("expected failure", exception.Message);
            Assert.Equal(RecordingQualityProfile.Standard, entry.Profile);
            Assert.Equal(RealtimeRecordingEncoderKind.MediaFoundationH264, entry.EncoderKind);
            Assert.Equal(RealtimeRecordingRateControlMode.ConstantBitrate, entry.RateControlMode);
            Assert.Equal(60, entry.FrameRate);
            Assert.Equal(8_000_000, entry.VideoBitrateBitsPerSecond);
            Assert.Equal(8_000_000, entry.MaxVideoBitrateBitsPerSecond);
            Assert.Equal(640, entry.Width);
            Assert.Equal(360, entry.Height);
            Assert.Equal(7, entry.ExitCode);
            Assert.Contains("expected failure", entry.StderrTail);
        }
        finally
        {
            DeleteTestDirectory(testDirectory);
        }
    }

    [Fact]
    public async Task StopAsync_Does_Not_Write_Diagnostics_When_Raw_Recording_Process_Fails()
    {
        var testDirectory = CreateTestDirectory();
        try
        {
            var store = new FfmpegRecordingDiagnosticsStore(
                Path.Combine(testDirectory, "recording-diagnostics.json"));
            var process = StartFailingProcess(8);

            await using var session = new FfmpegRecordingSession(
                process,
                "temp.capture.raw.mkv",
                new ScreenRect(0, 0, 320, 240),
                frameRate: 30,
                DateTimeOffset.UtcNow,
                encodingOptions: null,
                diagnosticsStore: store);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.StopAsync(CancellationToken.None));

            Assert.Empty(await store.ReadAsync());
        }
        finally
        {
            DeleteTestDirectory(testDirectory);
        }
    }

    [Fact]
    public async Task StopAsync_Preserves_Ffmpeg_Failure_When_Diagnostics_Write_Fails()
    {
        var testDirectory = CreateTestDirectory();
        try
        {
            Directory.CreateDirectory(testDirectory);
            var diagnosticsPath = Path.Combine(testDirectory, "recording-diagnostics.json");
            Directory.CreateDirectory(diagnosticsPath);
            var store = new FfmpegRecordingDiagnosticsStore(diagnosticsPath);
            var options = CreateRealtimeEncodingOptions(60);
            var process = StartFailingProcess(9);

            await using var session = new FfmpegRecordingSession(
                process,
                "temp.capture.mkv",
                new ScreenRect(0, 0, 320, 240),
                options.FrameRate,
                DateTimeOffset.UtcNow,
                options,
                store);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.StopAsync(CancellationToken.None));

            Assert.Contains("FFmpeg 녹화가 종료 코드 9", exception.Message);
            Assert.Contains("expected failure", exception.Message);
        }
        finally
        {
            DeleteTestDirectory(testDirectory);
        }
    }

    private static RealtimeRecordingEncodingOptions CreateRealtimeEncodingOptions(int frameRate)
    {
        return new RealtimeRecordingEncodingOptions(
            frameRate,
            VideoBitrateBitsPerSecond: 8_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 60,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.ConstantBitrate,
            MaxVideoBitrateBitsPerSecond: 8_000_000,
            Quality: 75);
    }

    private static Process StartFailingProcess(int exitCode)
    {
        return Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/d /c \"echo expected failure 1>&2 & exit /b {exitCode}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("테스트 프로세스를 시작하지 못했습니다.");
    }

    private static string CreateTestDirectory()
    {
        return Path.Combine(
            Path.GetTempPath(),
            "EzShot.Tests",
            Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTestDirectory(string testDirectory)
    {
        if (Directory.Exists(testDirectory))
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }
}
