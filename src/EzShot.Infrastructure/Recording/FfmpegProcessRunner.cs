using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegProcessRunner : IRecordingProcessRunner
{
    private readonly string _ffmpegPath;

    public FfmpegProcessRunner(string ffmpegPath)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
    }

    public async Task RunAsync(string arguments, CancellationToken cancellationToken)
    {
        await RunAsync(arguments, TimeSpan.Zero, progress: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task RunAsync(
        string arguments,
        TimeSpan totalDuration,
        IProgress<FfmpegProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            throw new ArgumentException("FFmpeg 실행 인수는 비어 있을 수 없습니다.", nameof(arguments));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("FFmpeg 프로세스를 시작하지 못했습니다.");

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = ReadStandardErrorAsync(
            process.StandardError,
            totalDuration,
            progress,
            cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(standardOutputTask, standardErrorTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            KillProcessTree(process);
            await WaitForExitAfterKillAsync(process).ConfigureAwait(false);
            await DrainOutputReadersAsync(standardOutputTask, standardErrorTask).ConfigureAwait(false);
            throw;
        }

        if (process.ExitCode != 0)
        {
            var error = standardErrorTask.Result.Trim();
            throw new InvalidOperationException(BuildFailureMessage(process.ExitCode, error));
        }

        ReportCompleted(totalDuration, progress);
    }

    private static async Task<string> ReadStandardErrorAsync(
        StreamReader reader,
        TimeSpan totalDuration,
        IProgress<FfmpegProgress>? progress,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            builder.Append(line);
            if (progress is not null
                && FfmpegProgressParser.TryParse(line, totalDuration, out var parsedProgress))
            {
                progress.Report(parsedProgress);
            }
        }

        return builder.ToString();
    }

    private static void ReportCompleted(TimeSpan totalDuration, IProgress<FfmpegProgress>? progress)
    {
        if (progress is null || totalDuration <= TimeSpan.Zero)
        {
            return;
        }

        progress.Report(new FfmpegProgress(totalDuration, 100d));
    }

    private static string BuildFailureMessage(int exitCode, string standardError)
    {
        var message = $"FFmpeg 실행이 종료 코드 {exitCode}(으)로 실패했습니다.";

        if (string.IsNullOrWhiteSpace(standardError))
        {
            return message;
        }

        return $"{message}{Environment.NewLine}{standardError}";
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 프로세스가 이미 종료된 경우에는 추가 정리가 필요하지 않습니다.
        }
        catch (Win32Exception) when (process.HasExited)
        {
            // 종료 경합으로 인해 Kill 호출이 실패했지만 이미 종료된 경우입니다.
        }
    }

    private static async Task WaitForExitAfterKillAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // 프로세스가 이미 종료되었거나 연결이 끊긴 경우입니다.
        }
    }

    private static async Task DrainOutputReadersAsync(Task<string> standardOutputTask, Task<string> standardErrorTask)
    {
        try
        {
            await Task.WhenAll(standardOutputTask, standardErrorTask).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 취소 정리 중 프로세스 리소스가 먼저 정리된 경우입니다.
        }
        catch (InvalidOperationException)
        {
            // 취소 정리 중 스트림이 먼저 닫힌 경우입니다.
        }
        catch (IOException)
        {
            // 취소 정리 중 파이프가 닫힌 경우입니다.
        }
    }
}
