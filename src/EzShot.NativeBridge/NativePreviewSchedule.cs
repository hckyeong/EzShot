using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public enum NativePreviewScheduleCommand : uint
{
    Read, Focus, Pause, ReleasePause, ReleaseInitialPause, BeginSchedule, NextRange, AcceptMissing,
    Rewind, RequiredRequest, RefreshBudget, ShouldHoldOptional, AllowNearReclaim, Finish, ProtectPlayback, Close
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativePreviewEnvironment
{
    private readonly long _limit, _used, _reserve;
    private readonly uint _paused, _capacity, _observedPause, _reserved;
    // 같은 시점의 예산 값과 호스트가 관찰한 압박 신호만 전달합니다.
    public NativePreviewEnvironment(NativeMemoryBudgetSnapshot budget, bool capacity, bool observedPause)
        => (_limit, _used, _reserve, _paused, _capacity, _observedPause, _reserved) =
            (budget.LimitBytes, budget.UsedBytes, budget.OptionalReserveBytes,
             budget.OptionalAllocationsPaused ? 1u : 0u, capacity ? 1u : 0u, observedPause ? 1u : 0u, 0);
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativePreviewScheduleSnapshot
{
    public readonly long Focus, Cursor, WindowStart, WindowEnd;
    private readonly uint _flags, _reserved;
    public bool FocusInitialized => (_flags & 1) != 0;
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativePreviewScheduleResult
{
    public readonly NativePreviewScheduleSnapshot State;
    public readonly long Start, End, Frame;
    private readonly uint _flags, _reserved;
    public bool FocusChanged => (_flags & 1) != 0;
    public bool RemoveOptional => (_flags & 2) != 0;
    public bool CanSchedule => (_flags & 4) != 0;
    public bool NeedsRange => (_flags & 8) != 0;
    public bool HasFrame => (_flags & 16) != 0;
    public bool Decision => (_flags & 32) != 0;
}

// 사용자 포커스·누적 탐색·보류·예산 재개 정책을 소유하는 Rust 상태와 연결합니다.
public sealed partial class NativePreviewSchedule : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    // 불변 렌더 분량과 프레임 크기를 검증하고 작업자 수명의 상태를 생성합니다.
    public NativePreviewSchedule(long total, long frameBytes, int maximum, bool paused) : base(true)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(CreateNative(total, frameBytes, checked((uint)maximum), paused ? 1u : 0u, out var pointer));
        SetHandle(pointer);
    }
    // 마지막 작업자 호출이 끝난 상태 메모리를 해제합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    // 정책을 중복 계산하지 않고 작은 값과 조회 결과를 연결합니다.
    public NativePreviewScheduleResult Execute(NativePreviewScheduleCommand command, long argument = 0,
        uint flags = 0, NativePreviewEnvironment environment = default)
    {
        NativeBackend.Check(ExecuteNative(this, command, argument, flags, in environment, out var result));
        return result;
    }
    // 생성 시 보류를 포함한 상태 핸들을 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_schedule_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(long total, long bytes, uint maximum, uint paused, out nint output);
    // 더 이상 호출하지 않는 상태의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_schedule_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 네이티브 잠금 안에는 호스트 콜백을 전달하지 않습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_schedule_execute")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ExecuteNative(NativePreviewSchedule handle, NativePreviewScheduleCommand command, long argument,
        uint flags, in NativePreviewEnvironment environment, out NativePreviewScheduleResult output);
}
