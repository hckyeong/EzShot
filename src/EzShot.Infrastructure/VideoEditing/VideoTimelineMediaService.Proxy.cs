using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    // 고정된 미리보기 BGRA를 Rust 기록기로 전달하고 완성·검증된 MP4만 게시합니다.
    public async Task ExportPreviewAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, VideoPreviewProfile profile, long frameCount,
        Func<long, Stream, CancellationToken, Task> writeFrame, IProgress<FfmpegProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writeFrame);
        ValidateExport(project, assets, outputPath, options);
        if (options.Format != VideoTimelineExportFormat.Mp4 || frameCount <= 0 || profile.FrameRateNumerator <= 0 ||
            profile.FrameRateDenominator <= 0 || profile.Width % 2 != 0 || profile.Height % 2 != 0 ||
            (double)profile.FrameRateNumerator / profile.FrameRateDenominator is < 1 or > 240)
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
            await RunNativeFrameInputAsync(pending, audio, profile, options.VideoBitrate, duration, frameCount, writeFrame,
                new StageProgress(progress, duration, 0, 99), cancellationToken).ConfigureAwait(false);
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

    // 한 프레임 버퍼를 재사용하고 인코더 완료·첫 프레임 검증까지 FFmpeg 없이 수행합니다.
    private static async Task RunNativeFrameInputAsync(string pending, string? audio, VideoPreviewProfile profile,
        int bitrate, TimeSpan duration, long frameCount,
        Func<long, Stream, CancellationToken, Task> writeFrame, IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pixels = new byte[checked((int)profile.FrameBytes)];
        using (var writer = await NativeMp4Writer.OpenAsync(pending,
            new((uint)profile.Width, (uint)profile.Height, (uint)profile.FrameRateNumerator,
                (uint)profile.FrameRateDenominator, (uint)bitrate, (ulong)frameCount), audio, token).ConfigureAwait(false))
        {
            using var frame = new MemoryStream(pixels, 0, pixels.Length, writable: true, publiclyVisible: false);
            for (long index = 0; index < frameCount; index++)
            {
                token.ThrowIfCancellationRequested();
                frame.SetLength(0); frame.Position = 0;
                await writeFrame(index, frame, token).ConfigureAwait(false);
                if (frame.Length != pixels.Length) throw new InvalidDataException("프록시 공급 프레임의 크기가 설정과 다릅니다.");
                await writer.WriteFrameAsync(pixels, token).ConfigureAwait(false);
                progress?.Report(new(TimeSpan.FromSeconds((index + 1d) * profile.FrameRateDenominator / profile.FrameRateNumerator),
                    (index + 1d) * 98 / frameCount));
            }
            await writer.FinishAsync(token).ConfigureAwait(false);
        }
        await ValidateNativeOutputAsync(pending, profile, pixels, audio is not null, token).ConfigureAwait(false);
        progress?.Report(new(duration, 100));
    }

    // 일반·프록시 출력의 크기·오디오 존재·첫 프레임을 같은 Rust 디코더로 검증합니다.
    private static async Task ValidateNativeOutputAsync(string pending, VideoPreviewProfile profile, Memory<byte> pixels, bool hasAudio, CancellationToken token)
    {
        using var reader = await NativeVideoReader.OpenAsync(pending, token).ConfigureAwait(false);
        if (reader.Info.Width != profile.Width || reader.Info.Height != profile.Height ||
            (reader.Info.HasAudio != 0) != hasAudio ||
            await reader.ReadFrameAsync(pixels, token: token).ConfigureAwait(false) is null)
            throw new InvalidDataException("완성 MP4의 영상·오디오 구성을 확인하지 못했습니다.");
    }
}
