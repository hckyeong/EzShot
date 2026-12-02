using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

// 효과 경계와 실제 프레임 표시 시각의 한 틱 반올림 차이를 공통으로 처리한다.
public static class VideoEffectTiming
{
    // 기존 한 틱 오차 허용과 경계 올림을 Rust 계산에 연결합니다.
    public static long GetBoundaryFrame(TimeSpan time, int numerator, int denominator)
    {
        return NativePreviewTime.Calculate(NativePreviewTimeKind.EffectBoundary, time.Ticks, numerator, denominator);
    }

    // 요청 시각의 십진수 반올림은 Rust와 공통으로 처리합니다.
    public static long GetSampleFrame(TimeSpan time, int numerator, int denominator)
    {
        return NativePreviewTime.Calculate(NativePreviewTimeKind.SampleFrame, time.Ticks, numerator, denominator);
    }

    // 편집 격자 시각을 Rust에서 계산하고 기존 TimeSpan 계약으로 반환합니다.
    public static TimeSpan Quantize(TimeSpan time, int numerator, int denominator)
    {
        return TimeSpan.FromTicks(NativePreviewTime.Calculate(NativePreviewTimeKind.QuantizedTicks, time.Ticks, numerator, denominator));
    }
}
