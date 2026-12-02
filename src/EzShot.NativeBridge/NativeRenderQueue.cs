using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeRenderRequest
{
    private readonly ulong _id;
    private readonly long _frame;
    private readonly uint _optional, _current;
    // 호스트의 완료 작업 자체를 넘기지 않고 우선순위에 필요한 상태만 전달합니다.
    public NativeRenderRequest(ulong id, long frame, bool optional, bool current)
        => (_id, _frame, _optional, _current) = (id, frame, optional ? 1u : 0u, current ? 1u : 0u);
}

// 실제 작업과 완료 신호는 호스트가 보관하고 대기 순서와 노드 수명은 Rust가 관리합니다.
public sealed unsafe partial class NativeRenderQueue : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    // 정해진 최대 예약 수를 넘지 않는 대기열을 생성합니다.
    public NativeRenderQueue(int maximum) : base(true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(CreateNative(checked((uint)maximum), out var pointer));
        SetHandle(pointer);
    }
    // 작업자 종료 뒤 대기열 저장소를 한 번 해제합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    // 같은 작업의 이전 순서를 교체해 중복 대기 노드 생성을 방지합니다.
    public void Update(NativeRenderRequest request, long focus) => NativeBackend.Check(UpdateNative(this, in request, focus));
    // 탐색·취소 후 유효한 작업만 전달하고 새로운 순서를 구성합니다.
    public void Rebuild(ReadOnlySpan<NativeRenderRequest> requests, long focus)
    {
        fixed (NativeRenderRequest* pointer = requests)
            NativeBackend.Check(RebuildNative(this, pointer, (nuint)requests.Length, focus));
    }
    // 실행할 작업 식별자를 반환하며 빈 대기열은 0입니다.
    public ulong Take() { NativeBackend.Check(TakeNative(this, out var id)); return id; }
    // 취소·완료된 작업의 대기 노드를 즉시 제거합니다.
    public void Remove(ulong id) => NativeBackend.Check(RemoveNative(this, id));

    // Rust가 고른 가장 먼 선택 예약을 분리하고 완료 객체를 정리할 식별자를 받습니다.
    public ulong TakeFarthestOptional(long focus)
    {
        NativeBackend.Check(MakeRoomNative(this, focus, out var id));
        return id;
    }

    // 고정 크기 호출자 버퍼에 선택 예약 식별자만 받아 새 객체 할당을 피합니다.
    public int RemoveOptional(Span<ulong> ids)
    {
        fixed (ulong* pointer = ids)
        {
            NativeBackend.Check(RemoveOptionalNative(this, pointer, (nuint)ids.Length, out var written));
            return checked((int)written);
        }
    }

    // 실행 중인 작업까지 포함한 같은 프레임의 기존 요청을 조회합니다.
    public ulong FindPending(long frame)
    {
        NativeBackend.Check(PendingNative(this, frame, 0, out var id));
        return id;
    }

    // 같은 프레임은 공유하며 새 요청만 독립 식별자를 할당합니다.
    public ulong Reserve(long frame)
    {
        NativeBackend.Check(PendingNative(this, frame, 1, out var id));
        return id;
    }

    // 완료된 식별자의 등록과 대기 노드를 함께 제거합니다.
    public void Release(ulong id) => NativeBackend.Check(ReleaseNative(this, id));

    // 고정 상한을 가진 네이티브 대기열을 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(uint maximum, out nint output);
    // 대기열 최종 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 기존 노드를 교체하며 우선순위를 갱신합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_update")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int UpdateNative(NativeRenderQueue handle, in NativeRenderRequest request, long focus);
    // 호출 동안 고정된 요청 배열을 재구성 입력으로 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_rebuild")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RebuildNative(NativeRenderQueue handle, NativeRenderRequest* requests, nuint count, long focus);
    // 첫 작업을 선택하고 해당 노드를 제거합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_take")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TakeNative(NativeRenderQueue handle, out ulong id);
    // 식별자에 대응하는 살아 있는 노드를 제거합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_remove")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RemoveNative(NativeRenderQueue handle, ulong id);

    // 필수 요청의 자리를 만들 때 제거할 선택 작업을 결정합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_make_room")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MakeRoomNative(NativeRenderQueue handle, long focus, out ulong id);
    // 실행 중 작업과 필수 요청을 제외한 선택 예약을 분리합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_remove_optional")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RemoveOptionalNative(NativeRenderQueue handle, ulong* ids, nuint capacity, out nuint written);

    // 프레임 번호로 진행 중 요청을 조회하거나 등록합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_pending")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PendingNative(NativeRenderQueue handle, long frame, uint reserve, out ulong id);
    // 네이티브 요청 등록의 최종 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_render_queue_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReleaseNative(NativeRenderQueue handle, ulong id);
}
