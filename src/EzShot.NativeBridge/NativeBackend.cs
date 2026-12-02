using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeRect
{
    public double X, Y, Width, Height;
    // ABI와 같은 순서로 좌표·크기를 전달합니다.
    public NativeRect(double x, double y, double width, double height) => (X, Y, Width, Height) = (x, y, width, height);
}

public static unsafe partial class NativeBackend
{
    private const string Library = "ezshot_native";
    private static readonly Lazy<bool> Compatible = new(() => AbiVersion() == 1
        ? true : throw new InvalidOperationException("Rust 백엔드 버전이 앱과 일치하지 않습니다."));

    // 네이티브 버전 검사를 최초 호출에서 한 번만 수행합니다.
    public static void EnsureCompatible() => _ = Compatible.Value;

    // 오류 코드를 기존 관리 예외·취소 규약으로 변환합니다.
    internal static void Check(int status, CancellationToken token = default)
    {
        switch (status)
        {
            case 0: return;
            case 1: throw new OperationCanceledException(token);
            case 2: throw new ArgumentException("Rust 백엔드에 전달한 데이터 범위가 유효하지 않습니다.");
            case 3: throw new OutOfMemoryException("Rust 백엔드 작업 메모리를 할당하지 못했습니다.");
            case 5: throw new ArgumentOutOfRangeException("bytes", "이미지 합성의 추가 메모리는 최대 512MiB까지 지원합니다.");
            default: throw new InvalidOperationException("Rust 백엔드에서 처리 오류가 발생했습니다.");
        }
    }

    // 동기 작업이 끝날 때까지 살아 있는 취소 토큰만 Rust의 행 경계에서 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 관리 또는 Skia 픽셀을 복사 없이 고정하여 Rust 채우기 연산에 전달합니다.
    public static long BucketFill(Span<byte> pixels, Span<byte> mask, int width, int height, int stride, int maskStride,
        int x, int y, uint bgra, int tolerance, bool contiguous, CancellationToken token)
    {
        EnsureCompatible();
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || stride < checked(width * 4) || maskStride < width
            || pixels.Length < checked(height * stride) || mask.Length < checked(height * maskStride)
            || x < 0 || x >= width || y < 0 || y >= height || tolerance is < 0 or > 255)
            throw new ArgumentException("채우기 입력의 크기 또는 좌표가 유효하지 않습니다.");
        var handle = GCHandle.Alloc(token);
        try
        {
            fixed (byte* pixelPtr = pixels)
            fixed (byte* maskPtr = mask)
            {
                ulong changed;
                Check(BucketFillNative(pixelPtr, (nuint)pixels.Length, maskPtr, (nuint)mask.Length,
                    (uint)width, (uint)height, (uint)stride, (uint)maskStride, (uint)x, (uint)y, bgra,
                    (uint)tolerance, contiguous ? 1u : 0u, &IsCancelled, (nuint)GCHandle.ToIntPtr(handle), &changed), token);
                return checked((long)changed);
            }
        }
        finally { handle.Free(); }
    }

    // 크기 조절은 값 형식만 전달하고 UI의 객체 식별자는 그대로 보존합니다.
    public static NativeRect Resize(NativeRect original, int handle, double dx, double dy, bool preserve, bool shift, bool centered)
    {
        EnsureCompatible();
        NativeRect result;
        Check(ResizeNative(original, handle, dx, dy, preserve ? 1u : 0u, shift ? 1u : 0u, centered ? 1u : 0u, &result));
        return result;
    }

    // DLL이 제공하는 ABI 버전을 읽습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint AbiVersion();

    // 채우기 작업의 크기·취소 함수·출력 개수를 C ABI로 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_bucket_fill")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int BucketFillNative(byte* pixels, nuint pixelLength, byte* mask, nuint maskLength,
        uint width, uint height, uint stride, uint maskStride, uint x, uint y, uint bgra, uint tolerance, uint contiguous,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, ulong* changed);

    // 영상 배치의 크기 조절 결과를 C ABI로 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_resize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ResizeNative(NativeRect original, int handle, double dx, double dy,
        uint preserve, uint shift, uint centered, NativeRect* output);
}