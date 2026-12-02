using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class NativeScreenRecorderTests
{
    private static readonly ScreenRect Rect = new(0, 0, 159, 95);

    // 검증 시에도 실제 녹화의 표준 프로필 옵션을 사용합니다.
    private static RealtimeRecordingEncodingOptions Options(RealtimeRecordingEncoderKind encoder = RealtimeRecordingEncoderKind.MediaFoundationH264) =>
        RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(Rect, 30, RecordingQualityProfile.Standard, encoder);

    // 출력 전 인코더 실패에만 재시도하고 캡처·저장 오류나 이미 기록한 프레임은 보존합니다.
    [Theory]
    [InlineData(2u, 0uL, true)]
    [InlineData(2u, 1uL, false)]
    [InlineData(3u, 0uL, false)]
    [InlineData(4u, 0uL, false)]
    [InlineData(5u, 1uL, false)]
    public async Task StartupFailurePreservesStageAndOutput(uint stage, ulong frames, bool retry)
    {
        await using var session = new NativeScreenRecordingSession("unused.mkv", Rect, Options(), null, null,
            (_, _) => new(unchecked((int)0x80004005), stage, frames, null, TimeSpan.Zero));
        var error = await Assert.ThrowsAsync<FfmpegRecordingStartupException>(() => session.WaitForStartedAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(retry, error.CanRetryWithAnotherEncoder);
        Assert.Equal(!retry, error.PreserveOutput);
        Assert.Equal(frames > 0, error.HasOutputFrames);
    }

    // 준비·정지·해제의 수명과 실제 시작 시각을 화면 캡처 없이 검증합니다.
    [Fact]
    public async Task StopWaitCancellationDoesNotAbandonNativeCleanup()
    {
        var started = DateTimeOffset.UtcNow.AddSeconds(-3);
        using var release = new ManualResetEventSlim(false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new NativeScreenRecordingSession("unused.mkv", Rect, Options(), null, null, (progress, stop) =>
        {
            progress(new(started, 0, TimeSpan.Zero));
            entered.TrySetResult();
            progress(new(started, 1, TimeSpan.FromMilliseconds(40)));
            stop.WaitHandle.WaitOne();
            release.Wait();
            return new(0, 0, 30, started, TimeSpan.FromSeconds(1.25));
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await session.WaitForStartedAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(started, session.StartedAtUtc);
            using var wait = new CancellationTokenSource();
            wait.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.StopAsync(wait.Token));
            Assert.False(session.Completion.IsCompleted);
            Assert.False(session.IsRunning);
        }
        finally { release.Set(); }
        var output = await session.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(1.25), output.Duration);
        Assert.False((await session.Completion).Unexpected);
        await session.DisposeAsync();
        await session.DisposeAsync();
    }

    // 홀수 크기 패딩·제조사 프로브를 실제 엔진으로 확인하며 사용자 화면은 읽지 않습니다.
    [Fact]
    public async Task NativeProbeValidatesRegisteredEncodersWithoutDesktopCapture()
    {
        var probe = new NativeRecordingEncoderProbe();
        var available = await probe.ReadAvailableEncodersAsync(CancellationToken.None);
        Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, available);
        foreach (var encoder in available)
        {
            var options = Options(encoder);
            var settings = NativeScreenRecorder.ConvertOptions(Rect, options);
            Assert.Equal(160u, settings.Width);
            Assert.Equal(96u, settings.Height);
            var result = await probe.ValidateAsync(Rect, options, CancellationToken.None);
            Assert.True(result.Success, $"{encoder}: {result.Stage}: {result.Output}");
        }
    }

    // 기존 출력과 시작 전 취소는 GDI 캡처에 들어가기 전에 처리합니다.
    [Fact]
    public void NativeCaptureRejectsExistingOutputAndPreCancelledWork()
    {
        string path = Path.Combine(Path.GetTempPath(), $"EzShot-native-screen-{Guid.NewGuid():N}.mkv");
        File.WriteAllText(path, "이전 원본");
        try
        {
            var settings = NativeScreenRecorder.ConvertOptions(Rect, Options());
            var result = NativeScreenCapture.Record(path, 0, 0, 159, 95, settings, false, _ => { }, CancellationToken.None);
            Assert.NotEqual(0, result.Status);
            Assert.Equal(4u, result.Stage);
            Assert.Equal("이전 원본", File.ReadAllText(path));
            using var stop = new CancellationTokenSource(); stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => NativeScreenCapture.Record(path, 0, 0, 159, 95, settings, false, _ => { }, stop.Token));
        }
        finally { File.Delete(path); }
    }
}
