using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingProfilePolicyTests
{
    [Fact]
    // 표준 프로필도 고정 후보 순서에서 NVIDIA를 우선합니다.
    public void CreateOptions_Standard_Uses_Nvidia_With_PeakConstrainedVbr()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Standard,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(RecordingQualityProfile.Standard, options.Profile);
        Assert.Equal(RealtimeRecordingEncoderKind.NvidiaH264, options.EncoderKind);
        Assert.Equal(RealtimeRecordingRateControlMode.PeakConstrainedVbr, options.RateControlMode);
        Assert.InRange(options.VideoBitrateBitsPerSecond, 10_000_000, 30_000_000);
        Assert.Equal(50_000_000, options.MaxVideoBitrateBitsPerSecond);
        Assert.Equal(120, options.KeyFrameInterval);
    }

    [Fact]
    public void CreateOptions_Game_Prefers_Nvidia_When_Available_And_Raises_Bitrate()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264
        };

        var standard = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Standard,
            supported,
            useMediaFoundationHardwareEncoding: true);
        var game = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Game,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(RealtimeRecordingEncoderKind.NvidiaH264, game.EncoderKind);
        Assert.True(game.VideoBitrateBitsPerSecond > standard.VideoBitrateBitsPerSecond);
        Assert.Equal(120_000_000, game.MaxVideoBitrateBitsPerSecond);
    }

    [Fact]
    public void CreateOptions_StorageSaver_Lowers_Bitrate_Without_Changing_User_Fps()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 2560, 1440),
            60,
            RecordingQualityProfile.StorageSaver,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(60, options.FrameRate);
        Assert.Equal(20_000_000, options.MaxVideoBitrateBitsPerSecond);
        Assert.InRange(options.VideoBitrateBitsPerSecond, 3_000_000, 20_000_000);
    }

    [Fact]
    public void CreateOptions_Throws_When_No_Usable_H264_Encoder_Exists()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RealtimeRecordingProfilePolicy.CreateOptions(
                new ScreenRect(0, 0, 1280, 720),
                30,
                RecordingQualityProfile.Standard,
                new HashSet<RealtimeRecordingEncoderKind>(),
                useMediaFoundationHardwareEncoding: true));

        Assert.Contains("사용 가능한 H.264 인코더를 찾을 수 없습니다.", exception.Message);
    }

    [Theory]
    [InlineData(RecordingQualityProfile.Standard, 75)]
    [InlineData(RecordingQualityProfile.Game, 82)]
    [InlineData(RecordingQualityProfile.StorageSaver, 65)]
    [InlineData(RecordingQualityProfile.HighQuality, 90)]
    public void CreateOptions_Uses_Profile_Quality_Value(
        RecordingQualityProfile profile,
        int expectedQuality)
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingEncoderKind.AmdH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            profile,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(expectedQuality, options.Quality);
    }

    [Theory]
    [InlineData(
        RecordingQualityProfile.Standard,
        17_418_240,
        50_000_000,
        RealtimeRecordingRateControlMode.PeakConstrainedVbr,
        75,
        RealtimeRecordingEncoderKind.NvidiaH264)]
    [InlineData(
        RecordingQualityProfile.Game,
        29_859_840,
        120_000_000,
        RealtimeRecordingRateControlMode.PeakConstrainedVbr,
        82,
        RealtimeRecordingEncoderKind.NvidiaH264)]
    [InlineData(
        RecordingQualityProfile.StorageSaver,
        9_953_280,
        20_000_000,
        RealtimeRecordingRateControlMode.PeakConstrainedVbr,
        65,
        RealtimeRecordingEncoderKind.NvidiaH264)]
    [InlineData(
        RecordingQualityProfile.HighQuality,
        39_813_120,
        160_000_000,
        RealtimeRecordingRateControlMode.Quality,
        90,
        RealtimeRecordingEncoderKind.NvidiaH264)]
    // 모든 프로필의 기존 품질 값과 공통 후보 우선순위를 확인합니다.
    public void CreateOptions_Uses_Profile_Rule_For_1080p_60Fps(
        RecordingQualityProfile profile,
        int expectedBitrate,
        int expectedMaxBitrate,
        RealtimeRecordingRateControlMode expectedRateControlMode,
        int expectedQuality,
        RealtimeRecordingEncoderKind expectedEncoder)
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingEncoderKind.AmdH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            profile,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(expectedBitrate, options.VideoBitrateBitsPerSecond);
        Assert.Equal(expectedMaxBitrate, options.MaxVideoBitrateBitsPerSecond);
        Assert.Equal(expectedRateControlMode, options.RateControlMode);
        Assert.Equal(expectedQuality, options.Quality);
        Assert.Equal(expectedEncoder, options.EncoderKind);
    }

    [Fact]
    public void CreateOptions_Disables_MediaFoundation_Hardware_Flag_When_Not_Supported()
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264
        };

        var options = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 1920, 1080),
            60,
            RecordingQualityProfile.Standard,
            supported,
            useMediaFoundationHardwareEncoding: false);

        Assert.Equal(RealtimeRecordingEncoderKind.MediaFoundationH264, options.EncoderKind);
        Assert.False(options.UseHardwareEncoding);
    }

    [Theory]
    [InlineData(RecordingQualityProfile.Standard, 4_000_000, 50_000_000)]
    [InlineData(RecordingQualityProfile.Game, 8_000_000, 120_000_000)]
    [InlineData(RecordingQualityProfile.StorageSaver, 3_000_000, 20_000_000)]
    [InlineData(RecordingQualityProfile.HighQuality, 12_000_000, 160_000_000)]
    public void CreateOptions_Clamps_Bitrate_Per_Profile(
        RecordingQualityProfile profile,
        int expectedMinimumBitrate,
        int expectedMaximumBitrate)
    {
        var supported = new HashSet<RealtimeRecordingEncoderKind>
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingEncoderKind.NvidiaH264
        };

        var minimumOptions = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 320, 240),
            1,
            profile,
            supported,
            useMediaFoundationHardwareEncoding: true);
        var maximumOptions = RealtimeRecordingProfilePolicy.CreateOptions(
            new ScreenRect(0, 0, 7680, 4320),
            240,
            profile,
            supported,
            useMediaFoundationHardwareEncoding: true);

        Assert.Equal(expectedMinimumBitrate, minimumOptions.VideoBitrateBitsPerSecond);
        Assert.Equal(expectedMaximumBitrate, maximumOptions.VideoBitrateBitsPerSecond);
    }
}
