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

    [Fact]
    // 진행 블록의 첫 프레임을 확인한 뒤에만 준비를 완료합니다.
    public async Task WaitForStartedAsync_Waits_For_Output_Frame_And_Stop_Is_Idempotent()
    {
        await using var session = CreateSession("[Console]::WriteLine('frame=1'); [Console]::WriteLine('progress=continue'); [Console]::ReadLine() | Out-Null; exit 0");
        await session.WaitForStartedAsync(TimeSpan.FromSeconds(10));
        Assert.True(session.HasOutputFrames);
        Assert.False(session.EncodingOptions!.UseHardwareEncoding);
        var results = await Task.WhenAll(session.StopAsync(default), session.StopAsync(default));
        Assert.Same(results[0], results[1]);
        var completion = await session.Completion;
        Assert.False(completion.Unexpected);
        Assert.Equal(0, completion.ExitCode);
        await session.DisposeAsync();
        await session.DisposeAsync();
    }

    [Fact]
    // 시작 전 인코더 오류와 모든 출력의 종료를 확인한 경우만 재시도합니다.
    public async Task WaitForStartedAsync_Allows_Retry_For_Encoder_Initialization_Failure()
    {
        await using var session = CreateSession("[Console]::Error.WriteLine('Error while opening encoder'); exit 1");
        var error = await Assert.ThrowsAsync<FfmpegRecordingStartupException>(() => session.WaitForStartedAsync(TimeSpan.FromSeconds(10)));
        Assert.True(error.CanRetryWithAnotherEncoder);
        Assert.False(error.PreserveOutput);
        Assert.False(error.HasOutputFrames);
    }

    [Fact]
    // 종료 직전의 늦은 프레임도 보존 판단에 반영하고 준비 성공으로 바꾸지 않습니다.
    public async Task WaitForStartedAsync_Drains_Late_Frames_Before_Classifying_Failure()
    {
        await using var session = CreateSession("[Console]::Error.WriteLine('Error while opening encoder'); [Console]::WriteLine('frame=1'); [Console]::WriteLine('progress=end'); exit 1");
        var error = await Assert.ThrowsAsync<FfmpegRecordingStartupException>(() => session.WaitForStartedAsync(TimeSpan.FromSeconds(10)));
        Assert.True(error.HasOutputFrames);
        Assert.True(error.PreserveOutput);
        Assert.False(error.CanRetryWithAnotherEncoder);
    }

    [Fact]
    // 출력이 없고 정상 종료 코드인 프로세스도 인코딩 세그먼트 성공으로 인정하지 않습니다.
    public async Task StopAsync_Rejects_Zero_Frame_Encoded_Output()
    {
        await using var session = CreateSession("[Console]::WriteLine('frame=0'); [Console]::WriteLine('progress=end'); exit 0");
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StopAsync(default));
    }

    [Fact]
    // 준비 뒤 사용자가 정지하지 않았는데 종료되면 실시간 종료 결과로 구분합니다.
    public async Task Completion_Reports_Unexpected_Exit_After_Ready()
    {
        await using var session = CreateSession("[Console]::WriteLine('frame=1'); [Console]::WriteLine('progress=continue'); Start-Sleep -Milliseconds 1500; exit 2");
        await session.WaitForStartedAsync(TimeSpan.FromSeconds(10));
        var completion = await session.Completion;
        Assert.True(completion.Unexpected);
        Assert.True(completion.HasOutputFrames);
        Assert.Equal(2, completion.ExitCode);
    }

    [Fact]
    // 준비 제한 시간 초과 시 뒤늦게 도착한 프레임을 보존하고 자동 재시도를 막습니다.
    public async Task WaitForStartedAsync_Timeout_Preserves_Late_Output()
    {
        await using var session = CreateSession("[Console]::ReadLine() | Out-Null; [Console]::WriteLine('frame=1'); [Console]::WriteLine('progress=continue'); exit 0");
        var error = await Assert.ThrowsAsync<FfmpegRecordingStartupException>(() => session.WaitForStartedAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Equal("Timeout", error.FailureKind);
        Assert.True(error.PreserveOutput);
        Assert.True(error.HasOutputFrames);
        Assert.False(error.CanRetryWithAnotherEncoder);
        Assert.False(session.IsRunning);
    }

    [Fact]
    // 준비 취소도 정상 종료 요청으로 이미 나온 프레임을 회수합니다.
    public async Task WaitForStartedAsync_Cancellation_Cleans_Up_And_Preserves_Frames()
    {
        await using var session = CreateSession("[Console]::ReadLine() | Out-Null; [Console]::WriteLine('frame=1'); [Console]::WriteLine('progress=end'); exit 0");
        using var cancellation = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.WaitForStartedAsync(TimeSpan.FromSeconds(10), cancellation.Token));
        Assert.True(session.HasOutputFrames);
        Assert.False(session.IsRunning);
    }

    [Theory]
    [InlineData("Permission denied; Could not write header")]
    [InlineData("No space left on device; Could not write header")]
    [InlineData("Error opening input; Error while opening encoder")]
    [InlineData("frame=0")]
    // 저장소 오류와 입력 오류 또는 불명확한 무출력은 인코더를 교체하지 않습니다.
    public void StartupFailure_Does_Not_Retry_Ambiguous_Or_Unrelated_Failure(string error)
    {
        var failure = FfmpegRecordingStartupException.FromCompletion(new(1, false, error, true));
        Assert.False(failure.CanRetryWithAnotherEncoder);
        Assert.True(failure.PreserveOutput);
    }

    [Fact]
    // 잘린 진단이나 읽기 실패로 출력 여부가 불명확하면 파일을 보존합니다.
    public void StartupFailure_Does_Not_Retry_Incomplete_Output_Observation()
    {
        var failure = FfmpegRecordingStartupException.FromCompletion(new(1, false, "Error while opening encoder", true)
        {
            OutputStateUncertain = true
        });
        Assert.False(failure.CanRetryWithAnotherEncoder);
        Assert.True(failure.PreserveOutput);
    }

    // 화면이나 사용자 앱에 영향을 주지 않는 자체 소유 프로세스로 진행 출력만 재현합니다.
    private static FfmpegRecordingSession CreateSession(string script)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("테스트 프로세스를 시작하지 못했습니다.");
        return new FfmpegRecordingSession(process, "test.capture.mkv", new ScreenRect(0, 0, 320, 240), 30,
            DateTimeOffset.UtcNow, CreateRealtimeEncodingOptions(30));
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
