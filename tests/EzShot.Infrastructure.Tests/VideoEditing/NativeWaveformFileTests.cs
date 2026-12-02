using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Tests.Reference;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeWaveformFileTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-wave-file-" + Guid.NewGuid().ToString("N"));

    // 실제 원본·캐시·비교 결과를 사용자 파일과 분리합니다.
    public NativeWaveformFileTests() => Directory.CreateDirectory(root);

    // 압축 오디오의 표본 좌표·후행 무음과 실제 서비스 연결을 전체 해독 후 자른 기준과 비교합니다.
    [Theory]
    [InlineData("mp4", "aac")]
    [InlineData("mkv", "aac")]
    [InlineData("mkv", "flac")]
    public async Task EmbeddedAudioMatchesReferenceAndUsesNativeService(string extension, string codec)
    {
        var audio = WriteWave(2); var source = Path.Combine(root, "video." + extension);
        await NativeMp4WriterTests.Reference(["-i", audio, "-f", "lavfi", "-i", "color=s=128x96:r=10:d=1.5",
            "-map", "1:v:0", "-map", "0:a:0", "-c:v", "h264_mf", "-hw_encoding", "0", "-c:a", codec, source]);
        var asset = new VideoAsset { VideoPath = source, Name = "내장 오디오", Width = 128, Height = 96,
            Duration = TimeSpan.FromSeconds(1.5), FrameRateNumerator = 10, AudioKind = VideoAudioKind.Embedded };
        foreach (var (start, end) in new[] { (0d, .15), (.35, .52), (1.2, 1.5) })
        {
            // MKV 입력 탐색은 AAC 한 프레임을 건너뛰므로 파형의 기준은 실제 재생 표본 좌표입니다.
            var args = new[] { "-i", source, "-map", "0:a:0", "-vn", "-af",
                $"atrim=start_sample={Math.Round(start * 48000)},asetpts=PTS-STARTPTS,apad,atrim=end_sample={Math.Round((end - start) * 48000)}",
                "-c:a", "pcm_f32le", Path.Combine(root, "expected-" + start + ".wav") };
            await NativeMp4WriterTests.Reference(args);
            var expected = new List<(long Index, ManagedWaveformReference.WaveAccumulator Value)>();
            using (var stream = File.OpenRead(args[^1]))
                await ManagedWaveformReference.AggregateDetailedWaveformAsync(stream, .001, (i, v) => expected.Add((i, v)), default);
            var actual = new List<NativeWaveformRecord>();
            await NativeWaveform.AnalyzeFileAsync(source, start, end, 0, .001, records => actual.AddRange(records.ToArray()));
            Assert.Equal(expected.Count, actual.Count);
            for (var i = 0; i < actual.Count; i++)
            {
                Assert.Equal(expected[i].Index, actual[i].Index); Assert.Equal(expected[i].Value.Count, actual[i].Count);
                var tolerance = codec == "flac" ? .000001 : .015;
                Assert.True(Math.Abs(expected[i].Value.Minimum - actual[i].Minimum) <= tolerance &&
                    Math.Abs(expected[i].Value.Maximum - actual[i].Maximum) <= tolerance,
                    $"구간 {start}~{end}, 열 {i}, 기준 {expected[i].Value.Minimum}/{expected[i].Value.Maximum}, 실제 {actual[i].Minimum}/{actual[i].Maximum}");
            }
        }
        var cache = Path.Combine(root, "cache");
        var service = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), cache);
        var request = new EzShot.Core.VideoEditing.VideoWaveformRequest(asset.Id, .2, .3, 200, true);
        var slice = await service.GetWaveformSliceAsync(asset, request);
        Assert.Contains(slice.Bins, bin => bin.Maximum > .2f && bin.Minimum < -.2f);
        var tiled = await service.GetWaveformSliceAsync(asset, new(asset.Id, 0, 1.5, 100, true));
        Assert.Equal(tiled.Bins, (await service.GetWaveformSliceAsync(asset, tiled.Request)).Bins);
        Assert.DoesNotContain(Directory.GetFiles(cache), path => path.EndsWith(".pending"));
    }

    // 요약은 모노 혼합·절댓값·1kHz 축소와 양수·음수 지연을 기존 방식과 비교합니다.
    [Theory]
    [InlineData(1, 0d)]
    [InlineData(2, .023)]
    [InlineData(6, -.027)]
    public async Task SummaryPreservesChannelMixAndTiming(int channels, double offset)
    {
        var source = WriteWave(channels);
        var asset = new VideoAsset { VideoPath = source, AudioPath = source + ".audio.wav", AudioKind = VideoAudioKind.Sidecar,
            AudioOffset = TimeSpan.FromSeconds(offset), Duration = TimeSpan.FromSeconds(1.5), Name = "요약", Width = 128, Height = 96, FrameRateNumerator = 10 };
        File.Copy(source, asset.AudioPath);
        var args = EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildWaveformArguments(asset).ToArray(); args[^1] = Path.Combine(root, "expected.raw");
        await NativeMp4WriterTests.Reference(args);
        float[] expected;
        using (var stream = File.OpenRead(args[^1])) expected = await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateWaveformAsync(stream, asset.Duration, default);
        var service = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), Path.Combine(root, "cache"));
        var actual = await service.GetWaveformAsync(asset, 1024);
        Assert.Equal(expected.Length, actual.Length);
        Assert.True(expected.Zip(actual, (a, b) => Math.Abs(a - b)).Max() < .015, "요약 파형의 진폭 또는 시간 배치가 다릅니다.");
        Assert.Equal(actual, await service.GetWaveformAsync(asset, 1024));
    }

    // 압축 읽기 중 취소와 관리 콜백 예외에서 원본·작업자 수명이 모두 반환됩니다.
    [Fact]
    public async Task CancellationAndCallbackFailureReleaseCompressedSource()
    {
        var audio = WriteWave(2); var source = Path.Combine(root, "source.m4a");
        await NativeMp4WriterTests.Reference(["-i", audio, "-c:a", "aac", source]);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeWaveform.AnalyzeFileAsync(source, 0, 1.5, 0, .001,
            _ => cancel.Cancel(), cancel.Token));
        await Assert.ThrowsAsync<IOException>(() => NativeWaveform.AnalyzeFileAsync(source, 0, 1.5, 0, .001,
            _ => throw new IOException("검사 콜백 실패")));
        await NativeWaveform.AnalyzeFileAsync(source, 0, .02, 0, .001, _ => { });
        using var exclusive = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    // 기존 WAV 읽기 상한인 768kHz도 요약 분석에서 낮은 해상도로 거절하지 않습니다.
    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    public async Task SummaryAcceptsHighRatePcm(int milliseconds)
    {
        var path = Path.Combine(root, "high-rate.wav"); const int rate = 768000;
        var frames = rate * milliseconds / 1000;
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write("RIFF"u8); writer.Write(36 + frames * 4); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)3); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 4);
            writer.Write((short)4); writer.Write((short)32); writer.Write("data"u8); writer.Write(frames * 4);
            for (var frame = 0; frame < frames; frame++) writer.Write(.25f);
        }
        var values = new List<NativeWaveformRecord>();
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        await NativeWaveform.AnalyzeSummaryFileAsync(path, duration.TotalSeconds, 0, records => values.AddRange(records.ToArray()));
        var raw = Path.Combine(root, "high-rate-reference.raw");
        await NativeMp4WriterTests.Reference(["-i", path, "-af", "aformat=channel_layouts=mono,aeval=abs(val(0)),aresample=1000",
            "-c:a", "pcm_f32le", "-f", "f32le", raw]);
        using var reference = File.OpenRead(raw);
        var expected = await NativeWaveformAggregation.AggregateWaveformAsync(reference, duration, default);
        Assert.Equal(1024, values.Count);
        Assert.True(values.Select(value => value.Maximum).Zip(expected, (a, b) => Math.Abs(a - b)).Max() < .00001);
    }

    // 서로 다른 채널 위상과 고주파를 포함한 짧은 원본을 Rust WAV 기록기로 생성합니다.
    private string WriteWave(int channels)
    {
        var path = Path.Combine(root, "audio.wav"); var samples = new float[48000 * 5 / 4 * channels];
        for (int frame = 4800; frame < 48000; frame++) for (int channel = 0; channel < channels; channel++)
            samples[frame * channels + channel] = (float)(.3 * Math.Sin(frame * (channel + 1) * 2 * Math.PI * 440 / 48000)
                + .1 * Math.Sin(frame * 2 * Math.PI * 8300 / 48000));
        using var writer = new NativePcmWaveWriter(path, 48000, channels, channels == 1 ? 4u : channels == 2 ? 3u : 63u, true);
        writer.Write(samples); writer.Finish(); return path;
    }

    // 이 검사에서 생성한 폴더만 제거합니다.
    public void Dispose() => Directory.Delete(root, true);
}
