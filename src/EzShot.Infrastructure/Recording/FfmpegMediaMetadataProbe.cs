using System.ComponentModel;
using System.Diagnostics;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegMediaMetadataProbe
{
    private readonly string _ffmpegPath;
    private readonly IFfmpegMediaMetadataProbeRunner _runner;

    public FfmpegMediaMetadataProbe(string ffmpegPath)
        : this(ffmpegPath, new FfmpegMediaMetadataProbeProcessRunner())
    {
    }

    internal FfmpegMediaMetadataProbe(string ffmpegPath, IFfmpegMediaMetadataProbeRunner runner)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<FfmpegMediaMetadata> ReadAsync(
        string inputPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("영상 파일 경로는 비어 있을 수 없습니다.", nameof(inputPath));
        }

        if (!string.Equals(Path.GetExtension(inputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("MP4 파일만 편집할 수 있습니다.", nameof(inputPath));
        }

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("영상 파일을 찾을 수 없습니다.", inputPath);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var result = await _runner.RunAsync(
            _ffmpegPath,
            $"-hide_banner -i {Quote(inputPath)}",
            cancellationToken).ConfigureAwait(false);

        return FfmpegMediaMetadataParser.Parse(result.Output);
    }

    // 보관소 등록 전에 녹화 MKV의 실제 길이와 스트림 정보를 확인합니다.
    public async Task<FfmpegMediaMetadata> ReadRecordingAsync(string inputPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (!string.Equals(Path.GetExtension(inputPath), ".mkv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("녹화 MKV 파일이 필요합니다.", nameof(inputPath));
        if (!File.Exists(inputPath)) throw new FileNotFoundException("녹화 원본을 찾을 수 없습니다.", inputPath);
        cancellationToken.ThrowIfCancellationRequested();
        var result = await _runner.RunAsync(_ffmpegPath, $"-hide_banner -i {Quote(inputPath)}", cancellationToken).ConfigureAwait(false);
        return FfmpegMediaMetadataParser.Parse(result.Output);
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}

internal interface IFfmpegMediaMetadataProbeRunner
{
    Task<FfmpegMediaMetadataProbeResult> RunAsync(
        string ffmpegPath,
        string arguments,
        CancellationToken cancellationToken);
}

internal sealed record FfmpegMediaMetadataProbeResult(int ExitCode, string Output);

internal sealed class FfmpegMediaMetadataProbeProcessRunner : IFfmpegMediaMetadataProbeRunner
{
    public async Task<FfmpegMediaMetadataProbeResult> RunAsync(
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
                ?? throw new InvalidOperationException("FFmpeg 메타데이터 확인 프로세스를 시작하지 못했습니다.");

            try
            {
                var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var output = string.Concat(
                    await standardOutputTask.ConfigureAwait(false),
                    Environment.NewLine,
                    await standardErrorTask.ConfigureAwait(false));

                return new FfmpegMediaMetadataProbeResult(process.ExitCode, output);
            }
            catch (OperationCanceledException) when (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception) when (process.HasExited)
                {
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
