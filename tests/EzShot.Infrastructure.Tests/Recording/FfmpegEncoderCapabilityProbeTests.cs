using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegEncoderCapabilityProbeTests
{
    [Fact]
    public async Task DetectAsync_Returns_MediaFoundation_Hardware_Flag_When_HwEncoding_DryRun_Succeeds()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V....D h264_mf H264 via MediaFoundation",
            hardwareExitCode: 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.True(result.SupportsH264MediaFoundation);
        Assert.True(result.SupportsHardwareEncoding);
        Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, result.SupportedEncoders);
        Assert.Contains("-encoders", runner.Commands[0].Arguments);
        Assert.Contains(runner.Commands, command => command.Arguments.Contains("-hw_encoding 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DetectAsync_Keeps_MediaFoundation_Hardware_Flag_False_When_HwEncoding_DryRun_Fails()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V....D h264_mf H264 via MediaFoundation",
            hardwareExitCode: 1);
        runner.SetDryRunExitCode("h264_mf", 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.True(result.SupportsH264MediaFoundation);
        Assert.False(result.SupportsHardwareEncoding);
        Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, result.SupportedEncoders);
    }

    [Fact]
    public async Task DetectAsync_Keeps_Hardware_Flag_For_MediaFoundation_HwEncoding_Only()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: """
             V....D h264_mf H264 via MediaFoundation
             V....D h264_nvenc NVIDIA NVENC H.264 encoder
            """,
            hardwareExitCode: 1);
        runner.SetDryRunExitCode("h264_mf", 0);
        runner.SetDryRunExitCode("h264_nvenc", 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, result.SupportedEncoders);
        Assert.Contains(RealtimeRecordingEncoderKind.NvidiaH264, result.SupportedEncoders);
        Assert.True(result.SupportsH264MediaFoundation);
        Assert.False(result.SupportsHardwareEncoding);
        Assert.Contains(runner.Commands, command => command.Arguments.Contains("-c:v h264_nvenc", StringComparison.Ordinal));
        Assert.Contains(runner.Commands, command => command.Arguments.Contains("-hw_encoding 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DetectAsync_Returns_All_DryRun_Successful_H264_Encoders()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: """
             V....D h264_mf H264 via MediaFoundation
             V....D h264_nvenc NVIDIA NVENC H.264 encoder
             V..... h264_qsv H.264 Intel Quick Sync Video
             V....D h264_amf AMD AMF H.264 Encoder
            """,
            hardwareExitCode: 0);
        runner.SetDryRunExitCode("h264_mf", 0);
        runner.SetDryRunExitCode("h264_nvenc", 0);
        runner.SetDryRunExitCode("h264_qsv", 1);
        runner.SetDryRunExitCode("h264_amf", 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264, result.SupportedEncoders);
        Assert.Contains(RealtimeRecordingEncoderKind.NvidiaH264, result.SupportedEncoders);
        Assert.DoesNotContain(RealtimeRecordingEncoderKind.IntelQuickSyncH264, result.SupportedEncoders);
        Assert.Contains(RealtimeRecordingEncoderKind.AmdH264, result.SupportedEncoders);
        Assert.True(result.SupportsH264MediaFoundation);
        Assert.True(result.SupportsHardwareEncoding);
    }

    [Fact]
    public async Task DetectAsync_Uses_Qsv_DryRun_That_Matches_PeakConstrained_Vbr_Runtime_Arguments()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 0,
            encodersOutput: " V..... h264_qsv H.264 Intel Quick Sync Video",
            hardwareExitCode: 0);
        runner.SetDryRunExitCode("h264_qsv", 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        var command = Assert.Single(
            runner.Commands.Where(command => command.Arguments.Contains("-c:v h264_qsv", StringComparison.Ordinal)));
        Assert.Contains("-scenario gamestreaming", command.Arguments);
        Assert.Contains("-b:v 4000000", command.Arguments);
        Assert.Contains("-maxrate 8000000", command.Arguments);
        Assert.DoesNotContain("-global_quality", command.Arguments);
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
        Assert.Empty(result.SupportedEncoders);
        Assert.Single(runner.Commands);
    }

    [Fact]
    public async Task DetectAsync_Returns_Unsupported_When_Encoders_Command_Fails()
    {
        var runner = new FakeProbeRunner(
            encodersExitCode: 1,
            encodersOutput: string.Empty,
            hardwareExitCode: 0);
        var probe = new FfmpegEncoderCapabilityProbe(runner);

        var result = await probe.DetectAsync("ffmpeg.exe", CancellationToken.None);

        Assert.False(result.SupportsH264MediaFoundation);
        Assert.False(result.SupportsHardwareEncoding);
        Assert.Empty(result.SupportedEncoders);
        Assert.Single(runner.Commands);
    }

    private sealed class FakeProbeRunner : IFfmpegEncoderProbeRunner
    {
        private readonly int _encodersExitCode;
        private readonly string _encodersOutput;
        private readonly int _hardwareExitCode;
        private readonly Dictionary<string, int> _dryRunExitCodes = new(StringComparer.OrdinalIgnoreCase);

        public FakeProbeRunner(int encodersExitCode, string encodersOutput, int hardwareExitCode)
        {
            _encodersExitCode = encodersExitCode;
            _encodersOutput = encodersOutput;
            _hardwareExitCode = hardwareExitCode;
        }

        public List<FfmpegEncoderProbeCommand> Commands { get; } = [];

        public void SetDryRunExitCode(string encoderName, int exitCode)
        {
            _dryRunExitCodes[encoderName] = exitCode;
        }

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

            if (arguments.Contains("-hw_encoding 1", StringComparison.Ordinal))
            {
                return Task.FromResult(new FfmpegEncoderProbeResult(_hardwareExitCode, string.Empty));
            }

            foreach (var pair in _dryRunExitCodes)
            {
                if (arguments.Contains(pair.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new FfmpegEncoderProbeResult(pair.Value, string.Empty));
                }
            }

            return Task.FromResult(new FfmpegEncoderProbeResult(_hardwareExitCode, string.Empty));
        }
    }

    private sealed record FfmpegEncoderProbeCommand(string FfmpegPath, string Arguments);
}
