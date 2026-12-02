using EzShot.Core.Capture;
using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingBitratePolicy
{
    // 화면 크기와 FPS를 Rust의 기존 녹화 비트레이트 규칙에 전달합니다.
    public static int RecommendVideoBitrateBitsPerSecond(ScreenRect sourceRect, int frameRate) =>
        (int)NativeRecordingPolicy.Scalar(4, sourceRect.Width, sourceRect.Height, frameRate);
}
