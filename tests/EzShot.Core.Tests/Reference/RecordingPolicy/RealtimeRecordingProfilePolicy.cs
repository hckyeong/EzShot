// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RealtimeRecordingProfilePolicy
{
    // 사용 가능한 후보 중 고정 우선순위에 따른 옵션을 생성합니다.
    public static RealtimeRecordingEncodingOptions CreateOptions(
        ScreenRect sourceRect,
        int frameRate,
        RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders,
        bool useMediaFoundationHardwareEncoding)
    {
        ArgumentNullException.ThrowIfNull(supportedEncoders);
        var encoder = RecordingEncoderSelectionPolicy.GetCandidates()
            .Where(supportedEncoders.Contains).Cast<RealtimeRecordingEncoderKind?>().FirstOrDefault()
            ?? throw new InvalidOperationException("사용 가능한 H.264 인코더를 찾을 수 없습니다.");
        return CreateOptionsForEncoder(sourceRect, frameRate, profile, encoder);
    }

    // 지정한 인코더에 기존 프로필의 비트레이트와 품질 규칙을 적용합니다.
    public static RealtimeRecordingEncodingOptions CreateOptionsForEncoder(
        ScreenRect sourceRect, int frameRate, RecordingQualityProfile profile,
        RealtimeRecordingEncoderKind encoder)
    {
        if (!Enum.IsDefined(encoder))
            throw new ArgumentOutOfRangeException(nameof(encoder));
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "FPS는 0보다 커야 합니다.");
        }

        var rule = GetRule(profile);
        var pixelsPerSecond = (double)sourceRect.Width * sourceRect.Height * frameRate;
        var recommendedBitrate = Math.Round(
            pixelsPerSecond * rule.BitsPerPixelFrame,
            MidpointRounding.AwayFromZero);
        var bitrate = (int)Math.Clamp(
            recommendedBitrate,
            rule.MinimumBitrate,
            rule.MaximumBitrate);

        return new RealtimeRecordingEncodingOptions(
            frameRate,
            bitrate,
            UseHardwareEncoding: false,
            KeyFrameInterval: frameRate * 2,
            profile,
            encoder,
            rule.RateControlMode,
            rule.MaximumBitrate,
            rule.Quality);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static ProfileRule GetRule(RecordingQualityProfile profile)
    {
        return profile switch
        {
            RecordingQualityProfile.Game => new ProfileRule(
                BitsPerPixelFrame: 0.24d,
                MinimumBitrate: 8_000_000,
                MaximumBitrate: 120_000_000,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 82),
            RecordingQualityProfile.StorageSaver => new ProfileRule(
                BitsPerPixelFrame: 0.08d,
                MinimumBitrate: 3_000_000,
                MaximumBitrate: 20_000_000,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 65),
            RecordingQualityProfile.HighQuality => new ProfileRule(
                BitsPerPixelFrame: 0.32d,
                MinimumBitrate: 12_000_000,
                MaximumBitrate: 160_000_000,
                RealtimeRecordingRateControlMode.Quality,
                Quality: 90),
            _ => new ProfileRule(
                BitsPerPixelFrame: 0.14d,
                MinimumBitrate: 4_000_000,
                MaximumBitrate: 50_000_000,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                Quality: 75)
        };
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private sealed record ProfileRule(
        double BitsPerPixelFrame,
        int MinimumBitrate,
        int MaximumBitrate,
        RealtimeRecordingRateControlMode RateControlMode,
        int Quality);
}
