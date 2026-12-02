using EzShot.Core.Capture;
using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public enum RecordingResolutionScale { Full, ThreeQuarter, Half }

public static class RecordingSaveQualityFactory
{
    // MP4 저장 설정을 Rust에서 계산하고 기존 품질 DTO로 반환합니다.
    public static Mp4Quality CreateMp4Quality(ScreenRect sourceRect, RecordingResolutionScale scale,
        int requestedFps, int sourceFrameRate, int videoBitrateBitsPerSecond, bool includeSystemAudio)
    {
        var value = NativeRecordingPolicy.SaveQuality(new() { Kind = 0, Width = sourceRect.Width, Height = sourceRect.Height,
            Scale = (int)scale, Fps = requestedFps, SourceFps = sourceFrameRate, Bitrate = videoBitrateBitsPerSecond });
        return new(value.Width, value.Height, value.Fps, value.Bitrate, value.AudioBitrate, includeSystemAudio);
    }

    // 기본 팔레트를 지정한 공개 GIF 생성자 호환성을 유지합니다.
    public static GifQuality CreateGifQuality(ScreenRect sourceRect, RecordingResolutionScale scale, int requestedFps, int sourceFrameRate) =>
        CreateGifQuality(sourceRect, scale, requestedFps, sourceFrameRate, GifQuality.DefaultPaletteColorCount);

    // GIF 저장 설정을 Rust에서 계산하고 기존 품질 DTO로 반환합니다.
    public static GifQuality CreateGifQuality(ScreenRect sourceRect, RecordingResolutionScale scale,
        int requestedFps, int sourceFrameRate, int paletteColorCount)
    {
        var value = NativeRecordingPolicy.SaveQuality(new() { Kind = 1, Width = sourceRect.Width, Height = sourceRect.Height,
            Scale = (int)scale, Fps = requestedFps, SourceFps = sourceFrameRate, Palette = paletteColorCount });
        return new(value.Width, value.Height, value.Fps, (GifPaletteQuality)value.PaletteQuality, value.Palette);
    }

    // 저장 FPS를 원본 FPS 한도에 맞추는 Rust 정책을 호출합니다.
    public static int ClampOutputFps(int requestedFps, int sourceFrameRate) =>
        (int)NativeRecordingPolicy.Scalar(0, requestedFps, sourceFrameRate);

    // 저장 비트레이트의 Rust 검증·제한 정책을 호출합니다.
    public static int ClampBitrate(int videoBitrateBitsPerSecond) =>
        (int)NativeRecordingPolicy.Scalar(1, videoBitrateBitsPerSecond);

    // 출력 크기와 FPS에 맞는 Rust 권장 비트레이트를 반환합니다.
    public static int RecommendBitrateBitsPerSecond(int width, int height, int fps) =>
        (int)NativeRecordingPolicy.Scalar(3, width, height, fps);

    // 공개 배율 열거형을 Rust가 검증한 실수 배율로 변환합니다.
    public static double ToScaleFactor(RecordingResolutionScale scale) => NativeRecordingPolicy.Scalar(2, (int)scale);
}
