using System.ComponentModel;
using System.Diagnostics;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegEncoderCapabilities(
    bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding,
    IReadOnlySet<RealtimeRecordingEncoderKind> SupportedEncoders);

public sealed class FfmpegEncoderCapabilityProbe
{
    private const string EncodersArguments = "-hide_banner -encoders";
    private const string MediaFoundationHardwareDryRunArguments =
        "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_mf -hw_encoding 1 -f null -";

    private static readonly CandidateEncoder[] CandidateEncoders =
    [
        new("h264_mf", RealtimeRecordingEncoderKind.MediaFoundationH264,
            "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_mf -f null -"),
        new("h264_nvenc", RealtimeRecordingEncoderKind.NvidiaH264,
            "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_nvenc -preset p4 -rc vbr -cq 23 -f null -"),
        new("h264_qsv", RealtimeRecordingEncoderKind.IntelQuickSyncH264,
            "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_qsv -preset medium -scenario gamestreaming -b:v 4000000 -maxrate 8000000 -f null -"),
        new("h264_amf", RealtimeRecordingEncoderKind.AmdH264,
            "-hide_banner -f lavfi -i testsrc2=size=128x128:rate=1 -frames:v 1 -vf format=nv12 -c:v h264_amf -usage high_quality -rc vbr_peak -f null -")
    ];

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

        if (encoders.ExitCode != 0)
        {
            return new FfmpegEncoderCapabilities(
                SupportsH264MediaFoundation: false,
                SupportsHardwareEncoding: false,
                SupportedEncoders: new HashSet<RealtimeRecordingEncoderKind>());
        }

        var supportedEncoders = new HashSet<RealtimeRecordingEncoderKind>();
        foreach (var candidate in CandidateEncoders)
        {
            if (!ContainsEncoder(encoders.Output, candidate.FfmpegName))
            {
                continue;
            }

            var dryRun = await _runner.RunAsync(
                ffmpegPath,
                candidate.DryRunArguments,
                cancellationToken).ConfigureAwait(false);
            if (dryRun.ExitCode == 0)
            {
                supportedEncoders.Add(candidate.Kind);
            }
        }

        var supportsMediaFoundationHardwareEncoding = false;
        if (ContainsEncoder(encoders.Output, "h264_mf"))
        {
            var hardwareDryRun = await _runner.RunAsync(
                ffmpegPath,
                MediaFoundationHardwareDryRunArguments,
                cancellationToken).ConfigureAwait(false);
            supportsMediaFoundationHardwareEncoding = hardwareDryRun.ExitCode == 0;
            if (supportsMediaFoundationHardwareEncoding)
            {
                supportedEncoders.Add(RealtimeRecordingEncoderKind.MediaFoundationH264);
            }
        }

        return new FfmpegEncoderCapabilities(
            SupportsH264MediaFoundation: supportedEncoders.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264),
            SupportsHardwareEncoding: supportsMediaFoundationHardwareEncoding,
            SupportedEncoders: supportedEncoders);
    }

    private static bool ContainsEncoder(string output, string encoderName)
    {
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var column in columns)
            {
                if (string.Equals(column, encoderName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed record CandidateEncoder(
        string FfmpegName,
        RealtimeRecordingEncoderKind Kind,
        string DryRunArguments);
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
