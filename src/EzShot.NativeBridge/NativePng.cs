using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativePng
{
    // 독립 알파 BGRA 한 장을 새 PNG 파일로 저장하고 운영체제 핸들이 닫힐 때까지 기다립니다.
    public static Task WriteAsync(string path, int width, int height, ReadOnlyMemory<byte> pixels, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path); path = Path.GetFullPath(path);
        if (width <= 0 || height <= 0 || (long)width * height > 67_108_864 || pixels.Length != (long)width * height * 4)
            throw new ArgumentException("PNG 픽셀 크기가 올바르지 않습니다.");
        return Task.Run(() => Write(path, width, height, pixels, token), token);
    }

    // 작업자가 반환하기 전까지 원본 픽셀과 취소 상태를 고정합니다.
    private static void Write(string path, int width, int height, ReadOnlyMemory<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible(); var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path) fixed (byte* input = pixels.Span)
            {
                int status = WriteNative(text, (nuint)path.Length, (uint)width, (uint)height, input, (nuint)pixels.Length,
                    &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation));
                if (status < 0) throw new COMException($"PNG 저장 실패 (0x{status:X8})", status);
                NativeBackend.Check(status, token);
            }
        }
        finally { cancellation.Free(); }
    }

    // 새 PNG 파일 저장 ABI에 경로와 고정 입력을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_png_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WriteNative(char* path, nuint pathLength, uint width, uint height, byte* pixels, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 기존 PNG 렌더 콜백의 크기를 검증하고 독립 알파 BGRA를 Rust 작업자로 읽습니다.
    public static byte[] Read(string path, int width, int height, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path); path = Path.GetFullPath(path);
        if (width <= 0 || height <= 0 || (long)width * height > 67_108_864) throw new ArgumentOutOfRangeException(nameof(width));
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        var pixels = new byte[checked(width * height * 4)]; var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path)
            fixed (byte* output = pixels)
            {
                var status = ReadNative(text, (nuint)path.Length, (uint)width, (uint)height, output, (nuint)pixels.Length,
                    &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation));
                if (status < 0) throw new COMException($"PNG 읽기 실패 (0x{status:X8})", status);
                NativeBackend.Check(status, token);
            }
            return pixels;
        }
        finally { cancellation.Free(); }
    }

    // 진행 중인 네이티브 호출에서만 관리 취소 상태를 확인합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // PNG 파일과 고정 출력 메모리를 디코딩 ABI에 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_png_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(char* path, nuint pathLength, uint width, uint height, byte* pixels, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}
