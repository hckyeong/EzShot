using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class RecordingStartupCoordinatorTests
{
    private static readonly ScreenRect Rect = new(0, 0, 1920, 1080);

    // 첫 저장 검사와 실제 시작 성공 뒤에는 다음 후보를 검사하지 않습니다.
    [Fact]
    public async Task FirstSuccess_StopsProbing_AndSavesOnlyAfterReady()
    {
        var fixture = new Fixture();
        var coordinator = fixture.Create();
        var result = await coordinator.StartAsync(Rect, 30, RecordingQualityProfile.Standard,
            (options, ct) =>
            {
                Assert.Empty(fixture.Saved);
                return fixture.StartAsync(options, ct);
            });
        Assert.Equal(RealtimeRecordingEncoderKind.NvidiaH264, result);
        Assert.Equal(new[] { result }, fixture.Probed);
        Assert.Equal(new[] { result }, fixture.Saved);
        Assert.Equal(1, fixture.ListCalls);
    }

    // 해상도와 프레임률 및 프로필 변경은 기억한 인코더의 직접 시작을 유지합니다.
    [Fact]
    public async Task RememberedEncoder_SkipsAllProbesAcrossSettingsChanges()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.IntelQuickSyncH264 };
        var coordinator = fixture.Create();
        foreach (var profile in Enum.GetValues<RecordingQualityProfile>())
        {
            await coordinator.StartAsync(new ScreenRect(0, 0, 640 + (int)profile * 200, 480),
                30 + (int)profile * 10, profile, fixture.StartAsync);
        }
        Assert.All(fixture.Started, encoder => Assert.Equal(fixture.Remembered, encoder));
        Assert.Empty(fixture.Probed);
        Assert.Equal(0, fixture.ListCalls);
        Assert.Equal(1, fixture.LoadCalls);
    }

    // 기억한 QSV가 실패하면 같은 요청에서 다시 시도하지 않고 나머지 순서를 지킵니다.
    [Fact]
    public async Task RememberedFailure_ExcludesFailedEncoderFromRemainingCandidates()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.IntelQuickSyncH264 };
        fixture.StartFailures.UnionWith(new[] { RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingEncoderKind.NvidiaH264, RealtimeRecordingEncoderKind.AmdH264 });
        await fixture.Create().StartAsync(Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync);
        Assert.Equal(new[] { RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingEncoderKind.NvidiaH264, RealtimeRecordingEncoderKind.AmdH264,
            RealtimeRecordingEncoderKind.MediaFoundationH264 }, fixture.Started);
        Assert.Equal(fixture.Started.Skip(1), fixture.Probed);
        Assert.Equal(new[] { RealtimeRecordingEncoderKind.MediaFoundationH264 }, fixture.Saved);
    }

    // 검사를 통과한 후보도 실제 시작에 실패하면 다음 후보의 검사를 진행합니다.
    [Fact]
    public async Task ProbeSuccessWithStartupFailure_ContinuesToNextCandidate()
    {
        var fixture = new Fixture();
        fixture.StartFailures.Add(RealtimeRecordingEncoderKind.NvidiaH264);
        var result = await fixture.Create().StartAsync(Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync);
        Assert.Equal(RealtimeRecordingEncoderKind.AmdH264, result);
        Assert.Equal(new[] { RealtimeRecordingEncoderKind.NvidiaH264, RealtimeRecordingEncoderKind.AmdH264 }, fixture.Probed);
    }

    // 모든 실제 시작 실패는 기존 선호를 지우거나 영구 실패 목록으로 저장하지 않습니다.
    [Fact]
    public async Task AllStartupFailures_PreservePreviousPreferenceForNextRequest()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.IntelQuickSyncH264 };
        fixture.StartFailures.UnionWith(RecordingEncoderSelectionPolicy.GetCandidates());
        var coordinator = fixture.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartAsync(
            Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync));
        Assert.Equal(4, fixture.Started.Count);
        Assert.Empty(fixture.Saved);
        fixture.StartFailures.Clear();
        fixture.Started.Clear();
        fixture.Probed.Clear();
        var result = await coordinator.StartAsync(Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync);
        Assert.Equal(RealtimeRecordingEncoderKind.IntelQuickSyncH264, result);
        Assert.Empty(fixture.Probed);
        Assert.Single(fixture.Started);
    }

    // 파일 저장 실패 뒤에도 메모리에서 실제 성공 후보를 재사용합니다.
    [Fact]
    public async Task PreferenceWriteFailure_KeepsSuccessfulEncoderInMemory()
    {
        var fixture = new Fixture { SaveFailure = new IOException("저장 실패") };
        var coordinator = fixture.Create();
        await coordinator.StartAsync(Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync);
        await coordinator.StartAsync(Rect, 60, RecordingQualityProfile.Game, fixture.StartAsync);
        Assert.Single(fixture.Probed);
        Assert.Equal(1, fixture.ListCalls);
        Assert.Equal(1, fixture.LoadCalls);
        Assert.Equal(2, fixture.Started.Count);
    }

    // 공통 환경 실패는 다른 인코더로도 해결되지 않으므로 즉시 중단합니다.
    [Fact]
    public async Task CommonEnvironmentProbeFailure_DoesNotRetry()
    {
        var fixture = new Fixture { ProbeFailure = RecordingEncoderProbeFailureKind.CommonEnvironment };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Create().StartAsync(
            Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync));
        Assert.Single(fixture.Probed);
        Assert.Empty(fixture.Started);
        Assert.Empty(fixture.Saved);
    }

    // 후보 자체의 저장 검사 실패는 다음 후보 검사를 허용합니다.
    [Theory]
    [InlineData(RecordingEncoderProbeFailureKind.EncoderUnavailable)]
    [InlineData(RecordingEncoderProbeFailureKind.Timeout)]
    [InlineData(RecordingEncoderProbeFailureKind.InvalidOutput)]
    public async Task AllProbeFailures_ExhaustCandidatesWithoutSaving(RecordingEncoderProbeFailureKind failure)
    {
        var fixture = new Fixture { ProbeFailure = failure };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Create().StartAsync(
            Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync));
        Assert.Contains("MF 소프트웨어", error.Message);
        Assert.Contains("Encode", error.Message);
        Assert.Contains("검사 결과", error.Message);
        Assert.Equal(RecordingEncoderSelectionPolicy.GetCandidates(), fixture.Probed);
        Assert.Empty(fixture.Started);
        Assert.Empty(fixture.Saved);
    }

    // 진행 안내에는 현재 검사와 실제 시작에 사용하는 후보 이름이 포함됩니다.
    [Fact]
    public async Task Progress_IdentifiesCurrentEncoder()
    {
        var fixture = new Fixture();
        fixture.StartFailures.Add(RealtimeRecordingEncoderKind.NvidiaH264);
        var progress = new CapturingProgress();
        await fixture.Create().StartAsync(Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync, progress);
        Assert.Equal(4, progress.Messages.Count);
        Assert.All(progress.Messages.Take(2), message => Assert.Contains("NVIDIA", message));
        Assert.All(progress.Messages.Skip(2), message => Assert.Contains("AMD", message));
    }

    // 콜백에는 선호와 재시도 문맥을 제공하고 종료 뒤에는 주변 실행 흐름을 복원합니다.
    [Fact]
    public async Task AttemptContext_DescribesRetryAndIsRestoredAfterCallback()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.IntelQuickSyncH264 };
        fixture.StartFailures.Add(RealtimeRecordingEncoderKind.IntelQuickSyncH264);
        var contexts = new List<RecordingStartupAttemptContext>();
        Assert.Null(RecordingStartupCoordinator.CurrentAttemptContext);
        await fixture.Create().StartAsync(Rect, 30, RecordingQualityProfile.Standard, async (options, ct) =>
        {
            await Task.Yield();
            contexts.Add(Assert.IsType<RecordingStartupAttemptContext>(RecordingStartupCoordinator.CurrentAttemptContext));
            return await fixture.StartAsync(options, ct);
        });
        Assert.Equal(2, contexts.Count);
        Assert.True(contexts[0].UsedRememberedEncoder);
        Assert.False(contexts[0].IsRetry);
        Assert.False(contexts[1].UsedRememberedEncoder);
        Assert.True(contexts[1].IsRetry);
        Assert.All(contexts, context => Assert.Equal("검사용 실행 파일", context.FfmpegIdentity));
        Assert.Null(RecordingStartupCoordinator.CurrentAttemptContext);
    }

    private sealed class CapturingProgress : IProgress<string>
    {
        public List<string> Messages { get; } = [];

        // 비동기 디스패치 없이 진행 문구를 발생 순서대로 수집합니다.
        public void Report(string value) => Messages.Add(value);
    }

    // 출력이 있거나 보존해야 하거나 재시도 불가인 시작 실패는 후보를 전환하지 않습니다.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task UnsafeStartupFailure_IsPropagated(bool frames, bool preserve, bool retry)
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.NvidiaH264 };
        var error = new FfmpegRecordingStartupException("실패", "Unknown", "Startup", 1, "오류", frames, retry, preserve);
        var actual = await Assert.ThrowsAsync<FfmpegRecordingStartupException>(() => fixture.Create().StartAsync<int>(
            Rect, 30, RecordingQualityProfile.Standard, (_, _) => Task.FromException<int>(error)));
        Assert.Same(error, actual);
        Assert.Equal(0, fixture.ListCalls);
        Assert.Empty(fixture.Saved);
    }

    // 분류되지 않은 오류는 재시도나 선호 변경 없이 전달합니다.
    [Fact]
    public async Task UnknownStartupException_IsPropagated()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.NvidiaH264 };
        await Assert.ThrowsAsync<IOException>(() => fixture.Create().StartAsync<int>(Rect, 30,
            RecordingQualityProfile.Standard, (_, _) => throw new IOException("디스크 오류")));
        Assert.Equal(0, fixture.ListCalls);
        Assert.Empty(fixture.Saved);
    }

    // 사용자 취소는 시간 초과로 변환하지 않고 준비 작업을 중단합니다.
    [Fact]
    public async Task UserCancellation_IsPreserved()
    {
        var fixture = new Fixture();
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Create().StartAsync(
            Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync, cancellationToken: source.Token));
        Assert.Equal(0, fixture.LoadCalls);
    }

    // 전체 준비 제한이 지나면 콜백의 정리 완료를 기다린 뒤 시간 초과로 알립니다.
    [Fact]
    public async Task OverallTimeout_CancelsStartupAndReturnsTimeout()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.NvidiaH264 };
        var cleaned = false;
        await Assert.ThrowsAsync<TimeoutException>(() => fixture.Create(TimeSpan.FromMilliseconds(50)).StartAsync<int>(
            Rect, 30, RecordingQualityProfile.Standard, async (_, ct) =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); return 0; }
                finally { cleaned = true; }
            }));
        Assert.True(cleaned);
        Assert.Empty(fixture.Saved);
    }

    // 동시 시작 요청은 대기 후 두 번째 녹화를 만들지 않고 거부합니다.
    [Fact]
    public async Task ConcurrentStart_IsRejected()
    {
        var fixture = new Fixture { Remembered = RealtimeRecordingEncoderKind.NvidiaH264 };
        var coordinator = fixture.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = coordinator.StartAsync(Rect, 30, RecordingQualityProfile.Standard, (_, _) =>
        {
            entered.SetResult();
            return release.Task;
        });
        await entered.Task;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartAsync(
                Rect, 30, RecordingQualityProfile.Standard, fixture.StartAsync));
        }
        finally { release.SetResult(1); }
        Assert.Equal(1, await first);
    }

    private sealed class Fixture
    {
        public RealtimeRecordingEncoderKind? Remembered { get; init; }
        public RecordingEncoderProbeFailureKind ProbeFailure { get; init; }
        public Exception? SaveFailure { get; init; }
        public HashSet<RealtimeRecordingEncoderKind> StartFailures { get; } = [];
        public List<RealtimeRecordingEncoderKind> Probed { get; } = [];
        public List<RealtimeRecordingEncoderKind> Started { get; } = [];
        public List<RealtimeRecordingEncoderKind> Saved { get; } = [];
        public int ListCalls { get; private set; }
        public int LoadCalls { get; private set; }

        // 실제 외부 프로세스와 파일 없이 의존성을 관찰 가능한 대리자로 구성합니다.
        public RecordingStartupCoordinator Create(TimeSpan? timeout = null) => new(
            _ =>
            {
                ListCalls++;
                return Task.FromResult<IReadOnlySet<RealtimeRecordingEncoderKind>>(RecordingEncoderSelectionPolicy.GetCandidates().ToHashSet());
            },
            (_, options, _) =>
            {
                Probed.Add(options.EncoderKind);
                Assert.False(options.UseHardwareEncoding);
                return Task.FromResult(new RecordingEncoderProbeResult(ProbeFailure == RecordingEncoderProbeFailureKind.None,
                    ProbeFailure, 0, "검사 결과", "Encode"));
            },
            _ => { LoadCalls++; return Task.FromResult(Remembered); },
            (encoder, _) =>
            {
                if (SaveFailure is not null) return Task.FromException(SaveFailure);
                Saved.Add(encoder);
                return Task.CompletedTask;
            }, preparationTimeout: timeout, ffmpegIdentity: "검사용 실행 파일");

        // 지정한 후보만 초기화 오류를 내고 나머지는 준비 완료를 반환합니다.
        public Task<RealtimeRecordingEncoderKind> StartAsync(RealtimeRecordingEncodingOptions options, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Started.Add(options.EncoderKind);
            if (StartFailures.Contains(options.EncoderKind))
                throw new FfmpegRecordingStartupException("초기화 실패", "EncoderInitialization", "Startup", 1,
                    "인코더를 열 수 없습니다.", false, true, false);
            return Task.FromResult(options.EncoderKind);
        }
    }
}
