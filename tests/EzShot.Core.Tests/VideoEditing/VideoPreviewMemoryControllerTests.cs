using EzShot.App.Services;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewMemoryControllerTests
{
    private const long MiB = 1024L * 1024;
    private const long Total = 8 * 1024 * MiB;

    // 기존 표시 예약을 유지한 같은 크기 재빌드는 한 세션분 예산만으로 완료됩니다.
    [Fact]
    public async Task RetainedDisplayReservationIsNotCountedAsNewFreeSpace()
    {
        using var controller = Create(() => Healthy());
        await controller.SetPercentAsync(1);
        var frame = controller.Managed.LimitBytes / 7;
        var previous = await controller.RegisterSessionAsync(frame, false, scratchBytes: frame * 3);
        using var display = await controller.Managed.ReserveAsync(frame * 3, default);
        previous.Dispose();
        var replacement = await controller.RegisterSessionAsync(frame, false, scratchBytes: frame * 3,
            retainedBytes: frame * 3).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(frame * 7, controller.Managed.OptionalReserveBytes);
        Assert.Equal(frame * 3, controller.Managed.UsedBytes);
        using var supply = await controller.Managed.ReserveAsync(frame * 4, default);
        Assert.True(controller.Managed.UsedBytes <= controller.Managed.LimitBytes);
        replacement.Dispose(); supply.Dispose(); display.Dispose();
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
        Assert.Equal(0, controller.Managed.UsedBytes);
    }

    // 닫기로 등록 대기를 취소해도 표시 예약은 소유자에게 남고 임시 세션 보호치는 제거됩니다.
    [Fact]
    public async Task CancellingRegistrationWithRetainedDisplayReturnsOnlySessionProtection()
    {
        using var controller = Create(() => Healthy());
        await controller.SetPercentAsync(1);
        var frame = controller.Managed.LimitBytes / 7;
        using var display = await controller.Managed.ReserveAsync(frame * 3, default);
        using var held = await controller.Managed.ReserveAsync(frame, default);
        using var closing = new CancellationTokenSource();
        var registering = controller.RegisterSessionAsync(frame, false, closing.Token,
            scratchBytes: frame * 3, retainedBytes: frame * 3);
        Assert.False(registering.IsCompleted);
        closing.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registering.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
        Assert.Equal(frame * 4, controller.Managed.UsedBytes);
        held.Dispose(); display.Dispose();
        Assert.Equal(0, controller.Managed.UsedBytes);
    }

    // 표시 예약은 현재 세션의 작업 공간 범위 안에서만 차감할 수 있습니다.
    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public async Task RejectsRetainedBytesOutsideScratch(long retained)
    {
        using var controller = Create(() => Healthy());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => controller.RegisterSessionAsync(1, false,
            scratchBytes: 3, retainedBytes: retained));
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
    }

    // 효과 작업 공간을 필수 보호치에만 더하고 세션 반환 시 함께 해제합니다.
    [Fact]
    public async Task EffectScratchIsProtectedWithoutIncreasingNativeFrameLimit()
    {
        using var controller = Create(() => Healthy());
        var session = await controller.RegisterSessionAsync(100 * MiB, true, scratchBytes: 400 * MiB);
        Assert.Equal(800 * MiB + 128 * 1024, controller.Managed.OptionalReserveBytes);
        Assert.Equal(512 * MiB, controller.Native.LimitBytes);
        Assert.Equal(0, controller.Managed.UsedBytes);
        session.Dispose();
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
    }

    // 프레임만 들어가는 낮은 상한은 효과의 동시 작업 공간까지 확보하지 못하면 즉시 거절합니다.
    [Fact]
    public async Task EffectScratchRegistrationRejectsInsufficientBudgetImmediately()
    {
        using var controller = Create(() => Healthy());
        await controller.SetPercentAsync(1);
        var frame = controller.Managed.LimitBytes / 4;
        var registering = controller.RegisterSessionAsync(frame, false, scratchBytes: frame * 4);
        Assert.True(registering.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => registering);
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
        Assert.Equal(0, controller.Managed.UsedBytes);
    }

    // 효과가 사용 중인 작업 공간 아래로 비율을 줄이려는 요청은 대기 없이 거절합니다.
    [Fact]
    public async Task RatioReductionIncludesEffectScratchInRequiredMinimum()
    {
        using var controller = Create(() => Healthy());
        using var session = await controller.RegisterSessionAsync(12 * MiB, false, scratchBytes: 48 * MiB);
        var before = controller.State;
        var reducing = controller.SetPercentAsync(1);
        Assert.True(reducing.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reducing);
        Assert.Equal(before, controller.State);
        Assert.Equal(96 * MiB, controller.Managed.OptionalReserveBytes);
    }

    // 기존 호출은 효과 공간을 요구하지 않고 원래 네 프레임 계약을 그대로 보존합니다.
    [Fact]
    public async Task ExistingSessionSignatureKeepsFourFrameRequirement()
    {
        using var controller = Create(() => Healthy());
        using var session = await controller.RegisterSessionAsync(16 * MiB, false, CancellationToken.None);
        Assert.Equal(64 * MiB, controller.Managed.OptionalReserveBytes);
    }

    // 음수나 합산 불가능한 효과 작업 크기를 등록 전에 거절합니다.
    [Theory]
    [InlineData(-1)] [InlineData(long.MaxValue)]
    public async Task RejectsInvalidEffectScratchBeforeRegistration(long scratch)
    {
        using var controller = Create(() => Healthy());
        await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(() => controller.RegisterSessionAsync(MiB, true, scratchBytes: scratch));
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
    }

    // 100% 설정에서도 물리 메모리 안전 여유를 남긴 유효 상한만 할당에 사용합니다.
    [Fact]
    public async Task FullPercentStillPreservesPhysicalSafetyReserve()
    {
        using var controller = Create(() => Healthy());
        await controller.SetPercentAsync(100);
        Assert.Equal(100, controller.State.Percent);
        Assert.Equal(Total / 2 - 512 * MiB, controller.State.LimitBytes);
        Assert.False(controller.Managed.TryReserve(controller.State.LimitBytes + 1, out _));
    }

    // 운영체제 여유가 줄면 소유 중인 바이트에 남은 안전 여유만 더한 상한을 적용합니다.
    [Fact]
    public async Task SampleRestrictsNewAllocationsBeforeSystemReserveIsExhausted()
    {
        var status = Healthy();
        using var controller = Create(() => status);
        await controller.SetPercentAsync(100);
        using var held = await controller.Native.ReserveAsync(256 * MiB, CancellationToken.None);
        status = new(Total, 1024 * MiB, Total);
        controller.SampleMemoryPressure();
        Assert.Equal(768 * MiB, controller.State.LimitBytes);
        Assert.Equal(256 * MiB, controller.State.UsedBytes);
        Assert.False(controller.Managed.TryReserve(512 * MiB + 1, out _));
        Assert.Equal(100, controller.State.Percent);
    }

    // 비율 변경 직전의 커밋 여유가 지난 감시 값보다 작으면 신선한 값으로 제한합니다.
    [Fact]
    public async Task PercentChangeUsesFreshCommitHeadroom()
    {
        var status = Healthy();
        using var controller = Create(() => status);
        status = new(Total, Total, 600 * MiB);
        await controller.SetPercentAsync(100);
        Assert.Equal(600 * MiB - Total / 20, controller.State.LimitBytes);
        Assert.Equal(100, controller.State.Percent);
    }

    // 새 창은 최신 유효 상한이 기존 필수 공간보다 줄어든 경우에만 추가 등록을 거절합니다.
    [Fact]
    public async Task NewSessionRejectsFreshLowHeadroomWithoutRemovingExistingSession()
    {
        var status = Healthy();
        using var controller = Create(() => status);
        using var existing = await controller.RegisterSessionAsync(100 * MiB, false);
        status = new(Total, 600 * MiB, Total);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.RegisterSessionAsync(MiB, false));
        Assert.Equal(88 * MiB, controller.State.LimitBytes);
        Assert.Equal(400 * MiB, controller.Managed.OptionalReserveBytes);
        Assert.Equal(20, controller.State.Percent);
        status = Healthy(); controller.SampleMemoryPressure();
        Assert.Equal(Total / 5, controller.State.LimitBytes);
    }

    // 설정 변경과 새 창 등록의 첫 회수부터 호출 스레드 밖에서 수행합니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitialReclamationDoesNotRunOnCallingThread(bool changePercent)
    {
        using var controller = Create(() => Healthy());
        using var held = await controller.Managed.ReserveAsync(changePercent ? 200 * MiB : controller.Managed.LimitBytes - MiB,
            CancellationToken.None);
        var caller = Environment.CurrentManagedThreadId;
        var reclaimerThread = caller;
        using var reclaimed = new ManualResetEventSlim();
        using var callback = controller.Managed.RegisterReclaimer(_ =>
        {
            reclaimerThread = Environment.CurrentManagedThreadId;
            held.Dispose(); reclaimed.Set();
        });
        Task operation = changePercent ? controller.SetPercentAsync(1) : controller.RegisterSessionAsync(MiB, false);
        Assert.True(reclaimed.Wait(TimeSpan.FromSeconds(2)));
        Assert.NotEqual(caller, reclaimerThread);
        await operation;
        if (operation is Task<IDisposable> registering) (await registering).Dispose();
    }

    // 여러 창의 필수 버퍼와 오디오를 공통 예산에 집계하고 닫힌 뒤 모두 반환합니다.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task MultipleSessionsAccountForRequiredBuffersAndReturnEverything(int count)
    {
        using var controller = Create(() => Healthy());
        const long frame = 100 * MiB;
        var resources = new List<IDisposable>();
        try
        {
            for (var index = 0; index < count; index++)
            {
                resources.Add(controller.RegisterWindow());
                resources.Add(await controller.RegisterSessionAsync(frame, true));
                resources.Add(await controller.Managed.ReserveAsync(2 * frame, CancellationToken.None));
                resources.Add(await controller.Native.ReserveAsync(2 * frame, CancellationToken.None));
                resources.Add(await controller.NativeAudio.ReserveAsync(128 * 1024, CancellationToken.None));
            }
            var expected = count * (4 * frame + 128 * 1024);
            Assert.Equal(expected, controller.Managed.OptionalReserveBytes);
            Assert.Equal(expected, controller.State.UsedBytes);
            Assert.Equal(count * 2 * frame, controller.Native.UsedBytes);
            Assert.Equal(Math.Max(512 * MiB, count * 2 * frame), controller.Native.LimitBytes);
        }
        finally
        {
            foreach (var resource in resources.AsEnumerable().Reverse()) resource.Dispose();
        }
        Assert.Equal(0, controller.State.UsedBytes);
        Assert.Equal(0, controller.Native.UsedBytes);
        Assert.Equal(0, controller.NativeAudio.UsedBytes);
        Assert.Equal(0, controller.Managed.OptionalReserveBytes);
        Assert.Equal(512 * MiB, controller.Native.LimitBytes);
    }

    // 반환 대기 중인 네이티브 예약이 끝나면 비율 축소가 정상 완료됩니다.
    [Fact]
    public async Task ReductionCompletesAfterPinnedNativeReservationIsReleased()
    {
        using var controller = Create(() => Healthy());
        using var held = await controller.Native.ReserveAsync(200 * MiB, CancellationToken.None);
        var changing = controller.SetPercentAsync(1);
        Assert.False(changing.IsCompleted);
        Assert.True(controller.State.IsReducing);
        Assert.True(controller.Managed.OptionalAllocationsPaused);
        Assert.Equal(200 * MiB, controller.State.UsedBytes);
        held.Dispose();
        await changing.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, controller.State.Percent);
        Assert.Equal(Total / 100, controller.State.LimitBytes);
        Assert.Equal(0, controller.State.UsedBytes);
        Assert.False(controller.State.IsReducing);
        Assert.False(controller.Managed.OptionalAllocationsPaused);
    }

    // 필수 최소에 몇 바이트 못 미치는 비율은 반환 대기를 시작하지 않고 거절합니다.
    [Fact]
    public async Task RatioJustBelowRequiredMinimumFailsImmediately()
    {
        using var controller = Create(() => Healthy());
        var frame = (Total / 100) / 4 + 1;
        using var session = await controller.RegisterSessionAsync(frame, false);
        var before = controller.State;
        var rejected = controller.SetPercentAsync(1);
        Assert.True(rejected.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rejected);
        Assert.Equal(before, controller.State);
        Assert.False(controller.Managed.OptionalAllocationsPaused);
    }

    // 최초 저장값만 반영하고 여러 창에서 초기화를 반복해도 사용 중 비율은 유지합니다.
    [Fact]
    public async Task SavedPercentInitializationIsIdempotentAcrossWindows()
    {
        using var controller = Create(() => Healthy());
        controller.InitializePercent(35);
        using var firstWindow = controller.RegisterWindow();
        using var session = await controller.RegisterSessionAsync(MiB, false);
        controller.InitializePercent(20);
        using var secondWindow = controller.RegisterWindow();
        Assert.Equal(35, controller.State.Percent);
    }

    // 최초 총량 조회 실패에서는 임의의 고정 예산으로 세션을 시작하지 않습니다.
    [Fact]
    public async Task MissingInitialSystemMemoryRejectsSessions()
    {
        using var controller = Create(() => new(0, 0, 0, false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.RegisterSessionAsync(MiB, false));
    }

    // 새 창 등록은 기존 창의 필수 공간을 중복해서 여유 공간으로 요구하지 않습니다.
    [Fact]
    public async Task AdditionalSessionRequiresOnlyItsOwnFreeSpace()
    {
        using var controller = Create(() => Healthy());
        using var held = await controller.Managed.ReserveAsync(controller.Managed.LimitBytes - 450 * MiB, CancellationToken.None);
        using var first = await controller.RegisterSessionAsync(50 * MiB, false);
        using var second = await controller.RegisterSessionAsync(100 * MiB, false);
        Assert.Equal(600 * MiB, controller.Managed.OptionalReserveBytes);
    }

    // 기본 비율과 변경 비율이 전체 RAM에 적용되고 자식 사용량은 중복 합산되지 않습니다.
    [Fact]
    public async Task RatioAndNativeUsageUseOneRootBudget()
    {
        using var controller = Create(() => Healthy());
        Assert.Equal(Total / 5, controller.State.LimitBytes);
        await controller.SetPercentAsync(30);
        using var pixels = await controller.Native.ReserveAsync(16 * MiB, CancellationToken.None);
        using var audio = await controller.NativeAudio.ReserveAsync(MiB, CancellationToken.None);
        Assert.Equal(17 * MiB, controller.State.UsedBytes);
        Assert.Equal((long)((decimal)Total * 30 / 100), controller.State.LimitBytes);
    }

    // 필수 버퍼 합계가 상한을 넘으면 새 창과 더 작은 비율을 명확히 거절합니다.
    [Fact]
    public async Task SessionsRejectInsufficientLimitsAndReleaseTheirMinimum()
    {
        using var controller = Create(() => Healthy());
        using var session = await controller.RegisterSessionAsync(100 * MiB, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetPercentAsync(1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.RegisterSessionAsync(400 * MiB, false));
        Assert.Equal(20, controller.State.Percent);
        session.Dispose(); session.Dispose();
        await controller.SetPercentAsync(1);
        Assert.Equal(1, controller.State.Percent);
    }

    // 조회 실패는 마지막 정상 총량을 보존하고 선택적 할당만 중지합니다.
    [Fact]
    public void FailedStatusPreservesLastKnownMemoryAndPausesPrefetch()
    {
        var status = Healthy();
        using var controller = Create(() => status);
        status = new(0, 0, 0, false); controller.SampleMemoryPressure();
        Assert.False(controller.State.Available);
        Assert.Equal(Total, controller.State.TotalPhysicalBytes);
        Assert.False(controller.Managed.TryReserve(1, out _, 1));
        Assert.True(controller.Managed.TryReserve(1, out var required));
        required!.Dispose();
        status = Healthy(); controller.SampleMemoryPressure();
        Assert.True(controller.State.Available);
        Assert.True(controller.Managed.TryReserve(1, out var optional, 1));
        optional!.Dispose();
    }

    // 물리 메모리 압력과 커밋 압력은 모두 선행 렌더를 멈추고 세 번의 회복을 기다립니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MemoryPressureRequiresThreeConsecutiveHealthySamples(bool physical)
    {
        var status = Healthy();
        using var controller = Create(() => status);
        status = physical ? new(Total, 100 * MiB, Total) : new(Total, Total, 100 * MiB);
        controller.SampleMemoryPressure();
        Assert.True(controller.State.UnderPressure);
        Assert.False(controller.Managed.TryReserve(1, out _, 1));
        status = Healthy();
        controller.SampleMemoryPressure(); controller.SampleMemoryPressure();
        Assert.True(controller.State.UnderPressure);
        controller.SampleMemoryPressure();
        Assert.False(controller.State.UnderPressure);
        Assert.True(controller.Managed.TryReserve(1, out var optional, 1));
        optional!.Dispose();
    }

    // 실제 메모리 부족량만큼 회수 콜백을 실행해 유휴 예약을 반환합니다.
    [Fact]
    public async Task PressureReclaimsAvailableCacheReservations()
    {
        var status = Healthy();
        using var controller = Create(() => status);
        using var cached = await controller.Managed.ReserveAsync(1024 * MiB, CancellationToken.None);
        using var reclaim = controller.Managed.RegisterReclaimer(_ => cached.Dispose());
        status = new(Total, 64 * MiB, Total);
        controller.SampleMemoryPressure();
        Assert.True(controller.State.UnderPressure);
        Assert.Equal(0, controller.State.UsedBytes);
    }

    // 축소 대기를 취소하면 비율과 상한을 복구하고 기존 예약을 보존합니다.
    [Fact]
    public async Task CancelledReductionRestoresLimitAndExistingReservation()
    {
        using var controller = Create(() => Healthy());
        using var held = await controller.Managed.ReserveAsync(200 * MiB, CancellationToken.None);
        var before = controller.State;
        using var cancellation = new CancellationTokenSource();
        var changing = controller.SetPercentAsync(1, cancellation.Token);
        Assert.True(controller.State.IsReducing);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => changing);
        Assert.Equal(before.LimitBytes, controller.State.LimitBytes);
        Assert.Equal(before.Percent, controller.State.Percent);
        Assert.Equal(200 * MiB, controller.State.UsedBytes);
        Assert.False(controller.State.IsReducing);
    }

    // 세션 등록 대기 취소는 보호치와 네이티브 상한을 함께 되돌립니다.
    [Fact]
    public async Task CancelledRegistrationRollsBackSessionProtection()
    {
        using var controller = Create(() => Healthy());
        using var held = await controller.Managed.ReserveAsync(controller.Managed.LimitBytes - MiB, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var registering = controller.RegisterSessionAsync(200 * MiB, false, cancellation.Token);
        Assert.Equal(512 * MiB, controller.Native.LimitBytes);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registering);
        held.Dispose();
        await controller.SetPercentAsync(1);
        Assert.Equal(1, controller.State.Percent);
    }

    // 프레임마다 예산 이벤트를 화면에 전달하지 않고 감시 주기에 한 번만 통지합니다.
    [Fact]
    public async Task UsageNotificationsAreCoalescedUntilSampling()
    {
        using var controller = Create(() => Healthy());
        var changes = 0;
        controller.Changed += (_, _) => changes++;
        using var first = await controller.Managed.ReserveAsync(1, CancellationToken.None);
        using var second = await controller.Managed.ReserveAsync(1, CancellationToken.None);
        Assert.Equal(0, changes);
        controller.SampleMemoryPressure(); Assert.Equal(1, changes);
        controller.SampleMemoryPressure(); Assert.Equal(1, changes);
    }

    // 여유가 충분한 결정적 운영체제 상태를 만듭니다.
    private static VideoPreviewMemoryStatus Healthy() => new(Total, Total / 2, Total / 2);

    // 실제 예약을 부모에 청구하는 독립 예산 세트를 생성합니다.
    private static VideoPreviewMemoryController Create(Func<VideoPreviewMemoryStatus> provider)
    {
        var root = new VideoPreviewMemoryBudget(Total / 5);
        return new(root, new(512 * MiB, root), new(8 * MiB, root), provider, false);
    }
}
