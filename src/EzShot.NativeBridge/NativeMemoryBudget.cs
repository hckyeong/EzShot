using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeMemoryBudgetSnapshot
{
    public readonly long LimitBytes, UsedBytes, PeakBytes, OptionalReserveBytes;
    private readonly uint _optionalPaused, _reserved;
    public bool OptionalAllocationsPaused => _optionalPaused != 0;
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeMemoryReclaimCandidate
{
    public readonly long Id, Sequence;
    private readonly uint _protected, _reserved;

    // 관리 콜백의 식별자와 순서만 전달하고 픽셀이나 콜백 참조는 전달하지 않습니다.
    public NativeMemoryReclaimCandidate(long id, long sequence, bool isProtected)
        => (Id, Sequence, _protected, _reserved) = (id, sequence, isProtected ? 1u : 0u, 0u);
}

public sealed partial class NativeMemoryBudget : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";

    // 생성 중 부모 핸들을 고정하고 이후 수명은 Rust의 공유 소유권에 맡깁니다.
    public NativeMemoryBudget(long limitBytes, NativeMemoryBudget? parent = null) : base(true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limitBytes);
        NativeBackend.EnsureCompatible();
        var pinned = false;
        try
        {
            parent?.DangerousAddRef(ref pinned);
            NativeBackend.Check(CreateNative(limitBytes, parent?.DangerousGetHandle() ?? 0, out var pointer));
            SetHandle(pointer);
        }
        finally { if (pinned) parent!.DangerousRelease(); }
    }

    // 이 핸들의 예산 참조만 반환하며 진행 중 예약은 독립적으로 살아 있습니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;

    // 같은 시점의 예산 수치를 구조체 한 번으로 받습니다.
    public NativeMemoryBudgetSnapshot Snapshot()
    {
        NativeBackend.Check(SnapshotNative(this, out var snapshot));
        return snapshot;
    }

    // 상한 변경은 기존 예약을 회수하지 않고 다음 예약부터 적용합니다.
    public void SetLimit(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        NativeBackend.Check(UpdateNative(this, 0, bytes));
    }

    // 선택적 작업이 사용하지 못하는 필수 공급 공간을 지정합니다.
    public void SetOptionalReserve(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        NativeBackend.Check(UpdateNative(this, 1, bytes));
    }

    // 메모리 압박 중 선행 렌더의 추가 예약을 일시 중지합니다.
    public void SetOptionalPaused(bool paused) => NativeBackend.Check(UpdateNative(this, 2, paused ? 1 : 0));

    // 성공한 회수자만 기록하여 같은 순번의 창 사이에 기회를 순환합니다.
    public void MarkReclaimed(long id) => NativeBackend.Check(UpdateNative(this, 3, id));

    // 실제 메모리 할당 전에 부모와 자식의 공간을 함께 예약합니다.
    public IDisposable? TryReserve(long bytes, long minimumFreeBytes = 0)
    {
        if (bytes <= 0 || minimumFreeBytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        var reservation = new NativeReservation();
        try
        {
            NativeBackend.Check(ReserveNative(this, bytes, minimumFreeBytes, out var pointer));
            reservation.Initialize(pointer);
            if (pointer != 0) return reservation;
            reservation.Dispose();
            return null;
        }
        catch { reservation.Dispose(); throw; }
    }

    // 모든 창에서 비교 가능한 사용 순번을 Rust 원자 카운터에서 받습니다.
    public static long NextUseSequence()
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(SequenceNative(out var sequence));
        return sequence;
    }

    // 후보 배열을 복사하지 않고 전달해 회수할 후보의 배열 위치를 받습니다.
    public unsafe int ChooseReclaimer(ReadOnlySpan<NativeMemoryReclaimCandidate> candidates, bool includeProtected)
    {
        fixed (NativeMemoryReclaimCandidate* pointer = candidates)
        {
            NativeBackend.Check(ChooseNative(this, pointer, (nuint)candidates.Length, includeProtected ? 1u : 0u, out var index));
            return checked((int)index);
        }
    }

    private sealed class NativeReservation : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 네이티브 예약 전에 관리 소유 객체를 준비해 반환 핸들 누락을 막습니다.
        internal NativeReservation() : base(true) { }
        // 생성된 예약 포인터를 중복 해제가 불가능한 SafeHandle에 연결합니다.
        internal void Initialize(nint pointer) => SetHandle(pointer);
        // 예약 반환은 같은 핸들에 대해 단 한 번만 실행합니다.
        protected override bool ReleaseHandle() => ReleaseNative(handle) == 0;
    }

    // 부모 예산과 새 상한으로 네이티브 소유 핸들을 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(long limit, nint parent, out nint output);
    // 예산 소유 핸들을 해제합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 호출 중 예산 수명을 고정한 채 집계 수치를 조회합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_snapshot")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SnapshotNative(NativeMemoryBudget handle, out NativeMemoryBudgetSnapshot output);
    // 예산 정책의 한 항목을 변경합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_update")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int UpdateNative(NativeMemoryBudget handle, uint kind, long value);
    // 계층 전체의 예약 결과를 독립 핸들로 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_reserve")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReserveNative(NativeMemoryBudget handle, long bytes, long minimumFree, out nint output);
    // 예약량과 공유 예산 참조를 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReleaseNative(nint reservation);
    // 전역 실제 사용 순번을 증가시킵니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_next_sequence")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SequenceNative(out long sequence);
    // 후보 우선순위 계산을 네이티브 예산으로 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_choose")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int ChooseNative(NativeMemoryBudget handle, NativeMemoryReclaimCandidate* candidates,
        nuint count, uint includeProtected, out long index);
}
