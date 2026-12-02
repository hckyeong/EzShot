using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

internal delegate Task NativeMp4CompositionRenderer(NativeVideoCompositionPlan plan, string output, string? audio,
    int bitrate, VideoEffectPixelRenderer rasterizer, Func<long, CancellationToken, Task<IDisposable>> reserve,
    IProgress<FfmpegProgress>? progress, CancellationToken token);

internal delegate Task NativeGifCompositionRenderer(NativeVideoCompositionPlan plan, string output, int colors,
    VideoEffectPixelRenderer rasterizer, Func<long, CancellationToken, Task<IDisposable>> reserve,
    IProgress<FfmpegProgress>? progress, CancellationToken token);

public sealed partial class VideoTimelineMediaService
{
    // 불변 출력 계획·오디오 사용권을 고정하고 완성한 네이티브 MP4·GIF만 최종 경로로 게시합니다.
    private async Task ExportNativeCompositionAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); project = VideoPreviewCanonicalizer.Normalize(project);
        var numerator = options.FrameRate ?? project.Settings.FrameRateNumerator;
        var denominator = options.FrameRate.HasValue ? options.FrameRateDenominator : project.Settings.FrameRateDenominator;
        var snapshot = new VideoTimelineProject(project.ProjectId, project.SchemaVersion,
            project.Settings with { FrameRateNumerator = numerator, FrameRateDenominator = denominator }, project.Clips,
            project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
            project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
        var paths = snapshot.Clips.Select(clip => clip.AssetId).Distinct().ToDictionary(id => id, id => assets[id].VideoPath);
        var plan = new NativeVideoCompositionPlan(snapshot, paths, EvenDimension(project.Settings.Width * options.Scale), EvenDimension(project.Settings.Height * options.Scale), options.Scale);
        if (plan.TotalFrames == 0) throw new InvalidOperationException("출력할 영상 프레임이 없습니다.");
        var duration = FrameTime(plan.TotalFrames, plan.Settings.FrameRateNumerator, plan.Settings.FrameRateDenominator);
        var target = Path.GetFullPath(outputPath); var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent); var job = Path.Combine(parent, ".ezshot-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job); IDisposable? audioLease = null;
        try
        {
            bool gif = options.Format == VideoTimelineExportFormat.Gif;
            var audio = gif ? null : await EnsureCompositionAudioAsync(project, assets, token).ConfigureAwait(false);
            if (audio is not null) audioLease = AcquirePreviewLease(audio);
            var pending = Path.Combine(job, gif ? "result.gif" : "result.mp4");
            var memory = new ExportMemoryBudget();
            VideoEffectPixelRenderer rasterize = _effectPixelRenderer ?? ((effect, width, height, sx, sy, ox, oy) =>
            {
                token.ThrowIfCancellationRequested();
                if (_effectRasterizer is null) throw new InvalidOperationException("효과 도형 렌더러가 연결되지 않았습니다.");
                var png = Path.Combine(job, "effect.png");
                try { _effectRasterizer(effect, width, height, sx, sy, ox, oy, png); return NativePng.Read(png, width, height, token); }
                finally { if (File.Exists(png)) File.Delete(png); }
            });
            var stage = new StageProgress(progress, duration, 0, 99);
            if (gif) await _renderGif(plan, pending, options.PaletteSize, rasterize, _exportMemory ?? memory.ReserveAsync, stage, token).ConfigureAwait(false);
            else await _renderMp4(plan, pending, audio, options.VideoBitrate, rasterize, _exportMemory ?? memory.ReserveAsync, stage, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (File.Exists(target)) File.Replace(pending, target, null); else File.Move(pending, target);
            progress?.Report(new(duration, 100));
        }
        finally { audioLease?.Dispose(); DeleteJobDirectory(job, parent); }
    }

    // 원본 디코더와 합성기·출력 버퍼를 재사용하여 모든 프레임을 중간 영상 파일 없이 기록합니다.
    private static async Task RenderNativeMp4Async(NativeVideoCompositionPlan plan, string output, string? audio, int bitrate,
        VideoEffectPixelRenderer rasterizer, Func<long, CancellationToken, Task<IDisposable>> reserve,
        IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        var settings = plan.Settings;
        var profile = new VideoPreviewProfile((int)settings.Width, (int)settings.Height, (int)settings.FrameRateNumerator, (int)settings.FrameRateDenominator, 1);
        using var frameMemory = await reserve(profile.FrameBytes, token).ConfigureAwait(false);
        var pixels = new byte[checked((int)profile.FrameBytes)];
        var source = new NativeVideoFrameSource(plan, rasterizer, reserve);
        try
        {
            using (var writer = await NativeMp4Writer.OpenAsync(output,
                new(settings.Width, settings.Height, settings.FrameRateNumerator, settings.FrameRateDenominator, (uint)bitrate, (ulong)plan.TotalFrames), audio, token).ConfigureAwait(false))
            {
                for (long frame = 0; frame < plan.TotalFrames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    var time = FrameTime(frame, settings.FrameRateNumerator, settings.FrameRateDenominator);
                    await source.RenderIntoAsync(time, pixels, token).ConfigureAwait(false);
                    await writer.WriteFrameAsync(pixels, token).ConfigureAwait(false);
                    progress?.Report(new(time, (frame + 1d) * 98 / plan.TotalFrames));
                }
                await writer.FinishAsync(token).ConfigureAwait(false);
            }
            await ValidateNativeOutputAsync(output, profile, pixels, audio is not null, token).ConfigureAwait(false);
            progress?.Report(new(FrameTime(plan.TotalFrames, settings.FrameRateNumerator, settings.FrameRateDenominator), 100));
        }
        finally { source.Dispose(); await source.Completion.ConfigureAwait(false); }
    }

    // 프레임 번호를 절대 시간으로 변환하여 소수 FPS의 누적 오차를 방지합니다.
    private static TimeSpan FrameTime(long frame, uint numerator, uint denominator) =>
        TimeSpan.FromTicks(checked((long)decimal.Round((decimal)frame * denominator * TimeSpan.TicksPerSecond / numerator)));

    // 같은 합성기를 두 번 순회하여 전체 팔레트를 만들고 중간 영상 없이 GIF를 기록합니다.
    private static async Task RenderNativeGifAsync(NativeVideoCompositionPlan plan, string output, int colors,
        VideoEffectPixelRenderer rasterizer, Func<long, CancellationToken, Task<IDisposable>> reserve,
        IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        var s = plan.Settings;
        var settings = new NativeGifSettings(s.Width, s.Height, s.FrameRateNumerator, s.FrameRateDenominator, (uint)colors, 1, (ulong)plan.TotalFrames);
        long frameBytes = (long)s.Width * s.Height * 4;
        using var memory = await reserve(checked(frameBytes + NativeGifWriter.WorkingBytes((int)s.Width, (int)s.Height)), token).ConfigureAwait(false);
        var pixels = new byte[checked((int)frameBytes)];
        using var writer = await NativeGifWriter.CreateAsync(settings, token).ConfigureAwait(false);
        var source = new NativeVideoFrameSource(plan, rasterizer, reserve);
        try
        {
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1) await writer.BeginAsync(output, token).ConfigureAwait(false);
                for (long frame = 0; frame < plan.TotalFrames; frame++)
                {
                    var time = FrameTime(frame, s.FrameRateNumerator, s.FrameRateDenominator);
                    await source.RenderIntoAsync(time, pixels, token).ConfigureAwait(false);
                    if (pass == 0) await writer.AnalyzeFrameAsync(pixels, token).ConfigureAwait(false);
                    else await writer.WriteFrameAsync(pixels, token).ConfigureAwait(false);
                    progress?.Report(new(time, pass * 49d + (frame + 1d) * 49 / plan.TotalFrames));
                }
            }
            await writer.FinishAsync(token).ConfigureAwait(false);
            await NativeGifWriter.ValidateAsync(output, settings, pixels, token).ConfigureAwait(false);
            progress?.Report(new(FrameTime(plan.TotalFrames, s.FrameRateNumerator, s.FrameRateDenominator), 100));
        }
        finally { source.Dispose(); await source.Completion.ConfigureAwait(false); }
    }

    private sealed class ExportMemoryBudget
    {
        private long used;
        // 호스트 예산이 없는 API 호출도 한 출력의 동시 픽셀·효과 메모리를 1GiB 이내로 제한합니다.
        internal Task<IDisposable> ReserveAsync(long bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (bytes < 0 || bytes > 1024L * 1024 * 1024) throw new InvalidOperationException("출력 메모리 상한을 초과했습니다.");
            if (Interlocked.Add(ref used, bytes) > 1024L * 1024 * 1024)
            { Interlocked.Add(ref used, -bytes); throw new InvalidOperationException("출력 메모리 상한을 초과했습니다."); }
            return Task.FromResult<IDisposable>(new Reservation(this, bytes));
        }
        private sealed class Reservation(ExportMemoryBudget owner, long bytes) : IDisposable
        {
            private long remaining = bytes;
            // 실제 렌더 수명이 끝난 메모리만 한 번 반환합니다.
            public void Dispose() => Interlocked.Add(ref owner.used, -Interlocked.Exchange(ref remaining, 0));
        }
    }
}
