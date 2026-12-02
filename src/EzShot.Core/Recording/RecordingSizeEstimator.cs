using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public static class RecordingSizeEstimator
{
    // MP4 예상 용량을 Rust에서 계산하고 기존 바이트 단위로 반환합니다.
    public static long EstimateMp4Bytes(Mp4Quality quality, TimeSpan duration) =>
        NativeRecordingPolicy.EstimateMp4(quality.VideoBitrateBitsPerSecond, quality.AudioBitrateBitsPerSecond,
            quality.IncludeSystemAudio, duration.Ticks);

    // GIF 예상 용량 범위를 Rust에서 계산하고 공개 범위 형식으로 반환합니다.
    public static EstimatedByteRange EstimateGifBytesRange(GifQuality quality, TimeSpan duration)
    {
        var value = NativeRecordingPolicy.EstimateGif(quality.Width, quality.Height, quality.Fps,
            (int)quality.PaletteQuality, quality.PaletteColorCount, duration.Ticks);
        return new(value.Minimum, value.Maximum);
    }
}
