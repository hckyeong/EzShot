using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public readonly record struct NativeRecordingSettings(uint Width, uint Height, uint FrameRate,
    uint Bitrate, uint MaximumBitrate, uint Quality, uint KeyFrameInterval, uint EncoderKind, uint RateControlMode);

public sealed unsafe partial class NativeRecordingWriter : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly int frameBytes;

    // 준비된 녹음기의 소유권과 고정 입력 크기를 보관합니다.
    private NativeRecordingWriter(nint pointer, int bytes) : base(true) { SetHandle(pointer); frameBytes = bytes; }

    // 제조사 등록 여부만 조회하며 실제 인코딩 성공 여부는 별도 저장 검사로 확인합니다.
    public static Task<uint> GetAvailableEncodersAsync(CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        Check(EncodersNative(out uint mask), token);
        token.ThrowIfCancellationRequested();
        return mask;
    }, token);

    // 전체 길이를 미리 알 필요 없이 인코더를 준비하며 기존 출력은 보존합니다.
    public static Task<NativeRecordingWriter> OpenAsync(string path, NativeRecordingSettings settings, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        return Task.Run(() => Open(path, settings, token), token);
    }

    // 프레임을 전달하고 실제 MKV에 기록된 프레임 수를 반환합니다.
    public Task<ulong> WriteFrameAsync(ReadOnlyMemory<byte> pixels, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (pixels.Length != frameBytes) throw new ArgumentException("녹화 프레임 크기가 설정과 다릅니다.", nameof(pixels));
        return Task.Run(() => Write(pixels, token), token);
    }

    // 지연된 프레임을 배출하고 인덱스와 파일 닫기까지 완료합니다.
    public Task<ulong> FinishAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        return Task.Run(() => Finish(token), token);
    }

    // 마지막 호출이 끝난 뒤 인코더 작업 스레드와 파일을 회수합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 설정과 경로를 복사하는 동안만 관리 메모리를 고정합니다.
    private static NativeRecordingWriter Open(string path, NativeRecordingSettings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        int bytes = checked((int)((ulong)settings.Width * settings.Height * 4));
        var state = GCHandle.Alloc(token);
        try
        {
            fixed (char* file = path)
            {
                Check(OpenNative(new Settings(settings), file, (nuint)path.Length, &Cancelled, (nuint)GCHandle.ToIntPtr(state), out nint pointer), token);
                try { return new NativeRecordingWriter(pointer, bytes); }
                catch { CloseNative(pointer); throw; }
            }
        }
        finally { state.Free(); }
    }

    // 취소 시에도 인코더가 입력 버퍼 사용을 끝낼 때까지 고정을 유지합니다.
    private ulong Write(ReadOnlyMemory<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var state = GCHandle.Alloc(token);
        try
        {
            fixed (byte* data = pixels.Span)
            {
                Check(WriteNative(this, data, (nuint)pixels.Length, &Cancelled, (nuint)GCHandle.ToIntPtr(state), out ulong frames), token);
                return frames;
            }
        }
        finally { state.Free(); }
    }

    // 완료 응답 이후 출력 파일의 이동·읽기가 가능하도록 기다립니다.
    private ulong Finish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var state = GCHandle.Alloc(token);
        try
        {
            Check(FinishNative(this, &Cancelled, (nuint)GCHandle.ToIntPtr(state), out ulong frames), token);
            return frames;
        }
        finally { state.Free(); }
    }

    // 제조사 인코더의 원래 오류 번호를 유지합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new COMException($"녹화 인코더 처리 실패 (0x{status:X8})", status);
        NativeBackend.Check(status, token);
    }

    // 네이티브 작업이 진행 중인 동안에만 취소 상태를 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Cancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Settings
    {
        private readonly uint width, height, fps, bitrate, maximum, quality, gop, kind, mode, reserved;
        // C ABI와 같은 순서로 고정 크기의 녹화 옵션을 전달합니다.
        internal Settings(NativeRecordingSettings value) => (width, height, fps, bitrate, maximum, quality, gop, kind, mode, reserved) =
            (value.Width, value.Height, value.FrameRate, value.Bitrate, value.MaximumBitrate, value.Quality, value.KeyFrameInterval, value.EncoderKind, value.RateControlMode, 0);
    }

    // 인코더 목록 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_encoders")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EncodersNative(out uint mask);
    // 녹음기 생성 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(Settings settings, char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nint writer);
    // 고정 프레임 전달 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WriteNative(NativeRecordingWriter writer, byte* data, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out ulong frames);
    // 완료·파일 닫기 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(NativeRecordingWriter writer, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out ulong frames);
    // 녹음기 소유권 해제 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint writer);
}
