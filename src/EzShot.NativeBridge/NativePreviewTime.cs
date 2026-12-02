using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public enum NativePreviewTimeKind : uint { SampleFrame, PresentationTicks, EffectBoundary, QuantizedTicks }

// 기존 십진수 반올림·범위 계약을 유지하는 Rust 시간 계산과 연결합니다.
public static partial class NativePreviewTime
{
    // 데이터 검증과 예외 변환만 수행하고 실제 시간 계산은 Rust에 맡깁니다.
    public static long Calculate(NativePreviewTimeKind kind, long value, int numerator, int denominator)
    {
        if (numerator <= 0 || denominator <= 0) throw new ArgumentOutOfRangeException(nameof(numerator), "프레임률은 양수여야 합니다.");
        NativeBackend.EnsureCompatible();
        var status = CalculateNative(kind, value, numerator, denominator, out var result);
        if (status == 6) throw new OverflowException("프레임 시각이 표현 가능한 범위를 벗어납니다.");
        NativeBackend.Check(status);
        return result;
    }

    // 시간과 프레임 번호는 정수로 전달하며 호출마다 임시 문자열을 만들지 않습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_preview_time")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CalculateNative(NativePreviewTimeKind kind, long value, int numerator, int denominator, out long result);
}
