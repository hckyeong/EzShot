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
    // 픽셀 종횡비와 자동 회전에 맞는 표시 크기를 원본 크기와 구분한다.
    [Theory]
    [InlineData("1:1", 0, 720, 576)]
    [InlineData("16:15", 0, 768, 576)]
    [InlineData("16:15", -90, 576, 768)]
    [InlineData("16:15", 270, 576, 768)]
    [InlineData("16:15", 180, 768, 576)]
    [InlineData("16:15", 45, 768, 576)]
    [InlineData("0:1", 0, 720, 576)]
    public void DisplaySizeAppliesSampleAspectAndAutorotation(string sar, double rotation, double width, double height)
    {
        var output = FormattableString.Invariant($"""
          Duration: 00:00:10.00, start: 0.000000
          Stream #0:0: Video: h264, yuv420p, 720x576 [SAR {sar} DAR 4:3], 25 fps
            Side data:
              displaymatrix: rotation of {rotation:F2} degrees
        """);
        var metadata = FfmpegMediaMetadataParser.Parse(output);
        Assert.Equal(720, metadata.Width);
        Assert.Equal(576, metadata.Height);
        Assert.Equal(width, metadata.DisplayWidth);
        Assert.Equal(height, metadata.DisplayHeight);
    }

    // 두 번째 영상의 회전 정보가 첫 번째 영상 크기에 섞이지 않는지 확인한다.
    [Fact]
    public void DisplayRotationBelongsOnlyToFirstVideoStream()
    {
        const string output = """
          Duration: 00:00:10.00, start: 0.000000
          Stream #0:0: Video: h264, yuv420p, 1920x1080, 30 fps
          Stream #0:1: Video: h264, yuv420p, 720x576, 25 fps
            Side data:
              displaymatrix: rotation of -90.00 degrees
        """;
        var metadata = FfmpegMediaMetadataParser.Parse(output);
        Assert.Equal(1920, metadata.DisplayWidth);
        Assert.Equal(1080, metadata.DisplayHeight);
    }

    // 이전 회전 태그를 읽되 표시 행렬이 있으면 행렬을 우선한다.
    [Theory]
    [InlineData(false, 1080, 1920)]
    [InlineData(true, 1920, 1080)]
    public void DisplayMatrixOverridesLegacyRotation(bool matrix, double width, double height)
    {
        var output = """
          Duration: 00:00:10.00, start: 0.000000
          Stream #0:0: Video: h264, yuv420p, 1920x1080, 30 fps
            Metadata:
              rotate : 90
        """;
        if (matrix) output += "\n    Side data:\n      displaymatrix: rotation of 180.00 degrees\n";
        var metadata = FfmpegMediaMetadataParser.Parse(output);
        Assert.Equal(width, metadata.DisplayWidth);
        Assert.Equal(height, metadata.DisplayHeight);
    }
}
