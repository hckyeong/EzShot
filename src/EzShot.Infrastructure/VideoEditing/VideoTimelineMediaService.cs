using System.Globalization;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public enum VideoTimelineExportFormat { Mp4, Gif }

public sealed record VideoTimelineExportOptions
{
    public VideoTimelineExportFormat Format { get; init; } = VideoTimelineExportFormat.Mp4;
    public double Scale { get; init; } = 1;
    public int? FrameRate { get; init; }
    public int FrameRateDenominator { get; init; } = 1;
    public int VideoBitrate { get; init; } = 8_000_000;
    public int PaletteSize { get; init; } = 256;
}

public sealed partial class VideoTimelineMediaService
{
    public const long PreviewCacheLimitBytes = 2L * 1024 * 1024 * 1024;
    private const int WaveformBucketCount = 1024;
    private readonly string _cacheRoot;
    private readonly VideoEffectRasterizer? _effectRasterizer;
    private readonly VideoEffectPixelRenderer? _effectPixelRenderer;
    private readonly Func<long, CancellationToken, Task<IDisposable>>? _exportMemory;
    private readonly NativeMp4CompositionRenderer _renderMp4;
    private readonly NativeGifCompositionRenderer _renderGif;
    private readonly Func<VideoAsset, string, CancellationToken, Task> _renderThumbnail;
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private readonly NativePreviewDiskCache _previewCache;
    private readonly Func<IReadOnlyList<NativeAudioClip>, long, string, CancellationToken, Task> _renderAudio;

    // 외부 실행 파일 없이 캐시와 Rust 렌더러만 연결하는 제품 생성자입니다.
    public VideoTimelineMediaService(string cacheRoot, VideoEffectRasterizer? effectRasterizer = null,
        VideoEffectPixelRenderer? effectPixelRenderer = null, Func<long, CancellationToken, Task<IDisposable>>? exportMemory = null)
        : this(null, cacheRoot, null, effectRasterizer, null, effectPixelRenderer, exportMemory) { }

    // 기존 PNG 도형 콜백과 생성자 계약을 유지하며 MP4·GIF는 Rust 출력기를 사용합니다.
    public VideoTimelineMediaService(string ffmpegPath, string cacheRoot, VideoEffectRasterizer? effectRasterizer = null)
        : this(ffmpegPath, cacheRoot, null, effectRasterizer) { }

    // 편집창의 도형 픽셀과 공통 메모리 예산을 파일 변환 없이 연결합니다.
    public VideoTimelineMediaService(string ffmpegPath, string cacheRoot, VideoEffectRasterizer? effectRasterizer,
        VideoEffectPixelRenderer effectPixelRenderer, Func<long, CancellationToken, Task<IDisposable>> exportMemory)
        : this(ffmpegPath, cacheRoot, null, effectRasterizer, null, effectPixelRenderer, exportMemory) { }

    // 기존 생성자 인수는 호환성으로 받고 실제 작업은 주입한 Rust 출력 경계로만 실행합니다.
    internal VideoTimelineMediaService(string? ffmpegPath, string cacheRoot,
        Func<IReadOnlyList<string>, TimeSpan, IProgress<FfmpegProgress>?, CancellationToken, Task>? runner,
        VideoEffectRasterizer? effectRasterizer = null,
        Func<IReadOnlyList<NativeAudioClip>, long, string, CancellationToken, Task>? audioRenderer = null,
        VideoEffectPixelRenderer? effectPixelRenderer = null,
        Func<long, CancellationToken, Task<IDisposable>>? exportMemory = null,
        NativeMp4CompositionRenderer? mp4Renderer = null,
        NativeGifCompositionRenderer? gifRenderer = null,
        Func<VideoAsset, string, CancellationToken, Task>? thumbnailRenderer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        _cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        _previewCache = new NativePreviewDiskCache(_cacheRoot);
        _renderAudio = audioRenderer ?? NativeAudioComposition.RenderAsync;
        _effectRasterizer = effectRasterizer;
        _effectPixelRenderer = effectPixelRenderer; _exportMemory = exportMemory;
        _renderMp4 = mp4Renderer ?? RenderNativeMp4Async;
        _renderGif = gifRenderer ?? RenderNativeGifAsync;
        _renderThumbnail = thumbnailRenderer ?? RenderNativeThumbnailAsync;
    }

    // 원본 FPS와 오디오 지연을 유지하고 Rust 캐시가 준비한 임시 경로에 프록시를 렌더링합니다.
    public async Task<string> EnsurePreviewAsync(VideoAsset asset, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        var key = BuildNativeDiskPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var job = _previewCache.Begin(NativePreviewCacheKind.Preview, key, asset.Duration.TotalSeconds);
            if (job.PendingPath is not { } pending) return job.TargetPath;
            var ratio = Math.Min(1d, Math.Min(1280d / asset.Width, 720d / asset.Height));
            var width = EvenDimension(asset.Width * ratio);
            var height = EvenDimension(asset.Height * ratio);
            var settings = new NativeTranscodeSettings((uint)width, (uint)height, (uint)asset.FrameRateNumerator,
                (uint)asset.FrameRateDenominator, 4_000_000, 128_000, 0, 256, 0, asset.Duration.Ticks, 1);
            string? audio = asset.AudioKind switch { VideoAudioKind.Sidecar => asset.AudioPath, VideoAudioKind.Embedded => asset.VideoPath, _ => null };
            await new NativeRecordingExporter().ExportAsync(new(asset.VideoPath, pending, settings, audio,
                asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset : TimeSpan.Zero), null, cancellationToken).ConfigureAwait(false);
            if (key != BuildNativeDiskPreviewKey(asset))
                throw new IOException("미리보기를 만드는 동안 원본 파일이 변경되었습니다. 다시 시도하세요.");
            job.Publish(cancellationToken);
            return job.TargetPath;
        }
        finally { _previewGate.Release(); }
    }

    // 재생 중인 프록시를 캐시 정리에서 보호하는 Rust 사용권을 발급합니다.
    public IDisposable AcquirePreviewLease(string previewPath) => _previewCache.Acquire(previewPath);

    // 첫 프레임을 고정 크기 PNG로 렌더링하고 원본 변경 검사 후 Rust 캐시에 게시합니다.
    public async Task<string> EnsureThumbnailAsync(VideoAsset asset, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        var key = BuildPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var job = _previewCache.Begin(NativePreviewCacheKind.Thumbnail, key);
            if (job.PendingPath is not { } pending) return job.TargetPath;
            await _renderThumbnail(asset, pending, cancellationToken).ConfigureAwait(false);
            if (key != BuildPreviewKey(asset)) throw new IOException("대표 이미지를 만드는 동안 원본이 변경되었습니다.");
            job.Publish(cancellationToken);
            return job.TargetPath;
        }
        finally { _previewGate.Release(); }
    }

    // 기존 모노 파형의 고정 크기 캐시와 구간별 최대 진폭을 Rust에서 받습니다.
    public async Task<float[]> GetWaveformAsync(VideoAsset asset, int buckets = 256, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        if (buckets is < 1 or > WaveformBucketCount) throw new ArgumentOutOfRangeException(nameof(buckets), "파형 구간 수는 1~1024여야 합니다.");
        var key = BuildPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var job = _previewCache.Begin(NativePreviewCacheKind.Waveform, key);
            var result = new float[buckets];
            if (await job.ReadWaveformAsync(result, cancellationToken).ConfigureAwait(false)) return result;

            var audioPath = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath;
            var peaks = asset.AudioKind == VideoAudioKind.None || !NativePreviewDiskCache.HasAudioSamples(audioPath)
                ? new float[WaveformBucketCount]
                : await ReadNativeWaveformAsync(asset, cancellationToken).ConfigureAwait(false);
            if (key != BuildPreviewKey(asset)) throw new IOException("파형을 분석하는 동안 원본이 변경되었습니다.");
            await job.WriteWaveformAsync(peaks, result, cancellationToken).ConfigureAwait(false);
            job.Publish(cancellationToken);
            return result;
        }
        finally { _previewGate.Release(); }
    }

    // 활성 사용권과 보호 경로를 유지하며 지정한 바이트 상한으로 Rust 캐시를 정리합니다.
    internal void TrimPreviewCache(string protectedPath, long byteLimit = PreviewCacheLimitBytes) =>
        _previewCache.Trim(protectedPath, byteLimit);

    // 오디오 읽기·모노 진폭·축소·구간 집계를 Rust에서 끝내고 요약 결과만 받습니다.
    private static async Task<float[]> ReadNativeWaveformAsync(VideoAsset asset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var peaks = new float[WaveformBucketCount];
        await NativeWaveform.AnalyzeSummaryFileAsync(asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath,
            asset.Duration.TotalSeconds, asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset.TotalSeconds : 0, records =>
        {
            foreach (var record in records) peaks[checked((int)record.Index)] = record.Maximum;
        }, token).ConfigureAwait(false);
        return peaks;
    }

    // 동시 영상과 빈 구간을 합성하고 최종 파일을 한 번 인코딩하여 원자적으로 저장한다.
    public async Task ExportAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, IProgress<FfmpegProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateExport(project, assets, outputPath, options);
        if (project.Effects.Count > 0 && _effectRasterizer is null && _effectPixelRenderer is null)
            throw new InvalidOperationException("효과 도형 렌더러가 연결되지 않았습니다.");
        await ExportNativeCompositionAsync(project, assets, outputPath, options, progress, cancellationToken).ConfigureAwait(false);
    }

    // 영상 크기·시간·오디오를 동일한 규격으로 맞추는 구간 명령을 생성한다.
    internal static IReadOnlyList<string> BuildSegmentArguments(VideoAsset asset, VideoTimelineClip clip,
        int width, int height, int fpsNumerator, int fpsDenominator, double speed, long frames,
        TimeSpan duration, bool hasAudio, string output, bool lossless, bool naturalSize = false)
    {
        var args = CommonArguments();
        args.AddRange(["-i", asset.VideoPath]);
        if (hasAudio && asset.AudioKind == VideoAudioKind.Sidecar) args.AddRange(["-i", asset.AudioPath!]);
        var seconds = Number(duration.TotalSeconds);
        // 시작 직전 프레임을 버리지 않아 서로 다른 프레임률의 짧은 구간도 빈 영상이 되지 않게 한다.
        // fps는 음수 시각의 선행 프레임을 순차 소비하고 출력 시각 0부터만 내보내므로 메모리는 고정적이다.
        var sizing = naturalSize
            ? "scale=w='max(2,trunc(iw*sar*min(1,min(1280/(iw*sar),720/ih))/2)*2)':h='max(2,trunc(ih*min(1,min(1280/(iw*sar),720/ih))/2)*2)'"
            : "scale=" + width + ":" + height + ":force_original_aspect_ratio=decrease,pad=" + width + ":" + height + ":(ow-iw)/2:(oh-ih)/2";
        var video = "[0:v:0]setpts=PTS-STARTPTS,trim=end=" + Number(clip.SourceOut.TotalSeconds) +
            ",setpts=(PTS-" + Number(clip.SourceIn.TotalSeconds) + "/TB)/" + Number(speed) +
            ",tpad=stop_mode=clone:stop_duration=" + seconds + ",fps=" + fpsNumerator + "/" + fpsDenominator +
            ":start_time=0,trim=end_frame=" + frames + ",setpts=PTS-STARTPTS," + sizing + ",setsar=1,format=yuv420p[v]";
        var graph = video;
        if (hasAudio)
        {
            string audio;
            if (asset.AudioKind == VideoAudioKind.None)
                audio = "anullsrc=r=48000:cl=stereo,atrim=duration=" + seconds + "[a]";
            else
            {
                audio = asset.AudioKind == VideoAudioKind.Sidecar ? "[1:a:0]" : "[0:a:0]";
                audio += "asetpts=PTS-STARTPTS,";
                if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset > TimeSpan.Zero)
                    audio += "adelay=" + Number(asset.AudioOffset.TotalMilliseconds) + ":all=1,";
                else if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset < TimeSpan.Zero)
                    audio += "atrim=start=" + Number(-asset.AudioOffset.TotalSeconds) + ",asetpts=PTS-STARTPTS,";
                audio += "apad,atrim=start=" + Number(clip.SourceIn.TotalSeconds) + ":end=" + Number(clip.SourceOut.TotalSeconds) +
                    ",asetpts=PTS-STARTPTS," + BuildTempoFilter(speed) +
                    "aresample=48000,aformat=sample_fmts=s16:channel_layouts=stereo,apad,atrim=duration=" + seconds + ",asetpts=PTS-STARTPTS[a]";
            }
            graph += ";" + audio;
        }
        args.AddRange(["-filter_complex", graph, "-map", "[v]"]);
        if (hasAudio) args.AddRange(["-map", "[a]", "-c:a", lossless ? "pcm_s16le" : "aac"]);
        else args.Add("-an");
        args.AddRange(["-c:v", lossless ? "ffv1" : "h264_mf", "-threads:v", "1", "-pix_fmt", "yuv420p",
            "-t", seconds]);
        if (!lossless) args.AddRange(["-b:v", "4000000", "-movflags", "+faststart"]);
        args.Add(output);
        return args;
    }

    // 오디오 속도를 음정 유지 필터의 안정 범위 안에서 여러 단계로 분해한다.
    private static string BuildTempoFilter(double speed)
    {
        var builder = new StringBuilder();
        while (speed > 2) { builder.Append("atempo=2,"); speed /= 2; }
        while (speed < .5) { builder.Append("atempo=0.5,"); speed /= .5; }
        builder.Append("atempo=").Append(Number(speed)).Append(',');
        return builder.ToString();
    }

    // 출력 설정과 모든 원본 경로를 확인하여 원본 덮어쓰기를 차단한다.
    private static void ValidateExport(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        VideoTimelineEditor.Validate(project);
        if (!project.HasContent) throw new ArgumentException("내보낼 영상 또는 효과가 없습니다.");
        if (!Enum.IsDefined(options.Format) || !double.IsFinite(options.Scale) || options.Scale <= 0 || options.Scale > 4 ||
            options.FrameRateDenominator <= 0 || (options.FrameRate is { } rate &&
                ((double)rate / options.FrameRateDenominator < 1 || (double)rate / options.FrameRateDenominator > 240)) ||
            options.VideoBitrate <= 0 || options.PaletteSize < 4 || options.PaletteSize > 256 ||
            project.Settings.Width * options.Scale > 8192 || project.Settings.Height * options.Scale > 8192)
            throw new ArgumentException("영상 내보내기 설정이 올바르지 않습니다.");
        var width = EvenDimension(project.Settings.Width * options.Scale);
        var height = EvenDimension(project.Settings.Height * options.Scale);
        ValidateCanvasSize(width, height, options.Format);
        var output = Path.GetFullPath(outputPath);
        foreach (var asset in assets.Values)
        {
            if (string.Equals(output, Path.GetFullPath(asset.VideoPath), StringComparison.OrdinalIgnoreCase) ||
                (asset.AudioPath is not null && string.Equals(output, Path.GetFullPath(asset.AudioPath), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("영상 또는 오디오 원본 위에 내보낼 수 없습니다.");
        }
        foreach (var clip in project.Clips)
        {
            if (!assets.TryGetValue(clip.AssetId, out var asset)) throw new InvalidOperationException("클립의 영상 원본을 찾을 수 없습니다.");
            asset.Validate();
            if (clip.SourceOut > asset.Duration) throw new ArgumentException("클립 범위가 원본 영상 길이를 초과합니다.");
            if (!File.Exists(asset.VideoPath) || (asset.AudioKind == VideoAudioKind.Sidecar && !File.Exists(asset.AudioPath)))
                throw new FileNotFoundException("영상 또는 오디오 원본 파일을 찾을 수 없습니다.");
        }
    }

    // 실측한 Media Foundation H.264 크기와 최대 매크로블록 수를 출력 전에 검증한다.
    public static void ValidateCanvasSize(int width, int height, VideoTimelineExportFormat format = VideoTimelineExportFormat.Mp4)
    {
        if (!Enum.IsDefined(format) || width <= 0 || height <= 0 || width > 8192 || height > 8192)
            throw new ArgumentException("영상 캔버스의 가로·세로는 1~8192픽셀이어야 합니다.");
        if (format == VideoTimelineExportFormat.Mp4 &&
            (width < 34 || height < 34 || (long)((width + 15) / 16) * ((height + 15) / 16) > 139264))
            throw new ArgumentException("MP4 캔버스는 가로·세로 34픽셀 이상이어야 하며 H.264 최대 프레임 크기를 초과할 수 없습니다. 영상 크기나 배치를 조정하세요.");
    }

    // 썸네일과 파형에서 공통으로 사용하는 원본 지문을 Rust에서 계산합니다.
    internal static string BuildPreviewKey(VideoAsset asset) => NativePreviewDiskCache.PreviewKey(PreviewKeyAsset(asset), false);

    // 영상 프록시의 독립 버전을 포함한 기존 디스크 키를 Rust에서 계산합니다.
    private static string BuildNativeDiskPreviewKey(VideoAsset asset) => NativePreviewDiskCache.PreviewKey(PreviewKeyAsset(asset), true);

    // 영상 원본 정보를 캐시 지문용 값과 경로로 전달합니다.
    private static NativePreviewKeyAsset PreviewKeyAsset(VideoAsset asset) =>
        new(asset.VideoPath, asset.AudioPath, asset.Duration.Ticks, asset.Width, asset.Height,
            asset.FrameRateNumerator, asset.FrameRateDenominator, (int)asset.AudioKind, asset.AudioOffset.Ticks);

    // FFmpeg 기본 출력과 진행률 옵션을 구성한다.
    private static List<string> CommonArguments() => ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1", "-nostats"];
    // 문화권에 영향을 받지 않는 실수 문자열을 생성한다.
    private static string Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);
    // H.264에 필요한 짝수 영상 크기를 계산한다.
    private static int EvenDimension(double value) => Math.Max(2, checked((int)Math.Floor(value / 2) * 2));

    // 현재 작업이 만든 전용 폴더의 직접 파일만 정리한다.
    private static void DeleteJobDirectory(string job, string parent)
    {
        var full = Path.GetFullPath(job);
        if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(full).StartsWith(".ezshot-export-", StringComparison.Ordinal))
            throw new InvalidOperationException("내보내기 작업 폴더 경로가 올바르지 않습니다.");
        try
        {
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var file in Directory.EnumerateFiles(full)) File.Delete(file);
            Directory.Delete(full, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class StageProgress : IProgress<FfmpegProgress>
    {
        private readonly IProgress<FfmpegProgress>? _target;
        private readonly TimeSpan _duration;
        private readonly double _start;
        private readonly double _weight;
        // 단계별 진행률이 전체 작업에서 차지하는 구간을 지정한다.
        public StageProgress(IProgress<FfmpegProgress>? target, TimeSpan duration, double start, double weight)
        { _target = target; _duration = duration; _start = start; _weight = weight; }
        // 단계 진행률을 전체 작업의 백분율과 처리 시간으로 환산한다.
        public void Report(FfmpegProgress value)
        {
            var percent = _start + Math.Clamp(value.Percentage, 0, 100) * _weight / 100;
            _target?.Report(new FfmpegProgress(TimeSpan.FromTicks((long)(_duration.Ticks * percent / 100)), percent));
        }
    }
}
