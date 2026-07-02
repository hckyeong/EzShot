using System.ComponentModel;
using System.Diagnostics;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegEncoderCapabilities(
    bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding);

public sealed class FfmpegEncoderCapabilityProbe
{
    private const string EncodersArguments = "-hide_banner -encoders";
    private const string HardwareDryRunArguments =
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_mf -hw_encoding 1 -f null -";

    private readonly IFfmpegEncoderProbeRunner _runner;

    public FfmpegEncoderCapabilityProbe()
        : this(new FfmpegEncoderProbeProcessRunner())
    {
    }

    internal FfmpegEncoderCapabilityProbe(IFfmpegEncoderProbeRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<FfmpegEncoderCapabilities> DetectAsync(
        string ffmpegPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        var encoders = await _runner.RunAsync(
            ffmpegPath,
            EncodersArguments,
            cancellationToken).ConfigureAwait(false);

        if (encoders.ExitCode != 0
            || !encoders.Output.Contains("h264_mf", StringComparison.OrdinalIgnoreCase))
        {
            return new FfmpegEncoderCapabilities(
                SupportsH264MediaFoundation: false,
                SupportsHardwareEncoding: false);
        }

        var hardwareDryRun = await _runner.RunAsync(
            ffmpegPath,
            HardwareDryRunArguments,
            cancellationToken).ConfigureAwait(false);

        return new FfmpegEncoderCapabilities(
            SupportsH264MediaFoundation: true,
            SupportsHardwareEncoding: hardwareDryRun.ExitCode == 0);
    }
}

internal interface IFfmpegEncoderProbeRunner
{
    Task<FfmpegEncoderProbeResult> RunAsync(
        string ffmpegPath,
        string arguments,
        CancellationToken cancellationToken);
}

internal sealed record FfmpegEncoderProbeResult(int ExitCode, string Output);

internal sealed class FfmpegEncoderProbeProcessRunner : IFfmpegEncoderProbeRunner
{
    public async Task<FfmpegEncoderProbeResult> RunAsync(
        string ffmpegPath,
        string arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("FFmpeg 인코더 확인 프로세스를 시작하지 못했습니다.");

            try
            {
                var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var output = string.Concat(
                    await standardOutputTask.ConfigureAwait(false),
                    Environment.NewLine,
                    await standardErrorTask.ConfigureAwait(false));

                return new FfmpegEncoderProbeResult(process.ExitCode, output);
            }
            catch (OperationCanceledException) when (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // 취소 처리 중 프로세스가 먼저 끝난 경우에는 정리할 대상이 없습니다.
                }

                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾거나 시작하지 못했습니다.", ex);
        }
    }
}
