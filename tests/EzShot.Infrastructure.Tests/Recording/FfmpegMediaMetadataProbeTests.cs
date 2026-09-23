using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegMediaMetadataProbeTests
{
    [Fact]
    public async Task ReadAsync_Runs_Ffmpeg_Input_Probe_And_Returns_Metadata()
    {
        var inputPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        await File.WriteAllBytesAsync(inputPath, [], CancellationToken.None);

        try
        {
            var runner = new FakeMetadataProbeRunner("""
Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'sample.mp4':
  Duration: 00:00:05.00, start: 0.000000, bitrate: 1000 kb/s
  Stream #0:0: Video: h264, yuv420p, 640x360, 30 fps, 30 tbr, 15360 tbn
  Stream #0:1: Audio: aac, 48000 Hz, stereo
""");
            var probe = new FfmpegMediaMetadataProbe("ffmpeg.exe", runner);

            var metadata = await probe.ReadAsync(inputPath, CancellationToken.None);

            Assert.Equal("ffmpeg.exe", runner.FfmpegPath);
            Assert.Equal($"-hide_banner -i \"{inputPath}\"", runner.Arguments);
            Assert.Equal(TimeSpan.FromSeconds(5), metadata.Duration);
            Assert.Equal(640, metadata.Width);
            Assert.Equal(360, metadata.Height);
            Assert.Equal(30, metadata.FrameRate);
            Assert.True(metadata.HasAudio);
        }
        finally
        {
            File.Delete(inputPath);
        }
    }

    [Fact]
    public async Task ReadAsync_Rejects_NonMp4_File()
    {
        var probe = new FfmpegMediaMetadataProbe("ffmpeg.exe", new FakeMetadataProbeRunner(string.Empty));

        await Assert.ThrowsAsync<ArgumentException>(
            () => probe.ReadAsync(@"C:\Videos\sample.mov", CancellationToken.None));
    }

    [Fact]
    public async Task ReadAsync_Rejects_Missing_Input_File()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        var probe = new FfmpegMediaMetadataProbe("ffmpeg.exe", new FakeMetadataProbeRunner(string.Empty));

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => probe.ReadAsync(missingPath, CancellationToken.None));
    }

    [Fact]
    // 녹화 보관에는 벽시계 대신 실제 MKV 스트림의 길이를 사용합니다.
    public async Task ReadRecordingAsync_Uses_Recorded_Stream_Duration()
    {
        var input = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(input, []);
        try
        {
            var runner = new FakeMetadataProbeRunner("Duration: 00:00:03.47, start: 0.000000\n  Stream #0:0: Video: h264, yuv420p, 640x360, 30 fps, 30 tbr");
            var result = await new FfmpegMediaMetadataProbe("ffmpeg.exe", runner).ReadRecordingAsync(input, CancellationToken.None);
            Assert.Equal(TimeSpan.FromSeconds(3.47), result.Duration);
            Assert.False(result.HasAudio);
            Assert.Contains(input, runner.Arguments);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new FfmpegMediaMetadataProbe("ffmpeg.exe", runner).ReadRecordingAsync(input, cancellation.Token));
        }
        finally { File.Delete(input); }
    }

    private sealed class FakeMetadataProbeRunner : IFfmpegMediaMetadataProbeRunner
    {
        private readonly string _output;

        public FakeMetadataProbeRunner(string output)
        {
            _output = output;
        }

        public string FfmpegPath { get; private set; } = string.Empty;

        public string Arguments { get; private set; } = string.Empty;

        public Task<FfmpegMediaMetadataProbeResult> RunAsync(
            string ffmpegPath,
            string arguments,
            CancellationToken cancellationToken)
        {
            FfmpegPath = ffmpegPath;
            Arguments = arguments;
            return Task.FromResult(new FfmpegMediaMetadataProbeResult(1, _output));
        }
    }
}
