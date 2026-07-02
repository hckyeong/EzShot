using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegMediaMetadataParserTests
{
    [Fact]
    public void Parse_Extracts_Duration_Size_Fps_And_Audio()
    {
        const string output = """
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'sample.mp4':
  Duration: 00:01:23.45, start: 0.000000, bitrate: 8022 kb/s
  Stream #0:0[0x1](und): Video: h264 (High), yuv420p(progressive), 1920x1080 [SAR 1:1 DAR 16:9], 29.97 fps, 29.97 tbr, 30k tbn (default)
  Stream #0:1[0x2](und): Audio: aac (LC), 48000 Hz, stereo, fltp, 160 kb/s (default)
""";

        var metadata = FfmpegMediaMetadataParser.Parse(output);

        Assert.Equal(TimeSpan.FromSeconds(83.45), metadata.Duration);
        Assert.Equal(1920, metadata.Width);
        Assert.Equal(1080, metadata.Height);
        Assert.Equal(30, metadata.FrameRate);
        Assert.True(metadata.HasAudio);
    }

    [Fact]
    public void Parse_Uses_Tbr_When_Fps_Is_Missing()
    {
        const string output = """
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'variable.mp4':
  Duration: 00:00:10.00, start: 0.000000, bitrate: 2000 kb/s
  Stream #0:0[0x1](und): Video: hevc, yuv420p, 1280x720, 24 tbr, 24k tbn (default)
""";

        var metadata = FfmpegMediaMetadataParser.Parse(output);

        Assert.Equal(TimeSpan.FromSeconds(10), metadata.Duration);
        Assert.Equal(1280, metadata.Width);
        Assert.Equal(720, metadata.Height);
        Assert.Equal(24, metadata.FrameRate);
        Assert.False(metadata.HasAudio);
    }

    [Fact]
    public void Parse_Throws_When_Required_Metadata_Is_Missing()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => FfmpegMediaMetadataParser.Parse("not a media file"));

        Assert.Contains("MP4 메타데이터를 읽을 수 없습니다.", exception.Message);
    }
}
