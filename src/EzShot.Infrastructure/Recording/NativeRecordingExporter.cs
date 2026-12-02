using EzShot.Core.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

public sealed record NativeRecordingExportRequest(string InputPath, string OutputPath, NativeTranscodeSettings Settings,
    string? AudioPath = null, TimeSpan AudioOffset = default);

public sealed class NativeRecordingExporter
{
    // 오디오 준비·영상 변환 후 완성된 파일만 게시하여 실패·취소 시 기존 저장 파일을 유지합니다.
    public async Task<NativeTranscodeResult> ExportAsync(NativeRecordingExportRequest request,
        IProgress<FfmpegProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var input = Path.GetFullPath(request.InputPath); var target = Path.GetFullPath(request.OutputPath);
        if (string.Equals(input, target, StringComparison.OrdinalIgnoreCase)
            || request.AudioPath is not null && string.Equals(Path.GetFullPath(request.AudioPath), target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("입력 원본을 출력 파일로 덮어쓸 수 없습니다.");
        token.ThrowIfCancellationRequested();
        var plan = NativeMediaTranscoder.Plan(request.Settings);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        string job = Path.Combine(parent, ".ezshot-transcode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        try
        {
            var settings = request.Settings;
            string? audio = null;
            if (settings.Format == 0 && request.AudioPath is not null)
            {
                var duration = TimeSpan.FromTicks(plan.DurationTicks);
                audio = Path.Combine(job, "audio.wav");
                await NativeAudioComposition.RenderPreservingVolumeAsync([new(request.AudioPath, settings.StartTicks, settings.EndTicks,
                    request.AudioOffset.Ticks, 0, duration.Ticks, settings.Speed)], duration.Ticks, audio, token).ConfigureAwait(false);
            }
            var pending = Path.Combine(job, settings.Format == 0 ? "result.mp4" : "result.gif");
            var result = await NativeMediaTranscoder.TranscodeAsync(input, pending, settings, audio, value =>
            {
                double percent = value.Total == 0 ? 0 : 99d * value.Completed / value.Total;
                progress?.Report(new(TimeSpan.FromTicks((long)(value.DurationTicks * percent / 100)), percent));
            }, token).ConfigureAwait(false);
            await ValidateAsync(pending, result, settings, audio is not null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (File.Exists(target)) File.Replace(pending, target, null); else File.Move(pending, target);
            progress?.Report(new(TimeSpan.FromTicks(result.DurationTicks), 100));
            return result;
        }
        finally
        {
            // 현재 호출에서 만든 단일 작업 폴더만 정리합니다.
            try { foreach (var file in Directory.EnumerateFiles(job)) File.Delete(file); Directory.Delete(job); }
            catch (IOException) { /* 정리 실패가 원래 변환 오류나 이미 게시한 결과를 바꾸지 않습니다. */ }
            catch (UnauthorizedAccessException) { /* 현재 작업 폴더 밖의 파일은 정리하지 않습니다. */ }
        }
    }

    // 새 출력의 형식과 첫 프레임을 확인한 뒤에만 사용자 경로로 게시합니다.
    private static async Task ValidateAsync(string path, NativeTranscodeResult result, NativeTranscodeSettings settings, bool audio,
        CancellationToken token)
    {
        byte[] pixels = new byte[checked((int)((ulong)result.Width * result.Height * 4))];
        if (settings.Format == 1)
        {
            await NativeGifWriter.ValidateAsync(path, new(result.Width, result.Height, settings.FrameRateNumerator,
                settings.FrameRateDenominator, settings.PaletteColors, 0, result.Frames), pixels, token).ConfigureAwait(false);
            return;
        }
        using var reader = await NativeVideoReader.OpenAsync(path, token).ConfigureAwait(false);
        if (reader.Info.Width != result.Width || reader.Info.Height != result.Height || (reader.Info.HasAudio != 0) != audio
            || await reader.ReadFrameAsync(pixels, 0, token).ConfigureAwait(false) is null)
            throw new InvalidDataException("저장한 영상의 크기·프레임 또는 오디오를 확인하지 못했습니다.");
    }
}
