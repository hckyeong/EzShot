using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeBackend
{
    // 고정된 입력·마스크·작업 평면을 Rust에 빌려주고 취소 수명을 동기 호출에 제한합니다.
    public static void VideoFilter(Span<byte> input, int width, int height, Span<byte> mask, int maskWidth, int maskHeight,
        int maskStride, int ox, int oy, bool mosaic, int blockWidth, int blockHeight, double sigmaX, double sigmaY,
        Span<float> scratch, CancellationToken token)
    {
        EnsureCompatible(); token.ThrowIfCancellationRequested();
        var handle = GCHandle.Alloc(token);
        try
        {
            fixed (byte* inputPtr = input)
            fixed (byte* maskPtr = mask)
            fixed (float* scratchPtr = scratch)
            {
                Check(VideoFilterNative(inputPtr, (nuint)input.Length, checked((uint)width), checked((uint)height),
                    maskPtr, (nuint)mask.Length, checked((uint)maskWidth), checked((uint)maskHeight), checked((uint)maskStride),
                    checked((uint)ox), checked((uint)oy), mosaic ? 0u : 1u, checked((uint)blockWidth), checked((uint)blockHeight),
                    sigmaX, sigmaY, scratchPtr, (nuint)scratch.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(handle)), token);
            }
        }
        finally { handle.Free(); }
    }

    // 프레임 복사나 JSON 변환 없이 필터 연산에 필요한 버퍼를 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_video_filter")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int VideoFilterNative(byte* input, nuint inputLength, uint width, uint height,
        byte* mask, nuint maskLength, uint maskWidth, uint maskHeight, uint maskStride, uint ox, uint oy,
        uint kind, uint blockWidth, uint blockHeight, double sigmaX, double sigmaY, float* scratch, nuint scratchLength,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}