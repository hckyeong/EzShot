using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeLoopbackCapture
{
    private sealed record State(Action<DateTimeOffset> Started, CancellationToken Stop)
    {
        internal ExceptionDispatchInfo? Error;
    }

    // 전용 작업 스레드에서 장치 열기부터 중지·파일 닫기까지 Rust 녹음기를 실행합니다.
    public static long Record(string path, Action<DateTimeOffset> started, CancellationToken stop)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(started);
        stop.ThrowIfCancellationRequested();
        NativeBackend.EnsureCompatible();
        path = Path.GetFullPath(path);
        var state = new State(started, stop);
        var context = GCHandle.Alloc(state);
        try
        {
            fixed (char* file = path)
            {
                var status = RecordNative(file, (nuint)path.Length, &Started, &Stopped,
                    (nuint)GCHandle.ToIntPtr(context), out ulong bytes);
                state.Error?.Throw();
                if (status < 0)
                    throw new IOException($"시스템 오디오 녹음 실패 (0x{status:X8})", new COMException(null, status));
                NativeBackend.Check(status, stop);
                return checked((long)bytes);
            }
        }
        finally { context.Free(); }
    }

    // 실제 오디오 시작 시각을 전달하며 관리 예외가 네이티브 경계를 넘지 않게 합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Started(long unixTicks, nuint context)
    {
        var state = (State)GCHandle.FromIntPtr((nint)context).Target!;
        try { state.Started(DateTimeOffset.UnixEpoch.AddTicks(unixTicks)); return 0; }
        catch (Exception error) { state.Error = ExceptionDispatchInfo.Capture(error); return 4; }
    }

    // 중지 요청은 캡처 패킷 사이에서 확인하며 이후 WAV 확정은 끝까지 수행합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Stopped(nuint context) =>
        ((State)GCHandle.FromIntPtr((nint)context).Target!).Stop.IsCancellationRequested ? 1 : 0;

    // 동기 호출이 반환되기 전까지 경로와 콜백 상태의 수명을 유지합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_loopback_record")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RecordNative(char* path, nuint length,
        delegate* unmanaged[Cdecl]<long, nuint, int> started,
        delegate* unmanaged[Cdecl]<nuint, int> stop, nuint context, out ulong bytes);
}
