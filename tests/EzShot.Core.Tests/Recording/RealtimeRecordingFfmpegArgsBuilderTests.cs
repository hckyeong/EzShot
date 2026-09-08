using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingFfmpegArgsBuilderTests
{
    [Fact]
    public void Build_Uses_MediaFoundation_PcVbr()
    {
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 20_000_000,
            UseHardwareEncoding: true,
            KeyFrameInterval: 120,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            MaxVideoBitrateBitsPerSecond: 50_000_000,
            Quality: 75);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-hw_encoding 1", args);
        Assert.Contains("-rate_control pc_vbr", args);
        Assert.Contains("-b:v 20000000", args);
        Assert.Contains("-maxrate 50000000", args);
        Assert.Contains("-f matroska", args);
    }

    [Fact]
    public void Build_Uses_Nvenc_Vbr_With_Cq_For_Game_Profile()
    {
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 36_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 120,
            RecordingQualityProfile.Game,
            RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            MaxVideoBitrateBitsPerSecond: 120_000_000,
            Quality: 82);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_nvenc", args);
        Assert.Contains("-preset p5", args);
        Assert.Contains("-tune hq", args);
        Assert.Contains("-rc vbr", args);
        Assert.Contains("-cq 18", args);
        Assert.Contains("-spatial-aq 1", args);
        Assert.Contains("-temporal-aq 1", args);
    }

    [Fact]
    public void Build_Uses_Amf_HighQuality_For_Quality_Mode()
    {
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 30,
            VideoBitrateBitsPerSecond: 50_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 60,
            RecordingQualityProfile.HighQuality,
            RealtimeRecordingEncoderKind.AmdH264,
            RealtimeRecordingRateControlMode.Quality,
            MaxVideoBitrateBitsPerSecond: 160_000_000,
            Quality: 90);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: false,
            options);

        Assert.Contains("-draw_mouse 0", args);
        Assert.Contains("-c:v h264_amf", args);
        Assert.Contains("-usage high_quality", args);
        Assert.Contains("-rc qvbr", args);
        Assert.Contains("-qvbr_quality_level 16", args);
    }

    [Fact]
    public void Build_Uses_Qsv_Game_Profile()
    {
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 36_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 120,
            RecordingQualityProfile.Game,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            MaxVideoBitrateBitsPerSecond: 120_000_000,
            Quality: 82);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_qsv", args);
        Assert.Contains("-preset medium", args);
        Assert.Contains("-scenario gamestreaming", args);
        Assert.Contains("-b:v 36000000", args);
        Assert.Contains("-maxrate 120000000", args);
        Assert.DoesNotContain("-global_quality", args);
    }

    [Fact]
    public void Build_Uses_Qsv_GlobalQuality_Only_For_Quality_Mode()
    {
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 60_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 120,
            RecordingQualityProfile.HighQuality,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            RealtimeRecordingRateControlMode.Quality,
            MaxVideoBitrateBitsPerSecond: 160_000_000,
            Quality: 90);

        var args = RealtimeRecordingFfmpegArgsBuilder.Build(
            "capture.mkv",
            new ScreenRect(0, 0, 1920, 1080),
            drawMouse: true,
            options);

        Assert.Contains("-c:v h264_qsv", args);
        Assert.Contains("-preset slow", args);
        Assert.Contains("-global_quality 16", args);
        Assert.DoesNotContain("-b:v 60000000", args);
        Assert.DoesNotContain("-maxrate 160000000", args);
    }

    [Fact]
    public void Build_Throws_For_Unknown_EncoderKind()
    {
        var options = CreateValidOptions() with
        {
            EncoderKind = (RealtimeRecordingEncoderKind)999
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => RealtimeRecordingFfmpegArgsBuilder.Build(
                "capture.mkv",
                new ScreenRect(0, 0, 1920, 1080),
                drawMouse: true,
                options));
    }

    [Fact]
    public void Build_Throws_For_Unknown_RateControlMode()
    {
        var options = CreateValidOptions() with
        {
            RateControlMode = (RealtimeRecordingRateControlMode)999
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => RealtimeRecordingFfmpegArgsBuilder.Build(
                "capture.mkv",
                new ScreenRect(0, 0, 1920, 1080),
                drawMouse: true,
                options));
    }

    [Fact]
    public void Build_Throws_When_Maxrate_Is_Lower_Than_Bitrate()
    {
        var options = CreateValidOptions() with
        {
            VideoBitrateBitsPerSecond = 20_000_000,
            MaxVideoBitrateBitsPerSecond = 10_000_000
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => RealtimeRecordingFfmpegArgsBuilder.Build(
                "capture.mkv",
                new ScreenRect(0, 0, 1920, 1080),
                drawMouse: true,
                options));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Build_Throws_When_Quality_Is_Out_Of_Range(int quality)
    {
        var options = CreateValidOptions() with
        {
            Quality = quality
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => RealtimeRecordingFfmpegArgsBuilder.Build(
                "capture.mkv",
                new ScreenRect(0, 0, 1920, 1080),
                drawMouse: true,
                options));
    }

    private static RealtimeRecordingEncodingOptions CreateValidOptions()
    {
        return new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 20_000_000,
            UseHardwareEncoding: true,
            KeyFrameInterval: 120,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            MaxVideoBitrateBitsPerSecond: 50_000_000,
            Quality: 75);
    }
}
