using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public sealed partial class NativeMemoryBudget
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInput
    {
        internal long Budget, Current, Total, FrameBytes, Required, Available, MaximumFrameBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CacheWindow
    {
        internal long Start, End, Capacity;
    }

    // 예산과 정수 프레임 좌표를 전달하고 Rust의 보호 구간을 값 형식으로 받습니다.
    public static (long Start, long End, long Capacity) CalculateCacheWindow(long budget, long current, long total,
        long frameBytes, long required, long available, long maximumFrameBytes)
    {
        NativeBackend.EnsureCompatible();
        var input = new WindowInput { Budget = budget, Current = current, Total = total, FrameBytes = frameBytes,
            Required = required, Available = available, MaximumFrameBytes = maximumFrameBytes };
        NativeBackend.Check(CacheWindowNative(in input, out var output));
        return (output.Start, output.End, output.Capacity);
    }

    // 보호 구간 계산을 포인터를 보관하지 않는 동기 호출로 실행합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_budget_cache_window")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CacheWindowNative(in WindowInput input, out CacheWindow output);
}
