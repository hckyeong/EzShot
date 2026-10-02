using System.Text.RegularExpressions;
using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegEncoderCapabilityProbeTests
{
    // 목록 조회는 실제 후보 인코딩이나 MF 하드웨어 검사를 수행하지 않습니다.
    [Fact]
    public async Task ReadAvailable_OnlyReadsEncoderList()
    {
        var runner = new FakeRunner();
        var result = await new FfmpegEncoderCapabilityProbe(runner).DetectAsync("ffmpeg", default);
        Assert.Equal(4, result.SupportedEncoders.Count);
        Assert.False(result.SupportsHardwareEncoding);
        Assert.Single(runner.Commands);
    }

    // 정상 파일 외에도 크기·길이·디코딩 프레임을 요구합니다.
    [Theory]
    [InlineData(0, true, true, true)]
    [InlineData(1, true, true, false)]
    [InlineData(0, false, true, false)]
    [InlineData(0, true, false, false)]
    public async Task Validate_RequiresDecodedFrames(int decodeExit, bool frames, bool duration, bool expected)
    {
        var runner = new FakeRunner { DecodeExit = decodeExit, Frames = frames, Duration = duration };
        var result = await new FfmpegEncoderCapabilityProbe(runner).ValidateAsync("ffmpeg", new ScreenRect(0, 0, 1919, 1079),
            RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(new ScreenRect(0, 0, 1919, 1079), 60,
                RecordingQualityProfile.Standard, RealtimeRecordingEncoderKind.NvidiaH264), default);
        Assert.Equal(expected, result.Success);
        Assert.False(File.Exists(runner.OutputPath));
        Assert.Contains(runner.Commands, command => command.Contains("-xerror"));
    }

    // 사용자 취소를 후보 실패로 바꾸지 않습니다.
    [Fact]
    public async Task Validate_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FfmpegEncoderCapabilityProbe(new FakeRunner())
            .ValidateAsync("ffmpeg", new ScreenRect(0, 0, 100, 100),
                RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(new ScreenRect(0, 0, 100, 100), 30,
                    RecordingQualityProfile.Standard, RealtimeRecordingEncoderKind.NvidiaH264), cancellation.Token));
    }

    // 저장 단계의 환경 오류와 인코더 오류를 구분합니다.
    [Theory]
    [InlineData("Permission denied", RecordingEncoderProbeFailureKind.CommonEnvironment)]
    [InlineData("No capable devices found", RecordingEncoderProbeFailureKind.EncoderUnavailable)]
    public async Task Validate_ClassifiesEncodeFailure(string error, RecordingEncoderProbeFailureKind expected)
    {
        var result = await new FfmpegEncoderCapabilityProbe(new FakeRunner { EncodeError = error }).ValidateAsync("ffmpeg",
            new ScreenRect(0, 0, 100, 100), RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(new ScreenRect(0, 0, 100, 100),
                30, RecordingQualityProfile.Standard, RealtimeRecordingEncoderKind.NvidiaH264), default);
        Assert.Equal(expected, result.FailureKind);
    }

    // 제한 시간 초과와 실제 파일 미생성을 후보 검사 실패로 분류합니다.
    [Theory]
    [InlineData(true, RecordingEncoderProbeFailureKind.Timeout)]
    [InlineData(false, RecordingEncoderProbeFailureKind.InvalidOutput)]
    public async Task Validate_RejectsTimeoutOrMissingFile(bool timeout, RecordingEncoderProbeFailureKind expected)
    {
        var result = await new FfmpegEncoderCapabilityProbe(new FakeRunner { Timeout = timeout, WriteOutput = false })
            .ValidateAsync("ffmpeg", new ScreenRect(0, 0, 100, 100),
                RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(new ScreenRect(0, 0, 100, 100), 30,
                    RecordingQualityProfile.Standard, RealtimeRecordingEncoderKind.NvidiaH264), default);
        Assert.Equal(expected, result.FailureKind);
    }

    private sealed class FakeRunner : IFfmpegEncoderProbeRunner
    {
        public List<string> Commands { get; } = [];
        public bool Timeout { get; init; }
        public bool WriteOutput { get; init; } = true;
        public int DecodeExit { get; init; }
        public bool Frames { get; init; } = true;
        public bool Duration { get; init; } = true;
        public string? EncodeError { get; init; }
        public string? OutputPath { get; private set; }

        // 인코딩 출력 파일과 디코딩 결과를 재현합니다.
        public Task<FfmpegEncoderProbeResult> RunAsync(string path, string arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commands.Add(arguments);
            if (Timeout) throw new OperationCanceledException();
            if (arguments.Contains("-encoders")) return Task.FromResult(new FfmpegEncoderProbeResult(0,
                " V....D h264_nvenc NVIDIA\n V....D h264_amf AMD\n V....D h264_qsv Intel\n V....D h264_mf MF\n"));
            if (arguments.Contains("-f matroska"))
            {
                OutputPath = arguments.Split('"')[^2];
                if (EncodeError != null) return Task.FromResult(new FfmpegEncoderProbeResult(1, EncodeError));
                if (WriteOutput) File.WriteAllText(OutputPath, "검사 파일");
                return Task.FromResult(new FfmpegEncoderProbeResult(0, ""));
            }
            return Task.FromResult(new FfmpegEncoderProbeResult(DecodeExit,
                "#dimensions 0: 1920x1080\nDuration: 00:00:" + (Duration ? "00.50" : "00.00") + "\n" +
                (Frames ? "0, 0, 0, 1, 100, 0123456789abcdef0123456789abcdef\n" : "")));
        }
    }
}
