using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public readonly record struct NativeScreenProgress(DateTimeOffset StartedAtUtc, ulong Frames, TimeSpan Duration);
public readonly record struct NativeScreenOutcome(int Status, uint Stage, ulong Frames, DateTimeOffset? StartedAtUtc, TimeSpan Duration);

public static unsafe partial class NativeScreenCapture
{
    private sealed record State(Action<NativeScreenProgress> Progress, CancellationToken Stop)
    {
        internal ExceptionDispatchInfo? Error;
    }

    // 전용 작업 스레드에서 캡처부터 파일 닫기까지 수행하고 실패 단계·기록 프레임 수를 보존합니다.
    public static NativeScreenOutcome Record(string path, int left, int top, uint width, uint height,
        NativeRecordingSettings encoding, bool cursor, Action<NativeScreenProgress> progress, CancellationToken stop)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(progress);
        stop.ThrowIfCancellationRequested();
        NativeBackend.EnsureCompatible();
        path = Path.GetFullPath(path);
        var state = new State(progress, stop);
        var context = GCHandle.Alloc(state);
        try
        {
            fixed (char* file = path)
            {
                var options = new Options(new(encoding), left, top, width, height, cursor ? 1u : 0u, 0);
                int status = RecordNative(options, file, (nuint)path.Length, &Progress, &Stopped,
                    (nuint)GCHandle.ToIntPtr(context), out Outcome result);
                state.Error?.Throw();
                return new(status, result.Stage, result.Frames,
                    result.Started == 0 ? null : DateTimeOffset.UnixEpoch.AddTicks(result.Started), TimeSpan.FromTicks(result.Duration));
            }
        }
        finally { context.Free(); }
    }

    // 콜백 예외를 네이티브 경계로 넘기지 않고 실제 시작 시각과 출력 상태를 전달합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Progress(long started, ulong frames, long duration, nuint context)
    {
        var state = (State)GCHandle.FromIntPtr((nint)context).Target!;
        try { state.Progress(new(DateTimeOffset.UnixEpoch.AddTicks(started), frames, TimeSpan.FromTicks(duration))); return 0; }
        catch (Exception error) { state.Error = ExceptionDispatchInfo.Capture(error); return 4; }
    }

    // UI 중지 요청을 확인하되 이미 입력된 프레임의 배출과 파일 확정은 취소하지 않습니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Stopped(nuint context) => ((State)GCHandle.FromIntPtr((nint)context).Target!).Stop.IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Options(NativeRecordingWriter.Settings Encoding, int Left, int Top, uint Width, uint Height, uint Cursor, uint Reserved);
    [StructLayout(LayoutKind.Sequential)]
    private struct Outcome { internal ulong Frames; internal long Started, Duration; internal uint Stage, Reserved; }

    // 경로와 콜백 상태는 녹화 호출이 종료될 때까지 고정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_screen_record")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RecordNative(Options options, char* file, nuint length,
        delegate* unmanaged[Cdecl]<long, ulong, long, nuint, int> progress,
        delegate* unmanaged[Cdecl]<nuint, int> stop, nuint context, out Outcome result);
}
