using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class FfmpegPlaybackSpeedTests
{
    private static readonly ScreenRect Rect = new(0, 0, 1280, 720);
    private static readonly Mp4Quality Quality = new(1280, 720, 30, 4_000_000, 160_000, true);
    private static readonly RecordingTrimRange Full = RecordingTrimRange.Full(TimeSpan.FromSeconds(10));

    // 배속 타임스탬프의 프레임률 정렬과 음높이 유지 분해를 검증합니다.
    [Theory]
    [InlineData(1.37, "atempo=1.37")]
    [InlineData(2.5, "atempo=2,atempo=1.25")]
    [InlineData(0.3, "atempo=0.5,atempo=0.6")]
    public void MediaSpeedChangesVideoAndAudio(double speed, string tempo)
    {
        var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, true, speed);
        Assert.Contains($"setpts=(PTS-STARTPTS)/{RecordingPlaybackSpeedPolicy.Format(speed)},fps=30,scale=", args);
        Assert.Contains(tempo, args);
        Assert.Contains("trim=start=0:duration=10", args);
        Assert.Contains("-r 30", args);
        Assert.Contains("[0:a]atrim=start=0:duration=10", args);
        Assert.Contains("apad,atrim=duration=10," + tempo, args);
        Assert.DoesNotContain("anullsrc", args);
        Assert.DoesNotContain("amix", args);
        Assert.Contains("apad,atrim=duration=", args);
        Assert.DoesNotContain("-shortest", args);
    }

    // 부분 선택의 프레임률 정렬과 원본 시간 기준 오디오 시작지연을 검증합니다.
    [Fact]
    public void EncodedAudioDelayPrecedesTempo()
    {
        var trim = RecordingTrimRange.Create(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs("in.mp4", "out.mp4", Rect, Quality, trim, 2.5, "system.wav", TimeSpan.FromSeconds(2));
        Assert.Contains("trim=start=1:duration=4,setpts=(PTS-STARTPTS)/2.5,fps=30,scale=", args);
        Assert.Contains("[1:a]atrim=start=0:duration=3,asetpts=PTS-STARTPTS,adelay=1000:all=1,apad,atrim=duration=4,atempo=2", args);
        Assert.Contains("-t 1.6", args);
    }

    // 선택 구간 뒤에 시작하는 오디오도 원본 형식의 무음 패딩을 유지합니다.
    [Fact]
    public void AudioOutsideSelectionStillHasSilence()
    {
        var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, 2, "system.wav", TimeSpan.FromSeconds(12));
        Assert.Contains("[1:a]atrim=start=0:duration=0", args);
        Assert.Contains("apad,atrim=duration=10,atempo=2", args);
        Assert.DoesNotContain("anullsrc", args);
        Assert.Contains("apad,atrim=duration=5", args);
        Assert.DoesNotContain("-shortest", args);
    }

    // 원본 프레임률의 필터 정렬과 먼저 녹음된 오디오의 시작 차이 보정을 검증합니다.
    [Fact]
    public void NegativeAudioOffsetAndSourceFrameRateArePreserved()
    {
        var trim = RecordingTrimRange.Create(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        var quality = new Mp4Quality(1280, 720, 60, 4_000_000, 160_000, true);
        var args = FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs("in.mp4", "out.mp4", Rect, quality, trim, 2,
            "system.wav", TimeSpan.FromMilliseconds(-250));
        Assert.Contains("[1:a]atrim=start=1.25:duration=4,asetpts=PTS-STARTPTS", args);
        Assert.Contains("-r 60", args);
        Assert.Contains("setpts=(PTS-STARTPTS)/2,fps=60,scale=", args);
        Assert.Contains("-t 2", args);
        Assert.DoesNotContain("adelay", args);
    }

    // 오디오가 없는 입력은 오디오 필터나 스트림 매핑을 생성하지 않습니다.
    [Fact]
    public void NoAudioDoesNotMapMissingStreams()
    {
        var args = FfmpegCommandBuilder.BuildMp4FromMediaInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, false, 1.2345678901234567);
        Assert.Contains("setpts=(PTS-STARTPTS)/1.2345678901234567", args);
        Assert.Contains("-an", args);
        Assert.DoesNotContain("[0:a]", args);
        Assert.DoesNotContain("-c:a", args);
    }

    // GIF 배속을 출력 프레임률 처리 전에 적용하고 팔레트 디더링을 끕니다.
    [Fact]
    public void GifSpeedPrecedesOutputFrameRate()
    {
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);
        var args = FfmpegCommandBuilder.BuildGifFromEncodedInputArgs("in.mp4", "out.gif", Rect, quality, Full, 1.37);
        Assert.Contains("trim=start=0:duration=10,setpts=(PTS-STARTPTS)/1.37,fps=12", args);
        Assert.Contains("palettegen", args);
        Assert.Contains("paletteuse=dither=none:diff_mode=rectangle", args);
        Assert.DoesNotContain("atempo", args);
    }

    // 명시적인 1배 입력이 모든 기존 저장 명령과 동일한지 확인합니다.
    [Fact]
    public void UnitSpeedPreservesExistingCommands()
    {
        Assert.Equal(
            FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, "system.wav"),
            FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, 1, "system.wav"));
        Assert.Equal(
            FfmpegCommandBuilder.BuildMp4FromMediaInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, true),
            FfmpegCommandBuilder.BuildMp4FromMediaInputArgs("in.mp4", "out.mp4", Rect, Quality, Full, true, 1));
        var gif = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);
        Assert.Equal(
            FfmpegCommandBuilder.BuildGifFromEncodedInputArgs("in.mp4", "out.gif", Rect, gif, Full),
            FfmpegCommandBuilder.BuildGifFromEncodedInputArgs("in.mp4", "out.gif", Rect, gif, Full, 1));
    }
}
