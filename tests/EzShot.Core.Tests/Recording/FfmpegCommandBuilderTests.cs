using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class FfmpegCommandBuilderTests
{
    [Fact]
    public void BuildGdiGrabEncodedVideoArgs_Writes_H264_Mkv_Instead_Of_RawVideo()
    {
        var rect = new ScreenRect(-100, 20, 1280, 720);
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 30,
            VideoBitrateBitsPerSecond: 12_000_000,
            UseHardwareEncoding: true,
            KeyFrameInterval: 60,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            MaxVideoBitrateBitsPerSecond: 50_000_000,
            Quality: 75);

        var args = FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
            "temp.capture.mkv",
            rect,
            drawMouse: true,
            options);

        Assert.Contains("-f gdigrab", args);
        Assert.Contains("-framerate 30", args);
        Assert.Contains("-offset_x -100", args);
        Assert.Contains("-offset_y 20", args);
        Assert.Contains("-video_size 1280x720", args);
        Assert.Contains("-draw_mouse 1", args);
        Assert.Contains("-i desktop", args);
        Assert.Contains("-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2,format=nv12\"", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-hw_encoding 1", args);
        Assert.Contains("-rate_control pc_vbr", args);
        Assert.Contains("-b:v 12000000", args);
        Assert.Contains("-maxrate 50000000", args);
        Assert.Contains("-g 60", args);
        Assert.Contains("-f matroska", args);
        Assert.Contains("\"temp.capture.mkv\"", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain(".raw", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
    }

    [Fact]
    public void BuildGdiGrabEncodedVideoArgs_Omits_Hardware_Flag_When_Disabled()
    {
        var rect = new ScreenRect(0, 0, 1280, 720);
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 30,
            VideoBitrateBitsPerSecond: 12_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 60,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.ConstantBitrate,
            MaxVideoBitrateBitsPerSecond: 12_000_000,
            Quality: 75);

        var args = FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
            "temp.capture.mkv",
            rect,
            drawMouse: false,
            options);

        Assert.Contains("-draw_mouse 0", args);
        Assert.DoesNotContain("-hw_encoding 1", args);
    }

    [Fact]
    public void BuildGdiGrabEncodedVideoArgs_Pads_Odd_Capture_Size_Before_Nv12()
    {
        var rect = new ScreenRect(5, 5, 2551, 1385);
        var options = new RealtimeRecordingEncodingOptions(
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 50_000_000,
            UseHardwareEncoding: false,
            KeyFrameInterval: 120,
            RecordingQualityProfile.Standard,
            RealtimeRecordingEncoderKind.MediaFoundationH264,
            RealtimeRecordingRateControlMode.ConstantBitrate,
            MaxVideoBitrateBitsPerSecond: 50_000_000,
            Quality: 75);

        var args = FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
            "odd.capture.mkv",
            rect,
            drawMouse: true,
            options);

        Assert.Contains("-video_size 2551x1385", args);
        Assert.Contains("-vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2,format=nv12\"", args);
        Assert.DoesNotContain("-vf \"format=nv12\"", args);
    }

    [Fact]
    public void BuildGdiGrabRawVideoArgs_Includes_Region_FrameRate_And_Raw_Output()
    {
        var rect = new ScreenRect(-100, 20, 1280, 720);

        var args = FfmpegCommandBuilder.BuildGdiGrabRawVideoArgs("temp.raw", rect, 30, drawMouse: true);

        Assert.Contains("-f gdigrab", args);
        Assert.Contains("-framerate 30", args);
        Assert.Contains("-offset_x -100", args);
        Assert.Contains("-offset_y 20", args);
        Assert.Contains("-video_size 1280x720", args);
        Assert.Contains("-draw_mouse 1", args);
        Assert.Contains("-i desktop", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-f rawvideo", args);
        Assert.Contains("\"temp.raw\"", args);
    }

    [Fact]
    public void BuildMp4FromEncodedInputArgs_Does_Not_Use_RawVideo_Input_Options()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 160_000, false);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(10));

        var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
            "temp.capture.mkv",
            "out.mp4",
            rect,
            quality,
            trimRange);

        Assert.Contains("-i \"temp.capture.mkv\"", args);
        Assert.Contains("trim=start=2:duration=6", args);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-b:v 8000000", args);
        Assert.Contains("-r 30", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("\"out.mp4\"", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain("-s 1920x1080", args);
        Assert.DoesNotContain(" -s ", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        AssertAppearsBefore(args, "-i \"temp.capture.mkv\"", "-r 30");
    }

    [Fact]
    public void BuildMp4FromEncodedInputArgs_With_SystemAudio_Maps_Filtered_Audio()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(10));

        var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
            "temp.capture.mkv",
            "out.mp4",
            rect,
            quality,
            trimRange,
            "system.wav",
            TimeSpan.FromMilliseconds(250));

        Assert.Contains("-i \"temp.capture.mkv\"", args);
        Assert.Contains("-i \"system.wav\"", args);
        Assert.Contains("[0:v]trim=start=1:duration=3,setpts=PTS-STARTPTS,scale=1280:720", args);
        Assert.Contains("[1:a]atrim=start=0.75:duration=3,asetpts=PTS-STARTPTS[a]", args);
        Assert.Contains("-map \"[v]\"", args);
        Assert.Contains("-map \"[a]\"", args);
        Assert.Contains("-c:a aac", args);
        Assert.Contains("-b:a 192000", args);
        Assert.Contains("-shortest", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain(" -s ", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        AssertAppearsBefore(args, "-i \"temp.capture.mkv\"", "-r 30");
    }

    [Fact]
    public void BuildMp4FromMediaInputArgs_With_InputAudio_Maps_Filtered_Input_Audio()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(10));

        var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
            "sample.mp4",
            "out.mp4",
            rect,
            quality,
            trimRange,
            includeInputAudio: true);

        Assert.Contains("-i \"sample.mp4\"", args);
        Assert.Contains("[0:v]trim=start=1:duration=3,setpts=PTS-STARTPTS,scale=1280:720", args);
        Assert.Contains("[0:a]atrim=start=1:duration=3,asetpts=PTS-STARTPTS[a]", args);
        Assert.Contains("-map \"[v]\"", args);
        Assert.Contains("-map \"[a]\"", args);
        Assert.Contains("-c:a aac", args);
        Assert.Contains("-b:a 192000", args);
        Assert.Contains("-shortest", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain(" -s ", args);
        Assert.DoesNotContain("-i \"system.wav\"", args);
        AssertAppearsBefore(args, "-i \"sample.mp4\"", "-filter_complex");
    }

    [Fact]
    public void BuildMp4FromMediaInputArgs_Without_InputAudio_Exports_Video_Only()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1280, 720, 30, 8_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(10));

        var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
            "sample.mp4",
            "out.mp4",
            rect,
            quality,
            trimRange,
            includeInputAudio: false);

        Assert.Contains("-i \"sample.mp4\"", args);
        Assert.Contains("-vf \"trim=start=1:duration=3,setpts=PTS-STARTPTS,scale=1280:720", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-b:v 8000000", args);
        Assert.Contains("-r 30", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.DoesNotContain("-map \"[a]\"", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain("atrim=", args);
    }

    // 인코딩된 입력에 원시 영상 옵션 없이 디더링 끔과 트림을 적용하는지 확인합니다.
    [Fact]
    public void BuildGifFromEncodedInputArgs_Does_Not_Use_RawVideo_Input_Options()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new GifQuality(960, 540, 12, GifPaletteQuality.Balanced, 128);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(9));

        var args = FfmpegCommandBuilder.BuildGifFromEncodedInputArgs(
            "temp.capture.mkv",
            "out.gif",
            rect,
            quality,
            trimRange);

        Assert.Contains("-i \"temp.capture.mkv\"", args);
        Assert.Contains("trim=start=2:duration=3,setpts=PTS-STARTPTS,fps=12", args);
        Assert.Contains("scale=960:540", args);
        Assert.Contains("palettegen=max_colors=128:reserve_transparent=0", args);
        Assert.Contains("paletteuse=dither=none:diff_mode=rectangle", args);
        Assert.Contains("\"out.gif\"", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain("-s 1920x1080", args);
        Assert.DoesNotContain(" -s ", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
    }

    [Fact]
    public void BuildPreviewMp4FromEncodedInputArgs_Does_Not_Use_RawVideo_Input_Options()
    {
        var rect = new ScreenRect(10, 20, 1920, 1080);

        var args = FfmpegCommandBuilder.BuildPreviewMp4FromEncodedInputArgs(
            "temp.capture.mkv",
            "preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("-i \"temp.capture.mkv\"", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-b:v 2000000", args);
        Assert.Contains("-r 15", args);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("-an", args);
        Assert.Contains("\"preview.mp4\"", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain("-s 1920x1080", args);
        Assert.DoesNotContain(" -s ", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        AssertAppearsBefore(args, "-i \"temp.capture.mkv\"", "-r 15");
    }

    [Fact]
    public void BuildMp4RemuxFromEncodedInputArgs_Uses_Stream_Copy()
    {
        var args = FfmpegCommandBuilder.BuildMp4RemuxFromEncodedInputArgs(
            "temp.capture.mkv",
            "out.mp4");

        Assert.Contains("-i \"temp.capture.mkv\"", args);
        Assert.Contains("-c:v copy", args);
        Assert.Contains("-an", args);
        Assert.Contains("\"out.mp4\"", args);
        Assert.DoesNotContain("-f rawvideo", args);
        Assert.DoesNotContain("-pix_fmt bgra", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
    }

    [Fact]
    public void BuildMp4Args_Includes_Region_Size_Fps_And_Bitrate()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 1280x720", args);
        Assert.Contains("-r 30", args);
        Assert.Contains("\"temp.raw\"", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        Assert.Contains("-b:v 4000000", args);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("pad=ceil(iw/2)*2:ceil(ih/2)*2", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("\"out.mp4\"", args);
    }

    [Fact]
    public void BuildMp4Args_Uses_Source_Size_For_Input_And_Quality_Size_For_Output()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        Assert.Contains("-s 1920x1080", args);
        Assert.Contains("scale=1280:720", args);
    }

    [Fact]
    public void BuildMp4Args_Puts_Input_Options_Before_Input_Path()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        AssertAppearsBefore(args, "-f rawvideo", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-pix_fmt bgra", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-s 1280x720", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-r 30", "-i \"temp.raw\"");
    }

    [Fact]
    public void BuildMp4Args_With_Input_FrameRate_Keeps_Input_And_Output_Rates_Separate()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 24, 2_500_000, 128_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality, inputFrameRate: 60);

        AssertAppearsBefore(args, "-r 60", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-i \"temp.raw\"", "-r 24");
    }

    [Fact]
    public void BuildMp4Args_With_TrimRange_Trims_Video_And_Rebases_Timestamps()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1.25),
            TimeSpan.FromSeconds(4.75),
            TimeSpan.FromSeconds(8));

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange);

        Assert.Contains("trim=start=1.25:duration=3.5", args);
        Assert.Contains("setpts=PTS-STARTPTS", args);
        Assert.Contains("trim=start=1.25:duration=3.5,setpts=PTS-STARTPTS,scale=1280:720", args);
        Assert.Contains("-c:v h264_mf", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        AssertAppearsBefore(args, "-i \"temp.raw\"", "-vf");
    }

    [Fact]
    public void BuildMp4Args_With_SystemAudio_Uses_Second_Input_Filter_Maps_And_Aac()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1.25),
            TimeSpan.FromSeconds(4.75),
            TimeSpan.FromSeconds(8));

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange,
            "C:\\temp audio\\system.wav");

        Assert.Contains("-i \"temp.raw\"", args);
        Assert.Contains("-i \"C:\\temp audio\\system.wav\"", args);
        Assert.Contains("-filter_complex", args);
        Assert.Contains("[0:v]trim=start=1.25:duration=3.5,setpts=PTS-STARTPTS,scale=1280:720", args);
        Assert.Contains("pad=ceil(iw/2)*2:ceil(ih/2)*2[v]", args);
        Assert.Contains("[1:a]atrim=start=1.25:duration=3.5,asetpts=PTS-STARTPTS[a]", args);
        Assert.Contains("-map \"[v]\"", args);
        Assert.Contains("-map \"[a]\"", args);
        Assert.Contains("-c:a aac", args);
        Assert.Contains("-b:a 192000", args);
        Assert.Contains("-shortest", args);
        Assert.DoesNotContain("-vf", args);
        AssertAppearsBefore(args, "-i \"temp.raw\"", "-i \"C:\\temp audio\\system.wav\"");
        AssertAppearsBefore(args, "-i \"C:\\temp audio\\system.wav\"", "-filter_complex");
        AssertAppearsBefore(args, "-filter_complex", "-map \"[v]\"");
        AssertAppearsBefore(args, "-map \"[a]\"", "-c:a aac");
        Assert.Contains("\"out.mp4\"", args);
    }

    [Fact]
    public void BuildMp4Args_With_SystemAudio_Offsets_Audio_When_Capture_Starts_Before_Video()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1.25),
            TimeSpan.FromSeconds(4.75),
            TimeSpan.FromSeconds(8));

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange,
            "system.wav",
            systemAudioStartOffset: TimeSpan.FromMilliseconds(-250));

        Assert.Contains("[1:a]atrim=start=1.5:duration=3.5,asetpts=PTS-STARTPTS[a]", args);
        Assert.DoesNotContain("adelay=", args);
    }

    [Fact]
    public void BuildMp4Args_With_SystemAudio_Delays_Audio_When_Capture_Starts_After_Trim_Start()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 192_000, true);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(8));

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange,
            "system.wav",
            systemAudioStartOffset: TimeSpan.FromMilliseconds(250));

        Assert.Contains("[1:a]atrim=start=0:duration=1.75,asetpts=PTS-STARTPTS,adelay=150:all=1[a]", args);
    }

    [Theory]
    [InlineData(false, "C:\\temp audio\\system.wav")]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(true, "   ")]
    public void BuildMp4Args_Uses_Video_Only_When_SystemAudio_Is_Not_Enabled_With_Valid_Path(
        bool includeSystemAudio,
        string? systemAudioPath)
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, includeSystemAudio);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8));

        var existingArgs = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange);
        var args = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange,
            systemAudioPath);

        Assert.Equal(existingArgs, args);
        Assert.DoesNotContain("-i \"C:\\temp audio\\system.wav\"", args);
        Assert.DoesNotContain("-map \"[a]\"", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain("atrim=", args);
    }

    [Fact]
    public void BuildMp4Args_With_Default_TrimRange_Throws()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => FfmpegCommandBuilder.BuildMp4Args(
                "temp.raw",
                "out.mp4",
                rect,
                quality,
                inputFrameRate: 60,
                default(RecordingTrimRange)));

        Assert.Equal("trimRange", exception.ParamName);
    }

    [Fact]
    public void BuildMp4Args_With_Full_TrimRange_Matches_Existing_Overload()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);
        var trimRange = RecordingTrimRange.Full(TimeSpan.FromSeconds(5));

        var existingArgs = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality, inputFrameRate: 60);
        var trimArgs = FfmpegCommandBuilder.BuildMp4Args(
            "temp.raw",
            "out.mp4",
            rect,
            quality,
            inputFrameRate: 60,
            trimRange);

        Assert.Equal(existingArgs, trimArgs);
        Assert.DoesNotContain("trim=start=", trimArgs);
        Assert.DoesNotContain("setpts=PTS-STARTPTS", trimArgs);
    }

    [Fact]
    public void BuildPreviewMp4Args_Uses_H264_MF_Without_GPL_Only_Options()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", "preview.mp4", rect, inputFrameRate: 60);

        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-b:v 2000000", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
    }

    [Fact]
    public void BuildGifArgs_Uses_Palette_Filter()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 640x360", args);
        Assert.Contains("-r 12", args);
        Assert.Contains("\"temp.raw\"", args);
        Assert.Contains("-filter_complex", args);
        Assert.Contains("palettegen", args);
        Assert.Contains("paletteuse", args);
        Assert.Contains("\"out.gif\"", args);
    }

    // 디더링을 끈 원시 영상 변환에서도 알파 제거와 차분 프레임 최적화를 유지합니다.
    [Fact]
    public void BuildGifArgs_Removes_Alpha_And_Enables_Transparent_Delta_Frame_Optimizations()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        Assert.Contains("format=rgb24", args);
        Assert.Contains("palettegen=max_colors=256:reserve_transparent=0", args);
        Assert.Contains("paletteuse=dither=none:diff_mode=rectangle", args);
        Assert.Contains("-gifflags +offsetting+transdiff", args);
        AssertAppearsBefore(args, "format=rgb24", "split[s0][s1]");
        AssertAppearsBefore(args, "-filter_complex", "-gifflags");
        AssertAppearsBefore(args, "-gifflags +offsetting+transdiff", "\"out.gif\"");
    }

    [Fact]
    public void BuildGifArgs_Sets_Palette_Max_Colors_And_Enables_Gif_Optimizations()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced, 64);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        Assert.Contains("palettegen=max_colors=64:reserve_transparent=0", args);
        Assert.Contains("-gifflags +offsetting+transdiff", args);
        Assert.DoesNotContain("-gifflags -offsetting-transdiff", args);
    }

    [Fact]
    public void BuildGifArgs_Puts_Input_Options_Before_Input_Path()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        AssertAppearsBefore(args, "-f rawvideo", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-pix_fmt bgra", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-s 640x360", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-r 12", "-i \"temp.raw\"");
    }

    [Fact]
    public void BuildGifArgs_With_Input_FrameRate_Uses_Filter_FrameRate_For_Output()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new GifQuality(960, 540, 12, GifPaletteQuality.SmallSize);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality, inputFrameRate: 30);

        AssertAppearsBefore(args, "-r 30", "-i \"temp.raw\"");
        Assert.Contains("fps=12", args);
        Assert.Contains("scale=960:540", args);
    }

    // 원시 영상 트림을 프레임률 처리 전에 적용하고 팔레트 디더링을 끕니다.
    [Fact]
    public void BuildGifArgs_With_TrimRange_Trims_Before_Fps_And_Palette_Filters()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced, 128);
        var trimRange = RecordingTrimRange.Create(
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(9));

        var args = FfmpegCommandBuilder.BuildGifArgs(
            "temp.raw",
            "out.gif",
            rect,
            quality,
            inputFrameRate: 30,
            trimRange);

        Assert.Contains("trim=start=2:duration=3,setpts=PTS-STARTPTS,fps=12", args);
        Assert.Contains("palettegen=max_colors=128:reserve_transparent=0", args);
        AssertAppearsBefore(args, "trim=start=2:duration=3", "fps=12");
        Assert.Contains("paletteuse=dither=none:diff_mode=rectangle", args);
        AssertAppearsBefore(args, "setpts=PTS-STARTPTS", "palettegen");
    }

    [Fact]
    public void BuildGifArgs_With_Default_TrimRange_Throws()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => FfmpegCommandBuilder.BuildGifArgs(
                "temp.raw",
                "out.gif",
                rect,
                quality,
                inputFrameRate: 30,
                default(RecordingTrimRange)));

        Assert.Equal("trimRange", exception.ParamName);
    }

    [Fact]
    public void BuildGifArgs_With_Full_TrimRange_Matches_Existing_Overload()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced, 128);
        var trimRange = RecordingTrimRange.Full(TimeSpan.FromSeconds(5));

        var existingArgs = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality, inputFrameRate: 30);
        var trimArgs = FfmpegCommandBuilder.BuildGifArgs(
            "temp.raw",
            "out.gif",
            rect,
            quality,
            inputFrameRate: 30,
            trimRange);

        Assert.Equal(existingArgs, trimArgs);
        Assert.DoesNotContain("trim=start=", trimArgs);
        Assert.DoesNotContain("setpts=PTS-STARTPTS", trimArgs);
    }

    [Fact]
    public void BuildMp4Args_Quotes_Paths_With_Spaces()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "C:\\temp video\\capture.raw",
            "C:\\saved videos\\capture.mp4",
            rect,
            quality);

        Assert.Contains("\"C:\\temp video\\capture.raw\"", args);
        Assert.Contains("\"C:\\saved videos\\capture.mp4\"", args);
    }

    [Fact]
    public void BuildGifArgs_Quotes_Filter_And_Paths_With_Spaces()
    {
        var rect = new ScreenRect(0, 0, 800, 600);
        var quality = new GifQuality(400, 300, 15, GifPaletteQuality.Balanced);

        var args = FfmpegCommandBuilder.BuildGifArgs(
            "C:\\temp video\\capture.raw",
            "C:\\saved gifs\\capture.gif",
            rect,
            quality);

        Assert.Contains("\"C:\\temp video\\capture.raw\"", args);
        Assert.Contains("\"C:\\saved gifs\\capture.gif\"", args);
        Assert.Contains("-filter_complex \"", args);
        Assert.Contains("fps=15", args);
        Assert.Contains("scale=400:300", args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildMp4Args_Throws_For_Empty_Input_Path(string inputPath)
    {
        var rect = new ScreenRect(0, 0, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildMp4Args(inputPath, "out.mp4", rect, quality));

        Assert.Equal("inputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildMp4Args_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildMp4Args("temp.raw", outputPath, rect, quality));

        Assert.Equal("outputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildGifArgs_Throws_For_Empty_Input_Path(string inputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildGifArgs(inputPath, "out.gif", rect, quality));

        Assert.Equal("inputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildGifArgs_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildGifArgs("temp.raw", outputPath, rect, quality));

        Assert.Equal("outputPath", exception.ParamName);
    }

    [Fact]
    public void BuildPreviewMp4Args_Uses_Raw_Input_And_Fast_Low_Cost_Output()
    {
        var rect = new ScreenRect(10, 20, 1920, 1080);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 1920x1080", args);
        AssertAppearsBefore(args, "-r 30", "-i \"temp.raw\"");
        Assert.Contains("-c:v h264_mf", args);
        Assert.Contains("-b:v 2000000", args);
        Assert.DoesNotContain("libx264", args);
        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-crf", args);
        Assert.Contains("-r 15", args);
        Assert.Contains("scale=1280:720", args);
        Assert.Contains("pad=ceil(iw/2)*2:ceil(ih/2)*2", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("-an", args);
        Assert.Contains("\"preview.mp4\"", args);
    }

    [Fact]
    public void BuildPreviewMp4Args_Does_Not_Upscale_Small_Recordings()
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 12);

        Assert.Contains("scale=640:360", args);
        Assert.Contains("-r 12", args);
    }

    [Fact]
    public void BuildPreviewMp4Args_Fits_Wide_Recordings_Within_720p()
    {
        var rect = new ScreenRect(0, 0, 2560, 1080);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("scale=1280:540", args);
    }

    [Fact]
    public void BuildPreviewMp4Args_Fits_Tall_Recordings_Within_720p()
    {
        var rect = new ScreenRect(0, 0, 1920, 1200);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "temp.raw",
            "preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("scale=1152:720", args);
    }

    [Fact]
    public void BuildPreviewMp4Args_Quotes_Paths_With_Spaces()
    {
        var rect = new ScreenRect(0, 0, 1280, 720);

        var args = FfmpegCommandBuilder.BuildPreviewMp4Args(
            "C:\\temp video\\capture.raw",
            "C:\\preview videos\\capture.preview.mp4",
            rect,
            inputFrameRate: 30);

        Assert.Contains("\"C:\\temp video\\capture.raw\"", args);
        Assert.Contains("\"C:\\preview videos\\capture.preview.mp4\"", args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildPreviewMp4Args_Throws_For_Empty_Input_Path(string inputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildPreviewMp4Args(inputPath, "preview.mp4", rect, 15));

        Assert.Equal("inputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildPreviewMp4Args_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", outputPath, rect, 15));

        Assert.Equal("outputPath", exception.ParamName);
    }

    [Theory]
    [InlineData(0, 360)]
    [InlineData(640, 0)]
    [InlineData(-1, 360)]
    [InlineData(640, -1)]
    public void BuildPreviewMp4Args_Throws_For_Invalid_SourceRect(int width, int height)
    {
        var rect = new ScreenRect(0, 0, width, height);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", "preview.mp4", rect, 15));

        Assert.Equal("sourceRect", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BuildPreviewMp4Args_Throws_For_Invalid_InputFrameRate(int inputFrameRate)
    {
        var rect = new ScreenRect(0, 0, 640, 360);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", "preview.mp4", rect, inputFrameRate));

        Assert.Equal("inputFrameRate", exception.ParamName);
    }

    private static void AssertAppearsBefore(string args, string earlier, string later)
    {
        var earlierIndex = args.IndexOf(earlier, StringComparison.Ordinal);
        var laterIndex = args.IndexOf(later, StringComparison.Ordinal);

        Assert.True(earlierIndex >= 0, $"'{earlier}' 인자를 찾을 수 없습니다. 전체 인자: {args}");
        Assert.True(laterIndex >= 0, $"'{later}' 인자를 찾을 수 없습니다. 전체 인자: {args}");
        Assert.True(
            earlierIndex < laterIndex,
            $"'{earlier}' 인자는 '{later}'보다 앞에 있어야 합니다. 전체 인자: {args}");
    }
}
