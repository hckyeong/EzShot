using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class NativeRecordingExportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-transcode-" + Guid.NewGuid().ToString("N"));
    // 사용자 원본과 분리된 합성 출력 폴더를 준비합니다.
    public NativeRecordingExportTests() => Directory.CreateDirectory(root);

    // 동일 구간·배속을 MP4와 홀수 크기 GIF에 적용하고 실제 픽셀·길이·파일 닫기를 확인합니다.
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public async Task TrimSpeedAndFormatProduceExpectedFrames(uint format)
    {
        string input = Path.Combine(root, "source.mkv"), output = Path.Combine(root, format == 0 ? "output.mp4" : "output.gif");
        await NativeRecordingTestMedia.CreateVideoAsync(input);
        var settings = new NativeTranscodeSettings(79, 47, 20, 1, 2_000_000, 160_000, format, 64, 5_000_000, 15_000_000, 2);
        var result = await new NativeRecordingExporter().ExportAsync(new(input, output, settings));
        Assert.Equal(10uL, result.Frames); Assert.Equal(5_000_000, result.DurationTicks);
        Assert.Equal(format == 0 ? 80u : 79u, result.Width);
        using (File.Open(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        if (format == 1) return; // GIF 전체 프레임은 제품 검증의 독립 WIC 디코더로 확인합니다.
        using var reader = await NativeVideoReader.OpenAsync(output);
        var pixels = new byte[reader.FrameByteCount];
        Assert.NotNull(await reader.ReadFrameAsync(pixels, 0));
        Assert.InRange(pixels[(20 * 80 + 20) * 4 + 2], (byte)240, (byte)255);
        Assert.NotNull(await reader.ReadFrameAsync(pixels, 4_500_000));
        Assert.InRange(pixels[(20 * 80 + 20) * 4], (byte)240, (byte)255);
    }

    // 오디오 지연을 무음으로 보존하고 단일 저장에서는 0.95 음량 제한을 추가하지 않습니다.
    [Fact]
    public async Task SidecarTimingAndOriginalVolumeArePreserved()
    {
        string input = Path.Combine(root, "source.mkv"), wave = Path.Combine(root, "sound.wav"), output = Path.Combine(root, "audio.mp4");
        await NativeRecordingTestMedia.CreateVideoAsync(input); NativeRecordingTestMedia.CreateWave(wave);
        var settings = new NativeTranscodeSettings(80, 48, 20, 1, 2_000_000, 160_000, 0, 256, 0, 20_000_000, 2);
        await new NativeRecordingExporter().ExportAsync(new(input, output, settings, wave, TimeSpan.FromSeconds(.4)));
        using var audio = await NativeAudioReader.OpenAsync(output);
        var samples = new float[4800 * 2];
        await audio.ReadAsync(samples, 0);
        Assert.True(samples.Max(Math.Abs) < .02);
        await audio.ReadAsync(samples, 14400);
        Assert.True(samples.Max(Math.Abs) > .5);
        string preserved = Path.Combine(root, "preserved.wav");
        await NativeAudioComposition.RenderPreservingVolumeAsync([new(wave, 0, 10_000_000, 0, 0, 10_000_000, 1)], 10_000_000, preserved);
        using var pcm = await NativeAudioReader.OpenAsync(preserved);
        await pcm.ReadAsync(samples, 4800);
        Assert.InRange(samples.Max(Math.Abs), .975f, .985f);
    }

    // 변환 도중 취소해도 이전 출력·입력은 유지하고 작업 폴더와 파일 핸들을 회수합니다.
    [Fact]
    public async Task CancellationDoesNotReplaceExistingOutput()
    {
        string input = Path.Combine(root, "source.mkv"), output = Path.Combine(root, "existing.mp4");
        await NativeRecordingTestMedia.CreateVideoAsync(input);
        await File.WriteAllTextAsync(output, "이전 출력");
        using var cancellation = new CancellationTokenSource();
        var settings = new NativeTranscodeSettings(80, 48, 20, 1, 2_000_000, 160_000, 0, 256, 0, 20_000_000, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NativeRecordingExporter().ExportAsync(new(input, output, settings),
            new CancelProgress(cancellation), cancellation.Token));
        Assert.Equal("이전 출력", await File.ReadAllTextAsync(output));
        Assert.Empty(Directory.EnumerateDirectories(root));
        using (File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    private sealed class CancelProgress(CancellationTokenSource token) : IProgress<FfmpegProgress>
    {
        // 실제 첫 프레임 이후 취소하여 시작 전 취소와 다른 정리 경로를 확인합니다.
        public void Report(FfmpegProgress value) { if (value.Percentage > 10) token.Cancel(); }
    }

    // 검사가 만든 고유 폴더만 정리합니다.
    public void Dispose() => Directory.Delete(root, true);
}
