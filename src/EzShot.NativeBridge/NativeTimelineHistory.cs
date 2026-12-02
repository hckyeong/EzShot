using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineView
{
    private readonly long _playhead;
    private readonly double _pixels, _zoom, _x, _y;
    // 편집 이력에서 분리한 보기 상태를 전달합니다.
    public NativeTimelineView(long playhead, double pixels, double zoom, double x, double y) =>
        (_playhead, _pixels, _zoom, _x, _y) = (playhead, pixels, zoom, x, y);
}

public sealed unsafe partial class NativeTimelineHistory : SafeHandleZeroOrMinusOneIsInvalid
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { internal long Id; internal uint Undo, Redo; }
    private Info _info;
    public long CurrentId => _info.Id;
    public bool CanUndo => _info.Undo != 0;
    public bool CanRedo => _info.Redo != 0;
    // 기존 공개 예외와 내부 전달 형식 오류를 구분합니다.
    private static void Check(int status)
    {
        if (status == 40) throw new InvalidDataException("영상 편집 상태의 내부 전달 형식이 유효하지 않습니다.");
        NativeTimelineTime.Check(status);
    }
    // 초기 편집 상태를 네이티브 소유 이력에 보관합니다.
    public NativeTimelineHistory(ReadOnlySpan<byte> data) : base(true)
    {
        NativeBackend.EnsureCompatible();
        fixed (byte* input = data) { Check(CreateNative(input, (nuint)data.Length, out var pointer, out _info)); SetHandle(pointer); }
    }
    // 변화가 있는 편집만 기록하며 실패하면 기존 이력을 보존합니다.
    public bool Commit(ReadOnlySpan<byte> data)
    {
        fixed (byte* input = data) { Check(CommitNative(this, input, (nuint)data.Length, out var info, out var changed)); _info = info; return changed != 0; }
    }
    // 현재 보기만 갱신하고 실행 취소 상태를 만들지 않습니다.
    public void SetView(NativeTimelineView view) => Check(ViewNative(this, view));
    // 실행 취소·다시 실행의 상태 전이를 네이티브에 전달합니다.
    public bool Step(bool redo)
    {
        Check(StepNative(this, redo ? 1u : 0u, out var info, out var changed)); _info = info; return changed != 0;
    }
    // 현재와 양쪽 이력에서 삭제 원본을 정리하고 현재 변경 여부도 반환합니다.
    public uint Forget(ReadOnlySpan<Guid> ids)
    {
        fixed (Guid* input = ids) { Check(ForgetNative(this, input, (nuint)ids.Length, out var info, out var changed)); _info = info; return changed; }
    }
    private sealed class Bytes : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal readonly int Length;
        // 결과 소유권을 즉시 받고 길이 변환 실패 시에도 반환합니다.
        internal Bytes(NativeTimelineHistory history, uint kind) : base(true)
        {
            Check(ReadNative(history, kind, out var pointer, out var length)); SetHandle(pointer);
            try { Length = checked((int)length); } catch { Dispose(); throw; }
        }
        // 임시 결과 배열을 해제합니다.
        protected override bool ReleaseHandle() => BytesDestroyNative(handle) == 0;
    }
    // 현재 스냅샷이나 식별자 배열만 독립 관리 메모리로 읽습니다.
    public byte[] Read(uint kind = 0)
    {
        using var bytes = new Bytes(this, kind);
        var result = new byte[bytes.Length];
        fixed (byte* output = result) Check(CopyNative(bytes, output, (nuint)result.Length));
        return result;
    }
    // 현재·과거·다시 실행의 공유 상태를 한 번에 해제합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    // 초기 상태와 핸들을 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(byte* data, nuint length, out nint handle, out Info info);
    // 편집 확정 요청을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_commit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CommitNative(NativeTimelineHistory handle, byte* data, nuint length, out Info info, out uint changed);
    // 보기 상태를 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_view")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ViewNative(NativeTimelineHistory handle, NativeTimelineView view);
    // 이력 복원 요청을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_step")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int StepNative(NativeTimelineHistory handle, uint redo, out Info info, out uint changed);
    // 삭제 원본 목록을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_forget")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ForgetNative(NativeTimelineHistory handle, Guid* ids, nuint count, out Info info, out uint changed);
    // 독립 읽기 결과를 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(NativeTimelineHistory handle, uint kind, out nint bytes, out nuint length);
    // 결과 바이트를 복사합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_bytes_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CopyNative(Bytes bytes, byte* output, nuint length);
    // 결과 바이트를 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_bytes_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int BytesDestroyNative(nint bytes);
    // 전체 이력을 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_history_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
}
