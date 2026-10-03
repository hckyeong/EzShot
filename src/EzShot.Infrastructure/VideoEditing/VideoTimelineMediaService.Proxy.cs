using System.Diagnostics;
using System.Globalization;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    // 고정된 미리보기 BGRA 프레임을 순서대로 받아 재합성 없이 MP4로 인코딩합니다.
    public async Task ExportPreviewAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, VideoPreviewProfile profile, long frameCount,
        Func<long, Stream, CancellationToken, Task> writeFrame, IProgress<FfmpegProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writeFrame);
        ValidateExport(project, assets, outputPath, options);
        if (options.Format != VideoTimelineExportFormat.Mp4 || frameCount <= 0 || profile.FrameRateNumerator <= 0 ||
            profile.FrameRateDenominator <= 0 || profile.Width % 2 != 0 || profile.Height % 2 != 0)
            throw new ArgumentException("프록시 출력의 형식·크기·FPS가 유효하지 않습니다.");
        ValidateCanvasSize(profile.Width, profile.Height, VideoTimelineExportFormat.Mp4);
        cancellationToken.ThrowIfCancellationRequested();
        var duration = TimeSpan.FromSeconds((double)frameCount * profile.FrameRateDenominator / profile.FrameRateNumerator);
        var target = Path.GetFullPath(outputPath);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var job = Path.Combine(parent, ".ezshot-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        IDisposable? audioLease = null;
        try
        {
            var audio = await EnsureCompositionAudioAsync(project, assets, cancellationToken).ConfigureAwait(false);
            if (audio is not null) audioLease = AcquirePreviewLease(audio);
            var pending = Path.Combine(job, "proxy.mp4");
            var args = CommonArguments();
            args.AddRange(["-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{profile.Width}x{profile.Height}",
                "-framerate", $"{profile.FrameRateNumerator}/{profile.FrameRateDenominator}", "-i", "pipe:0"]);
            if (audio is not null) args.AddRange(["-i", audio]);
            args.AddRange(["-map", "0:v:0", "-c:v", "h264_mf", "-b:v", options.VideoBitrate.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p"]);
            if (audio is not null) args.AddRange(["-map", "1:a:0", "-af", "apad,atrim=duration=" + Number(duration.TotalSeconds), "-c:a", "aac", "-b:a", "192k"]);
            else args.Add("-an");
            args.AddRange(["-frames:v", frameCount.ToString(CultureInfo.InvariantCulture), "-t", Number(duration.TotalSeconds), "-movflags", "+faststart", pending]);
            await RunFrameInputAsync(args, duration, frameCount, writeFrame,
                new StageProgress(progress, duration, 0, 99), cancellationToken).ConfigureAwait(false);
            await ValidateOutputAsync(pending, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(target)) File.Replace(pending, target, null);
            else File.Move(pending, target);
            progress?.Report(new(duration, 100));
        }
        finally
        {
            audioLease?.Dispose();
            DeleteJobDirectory(job, parent);
        }
    }

    // 표준 입력의 역압력으로 한 프레임씩 전달하고 취소·공급 실패 시 인코더까지 회수합니다.
    private async Task RunFrameInputAsync(IReadOnlyList<string> arguments, TimeSpan duration, long frameCount,
        Func<long, Stream, CancellationToken, Task> writeFrame, IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(_ffmpegPath) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("프록시 인코더를 시작하지 못했습니다.");
        var errors = ReadErrorsAsync(process.StandardError);
        var output = ReadProgressAsync(process.StandardOutput, duration, progress);
        try
        {
            for (long index = 0; index < frameCount; index++)
            {
                token.ThrowIfCancellationRequested();
                await writeFrame(index, process.StandardInput.BaseStream, token).ConfigureAwait(false);
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await Task.WhenAll(errors, output).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("프록시 인코딩에 실패했습니다.\n" + await errors.ConfigureAwait(false));
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (IOException error)
        {
            // 입력 파이프가 먼저 닫힌 경우 인코더의 실제 오류도 함께 전달합니다.
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw new IOException("프록시 프레임 전송에 실패했습니다.\n" + await errors.ConfigureAwait(false), error);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(errors, output).ConfigureAwait(false);
        }
    }
}
