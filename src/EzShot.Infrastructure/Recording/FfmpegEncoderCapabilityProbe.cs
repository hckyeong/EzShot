using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegEncoderCapabilities(bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding, IReadOnlySet<RealtimeRecordingEncoderKind> SupportedEncoders);

public enum RecordingEncoderProbeFailureKind { None, EncoderUnavailable, CommonEnvironment, Timeout, InvalidOutput }
public sealed record RecordingEncoderProbeResult(bool Success, RecordingEncoderProbeFailureKind FailureKind,
    int? ExitCode, string Output, string Stage);

public sealed class FfmpegEncoderCapabilityProbe
{
    private readonly IFfmpegEncoderProbeRunner _runner;
    private static readonly string ProbeRoot = Path.Combine(Path.GetTempPath(), "EzShot", "EncoderProbes");
    private const string Marker = "ezshot-encoder-probe-v1";

    // 창 없는 FFmpeg 실행기를 준비합니다.
    public FfmpegEncoderCapabilityProbe() : this(new FfmpegEncoderProbeProcessRunner()) { }

    // 검사 실행기를 주입하여 실패와 취소를 검증할 수 있게 합니다.
    internal FfmpegEncoderCapabilityProbe(IFfmpegEncoderProbeRunner runner)
    { _runner = runner ?? throw new ArgumentNullException(nameof(runner)); }

    // 이전 호출 계약을 유지하되 작은 영상 검사로 후보를 제외하지 않습니다.
    public async Task<FfmpegEncoderCapabilities> DetectAsync(string ffmpegPath, CancellationToken cancellationToken)
    {
        var available = await ReadAvailableEncodersAsync(ffmpegPath, cancellationToken).ConfigureAwait(false);
        return new(available.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264), false, available);
    }

    // FFmpeg에 등록된 인코더 이름만 확인합니다.
    public async Task<IReadOnlySet<RealtimeRecordingEncoderKind>> ReadAvailableEncodersAsync(
        string ffmpegPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        FfmpegEncoderProbeResult result;
        try
        {
            result = await RunLimitedAsync(ffmpegPath, "-hide_banner -nostdin -encoders", 10, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("FFmpeg 인코더 목록 확인 제한 시간을 초과했습니다.", ex);
        }
        if (result.ExitCode != 0) throw new IOException("FFmpeg 인코더 목록을 읽지 못했습니다. " + result.Output);
        return RecordingEncoderSelectionPolicy.GetCandidates().Where(kind =>
            Regex.IsMatch(result.Output, @"(?m)^\s*V\S*\s+" + EncoderName(kind) + @"\s")).ToHashSet();
    }

    // 실제 크기의 MKV를 생성하고 정상 디코딩된 프레임과 메타데이터를 검사합니다.
    public async Task<RecordingEncoderProbeResult> ValidateAsync(string ffmpegPath, ScreenRect sourceRect,
        RealtimeRecordingEncodingOptions options, CancellationToken cancellationToken)
    {
        string? directory = null;
        var stage = "환경";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(ProbeRoot);
            CleanupStale();
            directory = Path.Combine(ProbeRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, ".owner"), Marker, cancellationToken).ConfigureAwait(false);
            var outputPath = Path.Combine(directory, "probe.mkv");
            stage = "인코딩";
            var encoded = await RunLimitedAsync(ffmpegPath,
                RealtimeRecordingFfmpegArgsBuilder.BuildProbe(outputPath, sourceRect, options), 15, cancellationToken).ConfigureAwait(false);
            if (encoded.ExitCode != 0)
                return new(false, IsEnvironmentFailure(encoded.Output) ? RecordingEncoderProbeFailureKind.CommonEnvironment
                    : RecordingEncoderProbeFailureKind.EncoderUnavailable, encoded.ExitCode, encoded.Output, stage);
            if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
                return new(false, RecordingEncoderProbeFailureKind.InvalidOutput, encoded.ExitCode, encoded.Output, stage);
            stage = "디코딩";
            var decoded = await RunLimitedAsync(ffmpegPath,
                $"-hide_banner -nostdin -xerror -i \"{outputPath}\" -map 0:v:0 -an -f framemd5 -", 10, cancellationToken).ConfigureAwait(false);
            var valid = decoded.ExitCode == 0 && HasValidDecodedVideo(decoded.Output,
                (sourceRect.Width + 1) / 2 * 2, (sourceRect.Height + 1) / 2 * 2);
            return new(valid, valid ? RecordingEncoderProbeFailureKind.None
                : IsEnvironmentFailure(decoded.Output) ? RecordingEncoderProbeFailureKind.CommonEnvironment
                : RecordingEncoderProbeFailureKind.InvalidOutput,
                decoded.ExitCode, decoded.Output, stage);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new(false, RecordingEncoderProbeFailureKind.Timeout, null, "검사 제한 시간을 초과했습니다.", stage); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { return new(false, RecordingEncoderProbeFailureKind.CommonEnvironment, null, ex.Message, stage); }
        finally { if (directory != null) CleanupOwned(directory); }
    }

    // 작업별 제한 시간을 적용하고 사용자의 취소 요청을 전달합니다.
    private async Task<FfmpegEncoderProbeResult> RunLimitedAsync(string path, string arguments, int seconds, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        return await _runner.RunAsync(path, arguments, timeout.Token).ConfigureAwait(false);
    }

    // 컨테이너 길이와 디코딩 출력의 크기 및 실제 프레임 행을 모두 확인합니다.
    internal static bool HasValidDecodedVideo(string output, int width, int height)
    {
        var dimensions = Regex.IsMatch(output, $@"(?m)^#dimensions 0:\s*{width}x{height}\s*$");
        var duration = Regex.Match(output, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        var positiveDuration = duration.Success &&
            double.Parse(duration.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 +
            double.Parse(duration.Groups[2].Value, CultureInfo.InvariantCulture) * 60 +
            double.Parse(duration.Groups[3].Value, CultureInfo.InvariantCulture) > 0;
        var frame = Regex.IsMatch(output, @"(?m)^0,\s*-?\d+,\s*-?\d+,\s*[1-9]\d*,\s*[1-9]\d*,\s*[0-9a-fA-F]{32}\s*$");
        return dimensions && positiveDuration && frame;
    }

    // 공통 파일·입력 환경 오류는 다른 인코더 재시도로 숨기지 않습니다.
    private static bool IsEnvironmentFailure(string output) => new[]
    { "Permission denied", "No space left", "Read-only file system", "Error opening input", "No such filter", "Unknown input format", "No such file or directory" }
        .Any(value => output.Contains(value, StringComparison.OrdinalIgnoreCase));

    // 허용된 열거값만 FFmpeg 인코더 이름으로 변환합니다.
    private static string EncoderName(RealtimeRecordingEncoderKind kind) => kind switch
    {
        RealtimeRecordingEncoderKind.NvidiaH264 => "h264_nvenc",
        RealtimeRecordingEncoderKind.AmdH264 => "h264_amf",
        RealtimeRecordingEncoderKind.IntelQuickSyncH264 => "h264_qsv",
        RealtimeRecordingEncoderKind.MediaFoundationH264 => "h264_mf",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // 하루 이상 지난 전용 검사 폴더만 다음 검사에서 정리합니다.
    private static void CleanupStale()
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(ProbeRoot))
                if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow.AddDays(-1)) CleanupOwned(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // 경계·이름·소유 표식을 확인하고 링크가 없는 전용 파일만 삭제합니다.
    private static void CleanupOwned(string directory)
    {
        try
        {
            var full = Path.GetFullPath(directory);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(ProbeRoot), StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(Path.GetFileName(full), "N", out _)
                || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return;
            var marker = Path.Combine(full, ".owner");
            if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0
                || File.ReadAllText(marker) != Marker || Directory.EnumerateDirectories(full).Any()) return;
            var files = Directory.GetFiles(full);
            if (files.Any(file => (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0
                || Path.GetFileName(file) is not (".owner" or "probe.mkv"))) return;
            foreach (var file in files) File.Delete(file);
            Directory.Delete(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
    // 표준 출력을 제한하여 수집하고 취소 시 프로세스를 종료합니다.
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
                var standardOutputTask = ReadBoundedAsync(process.StandardOutput, cancellationToken);
                var standardErrorTask = ReadBoundedAsync(process.StandardError, cancellationToken);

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

    // 스트림을 끝까지 소비하되 진단용 마지막 출력만 제한된 크기로 보관합니다.
    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        const int limit = 131072;
        var output = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            output.Append(buffer, 0, count);
            if (output.Length > limit) output.Remove(0, output.Length - limit);
        }
        return output.ToString();
    }
}
