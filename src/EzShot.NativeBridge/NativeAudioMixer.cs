using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeAudioMixer
{
    // 작은 누산 블록에 소리를 합산하며 취소·실패한 블록은 호출자가 폐기해야 합니다.
    public static void Add(ReadOnlySpan<float> input, Span<float> accumulator, CancellationToken token = default)
    {
        if (input.Length != accumulator.Length) throw new ArgumentException("합산할 표본 수가 다릅니다.");
        token.ThrowIfCancellationRequested();
        NativeBackend.EnsureCompatible();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (float* source = input)
            fixed (float* target = accumulator)
                NativeBackend.Check(AddNative(source, target, (nuint)input.Length, &IsCancelled,
                    (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 합산 블록 사이에 관리 취소 상태를 전달합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) =>
        ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 입력·누산 버퍼를 호출 동안 고정하고 연산은 Rust에 위임합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_audio_mix_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AddNative(float* input, float* output, nuint count,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}
