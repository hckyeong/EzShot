using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingProfilePolicy
{
    public static RealtimeRecordingEncodingOptions CreateOptions(
        ScreenRect sourceRect,
        int frameRate,
        RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders,
        bool useMediaFoundationHardwareEncoding)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "FPS는 0보다 커야 합니다.");
        }

        ArgumentNullException.ThrowIfNull(supportedEncoders);

        var encoder = SelectEncoder(profile, supportedEncoders);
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
            UseHardwareEncoding: encoder == RealtimeRecordingEncoderKind.MediaFoundationH264
                && useMediaFoundationHardwareEncoding,
            KeyFrameInterval: frameRate * 2,
            profile,
            encoder,
            rule.RateControlMode,
            rule.MaximumBitrate,
            rule.Quality);
    }

    private static RealtimeRecordingEncoderKind SelectEncoder(
        RecordingQualityProfile profile,
        IReadOnlySet<RealtimeRecordingEncoderKind> supportedEncoders)
    {
        var order = profile switch
        {
            RecordingQualityProfile.Game => new[]
            {
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264,
                RealtimeRecordingEncoderKind.MediaFoundationH264
            },
            RecordingQualityProfile.HighQuality => new[]
            {
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264,
                RealtimeRecordingEncoderKind.MediaFoundationH264
            },
            RecordingQualityProfile.StorageSaver => new[]
            {
                RealtimeRecordingEncoderKind.MediaFoundationH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.AmdH264
            },
            _ => new[]
            {
                RealtimeRecordingEncoderKind.MediaFoundationH264,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingEncoderKind.IntelQuickSyncH264,
                RealtimeRecordingEncoderKind.AmdH264
            }
        };

        foreach (var encoder in order)
        {
            if (supportedEncoders.Contains(encoder))
            {
                return encoder;
            }
        }

        throw new InvalidOperationException("사용 가능한 H.264 인코더를 찾을 수 없습니다.");
    }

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

    private sealed record ProfileRule(
        double BitsPerPixelFrame,
        int MinimumBitrate,
        int MaximumBitrate,
        RealtimeRecordingRateControlMode RateControlMode,
        int Quality);
}
