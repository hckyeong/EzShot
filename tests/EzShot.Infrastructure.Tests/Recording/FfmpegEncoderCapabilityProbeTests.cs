using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegEncoderCapabilityProbeTests
{
    [Fact]
    public async Task DetectAsync_Returns_Hardware_When_H264_Mf_And_Hardware_DryRun_Succeed()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V....D h264_mf H264 via MediaFoundation",
            hardwareExitCode: 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.True(result.SupportsH264MediaFoundation);
        Assert.True(result.SupportsHardwareEncoding);
        Assert.Contains("-encoders", runner.Commands[0].Arguments);
        Assert.Contains("-hw_encoding 1", runner.Commands[1].Arguments);
    }

    [Fact]
    public async Task DetectAsync_Returns_Software_When_Hardware_DryRun_Fails()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V....D h264_mf H264 via MediaFoundation",
            hardwareExitCode: 1);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.True(result.SupportsH264MediaFoundation);
        Assert.False(result.SupportsHardwareEncoding);
    }

    [Fact]
    public async Task DetectAsync_Returns_Unsupported_When_H264_Mf_Is_Missing()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V....D mpeg4 MPEG-4 part 2",
            hardwareExitCode: 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.False(result.SupportsH264MediaFoundation);
        Assert.False(result.SupportsHardwareEncoding);
        Assert.Single(runner.Commands);
    }

    private sealed class FakeProbeRunner : IFfmpegEncoderProbeRunner
    {
        private readonly int _encodersExitCode;
        private readonly string _encodersOutput;
        private readonly int _hardwareExitCode;

        public FakeProbeRunner(int encodersExitCode, string encodersOutput, int hardwareExitCode)
        {
            _encodersExitCode = encodersExitCode;
            _encodersOutput = encodersOutput;
            _hardwareExitCode = hardwareExitCode;
        }

        public List<FfmpegEncoderProbeCommand> Commands { get; } = [];

        public Task<FfmpegEncoderProbeResult> RunAsync(
            string ffmpegPath,
            string arguments,
            CancellationToken cancellationToken)
        {
            Commands.Add(new FfmpegEncoderProbeCommand(ffmpegPath, arguments));

            if (arguments.Contains("-encoders", StringComparison.Ordinal))
            {
                return Task.FromResult(new FfmpegEncoderProbeResult(_encodersExitCode, _encodersOutput));
            }

            return Task.FromResult(new FfmpegEncoderProbeResult(_hardwareExitCode, string.Empty));
        }
    }

    private sealed record FfmpegEncoderProbeCommand(string FfmpegPath, string Arguments);
}
