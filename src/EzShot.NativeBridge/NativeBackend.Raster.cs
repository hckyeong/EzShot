using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeBackend
{
    // PNG 호환 반올림으로 같은 메모리의 색 채널만 독립 알파로 변환합니다.
    public static void UnpremultiplyRaster(Span<byte> pixels, NativeRasterLayout layout, CancellationToken token = default)
    {
        EnsureCompatible();
        if (pixels.Length < layout.ByteLength() || layout.Alpha != NativePixelAlpha.Premultiplied)
            throw new ArgumentException("알파 변환 픽셀 버퍼의 형식 또는 크기가 잘못됐습니다.");
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (byte* data = pixels)
                Check(UnpremultiplyRasterNative(data, (nuint)pixels.Length, layout, &IsCancelled,
                    (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 배경을 미리 곱한 BGRA 색으로 채우되 행 패딩은 변경하지 않습니다.
    public static void ClearRaster(Span<byte> output, NativeRasterLayout layout, uint bgra, CancellationToken token = default)
    {
        EnsureCompatible();
        if (output.Length < layout.ByteLength() || layout.Alpha != NativePixelAlpha.Premultiplied)
            throw new ArgumentException("배경 픽셀 버퍼의 형식 또는 크기가 잘못됐습니다.");
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (byte* destination = output)
                Check(ClearRasterNative(destination, (nuint)output.Length, layout, bgra, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 원본과 출력의 겹침을 검사하고 클리핑·불투명도 합성을 복사 없이 Rust에 전달합니다.
    public static void OverlayRaster(ReadOnlySpan<byte> source, NativeRasterLayout sourceLayout, Span<byte> output,
        NativeRasterLayout outputLayout, int x, int y, byte opacity = 255, CancellationToken token = default)
    {
        EnsureCompatible();
        int inputLength = sourceLayout.ByteLength(), outputLength = outputLayout.ByteLength();
        if (source.Length < inputLength || output.Length < outputLength || sourceLayout.Alpha != NativePixelAlpha.Premultiplied
            || outputLayout.Alpha != NativePixelAlpha.Premultiplied || source[..inputLength].Overlaps(output[..outputLength]))
            throw new ArgumentException("합성 픽셀 버퍼의 범위 또는 형식이 잘못됐습니다.");
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (byte* input = source)
            fixed (byte* destination = output)
                Check(OverlayRasterNative(input, (nuint)source.Length, sourceLayout, destination, (nuint)output.Length,
                    outputLayout, x, y, opacity, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 배경 픽셀 채우기를 고정 ABI로 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_clear")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ClearRasterNative(byte* output, nuint capacity, NativeRasterLayout layout, uint bgra,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 빌린 픽셀 메모리 안에서만 실행하는 알파 변환 ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_unpremultiply")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int UnpremultiplyRasterNative(byte* pixels, nuint capacity, NativeRasterLayout layout,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 미리 곱한 알파 레이어 합성을 고정 ABI로 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_overlay")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OverlayRasterNative(byte* source, nuint sourceCapacity, NativeRasterLayout sourceLayout,
        byte* output, nuint outputCapacity, NativeRasterLayout outputLayout, int x, int y, uint opacity,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}
