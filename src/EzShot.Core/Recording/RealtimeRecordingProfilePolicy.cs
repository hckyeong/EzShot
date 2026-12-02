using EzShot.Core.Capture;
using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingProfilePolicy
{
    // 사용 가능한 인코더 집합을 Rust에 전달하여 후보와 녹화 옵션을 함께 받습니다.
    public static RealtimeRecordingEncodingOptions CreateOptions(
        ScreenRect sourceRect, int frameRate, RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders, bool useMediaFoundationHardwareEncoding)
    {
        ArgumentNullException.ThrowIfNull(supportedEncoders);
        uint supported = 0;
        foreach (var encoder in Enum.GetValues<RealtimeRecordingEncoderKind>())
            if (supportedEncoders.Contains(encoder)) supported |= 1u << (int)encoder;
        var value = NativeRecordingPolicy.Profile(sourceRect.Width, sourceRect.Height, frameRate, (int)profile, 0, supported, choose: true);
        return ToOptions(value, frameRate, profile);
    }

    // 지정한 인코더에 Rust의 기존 프로필 품질 규칙을 적용합니다.
    public static RealtimeRecordingEncodingOptions CreateOptionsForEncoder(
        ScreenRect sourceRect, int frameRate, RecordingQualityProfile profile, RealtimeRecordingEncoderKind encoder) =>
        ToOptions(NativeRecordingPolicy.Profile(sourceRect.Width, sourceRect.Height, frameRate, (int)profile, (int)encoder), frameRate, profile);

    // 계산 결과를 기존 공개 녹화 옵션 형식으로 변환합니다.
    private static RealtimeRecordingEncodingOptions ToOptions(NativeRecordingProfile value, int frameRate, RecordingQualityProfile profile) =>
        new(frameRate, value.Bitrate, false, value.KeyFrames, profile, (RealtimeRecordingEncoderKind)value.Encoder,
            (RealtimeRecordingRateControlMode)value.RateControl, value.MaxBitrate, value.Quality);
}
