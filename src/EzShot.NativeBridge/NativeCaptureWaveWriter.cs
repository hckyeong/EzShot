using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public sealed unsafe partial class NativeCaptureWaveWriter : IDisposable
{
    private readonly Handle handle;
    private bool finalized;
    public long DataBytesWritten { get; private set; }

    // 장치 원본 형식의 WAV를 만들며 기존 경로에 있는 파일은 덮어쓰지 않습니다.
    public NativeCaptureWaveWriter(string path, ReadOnlySpan<byte> format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        NativeBackend.EnsureCompatible();
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        fixed (char* file = path)
        fixed (byte* bytes = format)
        {
            Check(OpenNative(file, (nuint)path.Length, bytes, (nuint)format.Length, out nint pointer));
            try { handle = new Handle(pointer); }
            catch { CloseNative(pointer); throw; }
        }
    }

    // 고정된 입력 메모리를 네이티브 기록기가 사용한 뒤에만 반환합니다.
    public void Write(ReadOnlySpan<byte> bytes)
    {
        EnsureWritable();
        fixed (byte* data = bytes)
        {
            Check(WriteNative(handle, data, (nuint)bytes.Length, 0, out ulong count));
            DataBytesWritten = checked((long)count);
        }
    }

    // 긴 무음도 네이티브의 작은 버퍼로 기록합니다.
    public void WriteSilence(int byteCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(byteCount);
        EnsureWritable();
        Check(WriteNative(handle, null, (nuint)byteCount, 1, out ulong count));
        DataBytesWritten = checked((long)count);
    }

    // 기록한 크기를 헤더에 반영하고 이후 쓰기를 막습니다.
    public void FinalizeHeader()
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        if (finalized) return;
        Check(FinishNative(handle));
        finalized = true;
    }

    // 종료 오류를 호출자에게 알리면서 파일 소유권은 반드시 반환합니다.
    public void Dispose()
    {
        if (handle.IsClosed) return;
        try { FinalizeHeader(); }
        finally { handle.Dispose(); }
    }

    // 이미 종료되거나 확정한 파일에 대한 추가 기록을 거절합니다.
    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        if (finalized) throw new InvalidOperationException("WAV 헤더 확정 후에는 추가로 기록할 수 없습니다.");
    }

    // 파일 오류의 Windows 원인을 보존합니다.
    private static void Check(int status)
    {
        if (status < 0) throw new IOException($"녹음 WAV 처리 실패 (0x{status:X8})", new COMException(null, status));
        NativeBackend.Check(status);
    }

    private sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 하나의 파일 기록기를 소유합니다.
        internal Handle(nint pointer) : base(true) => SetHandle(pointer);
        // 명시적 종료 또는 최종 해제에서 네이티브 파일을 닫습니다.
        protected override bool ReleaseHandle() => CloseNative(handle) == 0;
    }

    // 원시 WAV 기록기 생성 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_wave_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(char* path, nuint length, byte* format, nuint formatLength, out nint wave);
    // SafeHandle 참조가 유지된 상태로 입력을 기록합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_wave_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WriteNative(Handle wave, byte* data, nuint length, uint silent, out ulong bytes);
    // 헤더 확정 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_wave_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(Handle wave);
    // 파일 소유권 해제 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_record_wave_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint wave);
}
