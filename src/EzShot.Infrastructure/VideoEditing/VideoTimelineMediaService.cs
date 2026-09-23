using System.Diagnostics;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.VideoEditing;

public enum VideoTimelineExportFormat { Mp4, Gif }

public sealed record VideoTimelineExportOptions
{
    public VideoTimelineExportFormat Format { get; init; } = VideoTimelineExportFormat.Mp4;
    public double Scale { get; init; } = 1;
    public int? FrameRate { get; init; }
    public int VideoBitrate { get; init; } = 8_000_000;
    public int PaletteSize { get; init; } = 256;
}

public sealed class VideoTimelineMediaService
{
    public const long PreviewCacheLimitBytes = 2L * 1024 * 1024 * 1024;
    private const int WaveformBucketCount = 1024;
    private readonly string _ffmpegPath;
    private readonly string _cacheRoot;
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, int> _previewLeases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<IReadOnlyList<string>, TimeSpan, IProgress<FfmpegProgress>?, CancellationToken, Task> _run;

    // FFmpeg 실행 파일과 디스크 미리보기 캐시의 위치를 지정한다.
    public VideoTimelineMediaService(string ffmpegPath, string cacheRoot)
        : this(ffmpegPath, cacheRoot, null) { }

    // 실제 파일 생성 없이 명령과 실패 처리를 검증할 실행기를 주입한다.
    internal VideoTimelineMediaService(string ffmpegPath, string cacheRoot,
        Func<IReadOnlyList<string>, TimeSpan, IProgress<FfmpegProgress>?, CancellationToken, Task>? runner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        _ffmpegPath = Path.GetFullPath(ffmpegPath);
        _cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        _run = runner ?? RunProcessAsync;
    }

    // 원본 프레임률과 별도 오디오 지연을 유지한 최대 720p 미리보기를 디스크에 만든다.
    public async Task<string> EnsurePreviewAsync(VideoAsset asset, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        var key = BuildPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? pending = null;
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            var target = Path.Combine(_cacheRoot, key + ".mp4");
            if (File.Exists(target) && new FileInfo(target).Length > 0)
            {
                File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
                TrimPreviewCache(target);
                return target;
            }
            PreparePreviewSpace(target, asset.Duration);
            pending = Path.Combine(_cacheRoot, key + "." + Guid.NewGuid().ToString("N") + ".mp4");
            var ratio = Math.Min(1d, Math.Min(1280d / asset.Width, 720d / asset.Height));
            var width = EvenDimension(asset.Width * ratio);
            var height = EvenDimension(asset.Height * ratio);
            var frames = checked((long)decimal.Round((decimal)asset.Duration.Ticks * asset.FrameRateNumerator /
                TimeSpan.TicksPerSecond / asset.FrameRateDenominator, 0, MidpointRounding.AwayFromZero));
            if (frames < 1) throw new InvalidDataException("미리보기 영상에 표시할 프레임이 없습니다.");
            var clip = new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration);
            var duration = TimeSpan.FromSeconds((double)frames * asset.FrameRateDenominator / asset.FrameRateNumerator);
            var arguments = BuildSegmentArguments(asset, clip, width, height, asset.FrameRateNumerator,
                asset.FrameRateDenominator, 1, frames, duration, asset.AudioKind != VideoAudioKind.None,
                pending, lossless: false);
            await _run(arguments, duration, null, cancellationToken).ConfigureAwait(false);
            await ValidateOutputAsync(pending, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(key, BuildPreviewKey(asset), StringComparison.Ordinal))
                throw new IOException("미리보기를 만드는 동안 원본 파일이 변경되었습니다. 다시 시도하세요.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pending, target, true);
            TrimPreviewCache(target);
            return target;
        }
        finally
        {
            try { if (pending is not null && File.Exists(pending)) File.Delete(pending); }
            finally { _previewGate.Release(); }
        }
    }

    // 재생 중인 프록시가 캐시 정리로 삭제되지 않도록 명시적인 사용권을 발급한다.
    public IDisposable AcquirePreviewLease(string previewPath)
    {
        var path = Path.GetFullPath(previewPath);
        lock (_cacheLock)
        {
            if (!IsPreviewCacheFile(path) || !File.Exists(path))
                throw new FileNotFoundException("사용할 미리보기 캐시가 없습니다.", path);
            _previewLeases[path] = _previewLeases.GetValueOrDefault(path) + 1;
            return new PreviewLease(this, path);
        }
    }

    // 첫 영상 프레임을 고정 크기의 작은 PNG로 디스크에 캐시한다.
    public async Task<string> EnsureThumbnailAsync(VideoAsset asset, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        var key = BuildPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? pending = null;
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            var target = Path.Combine(_cacheRoot, key + ".thumbnail.png");
            if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
            pending = Path.Combine(_cacheRoot, key + "." + Guid.NewGuid().ToString("N") + ".png");
            var args = CommonArguments();
            args.AddRange(["-i", asset.VideoPath, "-map", "0:v:0", "-an", "-vf",
                "scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2,setsar=1",
                "-frames:v", "1", "-update", "1", pending]);
            await _run(args, TimeSpan.Zero, null, cancellationToken).ConfigureAwait(false);
            await ValidateOutputAsync(pending, cancellationToken).ConfigureAwait(false);
            if (key != BuildPreviewKey(asset)) throw new IOException("대표 이미지를 만드는 동안 원본이 변경되었습니다.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pending, target, true);
            return target;
        }
        finally
        {
            try { if (pending is not null && File.Exists(pending)) File.Delete(pending); }
            finally { _previewGate.Release(); }
        }
    }

    // 1kHz 단일 채널 스트림의 최대 진폭을 고정 크기로 집계하여 작은 파형 배열을 반환한다.
    public async Task<float[]> GetWaveformAsync(VideoAsset asset, int buckets = 256, CancellationToken cancellationToken = default)
    {
        asset.Validate();
        if (buckets is < 1 or > WaveformBucketCount) throw new ArgumentOutOfRangeException(nameof(buckets), "파형 구간 수는 1~1024여야 합니다.");
        var key = BuildPreviewKey(asset);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? pending = null;
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            var target = Path.Combine(_cacheRoot, key + ".waveform.json");
            var peaks = await ReadWaveformCacheAsync(target, cancellationToken).ConfigureAwait(false);
            if (peaks is null)
            {
                var audioPath = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath;
                peaks = asset.AudioKind == VideoAudioKind.None || new FileInfo(audioPath).Length == 0
                    ? new float[WaveformBucketCount]
                    : await ReadWaveformProcessAsync(asset, cancellationToken).ConfigureAwait(false);
                if (key != BuildPreviewKey(asset)) throw new IOException("파형을 분석하는 동안 원본이 변경되었습니다.");
                pending = Path.Combine(_cacheRoot, key + "." + Guid.NewGuid().ToString("N") + ".json");
                await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                    await JsonSerializer.SerializeAsync(stream, peaks, cancellationToken: cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(pending, target, true);
            }
            var result = new float[buckets];
            for (var i = 0; i < peaks.Length; i++)
            {
                var bucket = Math.Min(buckets - 1, i * buckets / peaks.Length);
                result[bucket] = Math.Max(result[bucket], peaks[i]);
            }
            return result;
        }
        finally
        {
            try { if (pending is not null && File.Exists(pending)) File.Delete(pending); }
            finally { _previewGate.Release(); }
        }
    }

    // 오래된 프록시부터 회수하되 현재 생성한 파일과 활성 사용권은 상한 초과 상태에서도 유지한다.
    internal void TrimPreviewCache(string protectedPath, long byteLimit = PreviewCacheLimitBytes)
    {
        lock (_cacheLock)
        {
            if (!Directory.Exists(_cacheRoot) || (File.GetAttributes(_cacheRoot) & FileAttributes.ReparsePoint) != 0) return;
            var files = Directory.EnumerateFiles(_cacheRoot, "*.mp4", SearchOption.TopDirectoryOnly)
                .Where(IsPreviewCacheFile).Select(path => new FileInfo(path)).OrderBy(file => file.LastWriteTimeUtc).ToArray();
            // 사용권 해제 후에도 가장 최근의 단일 대용량 프록시는 다시 생성하지 않도록 유지한다.
            if (string.IsNullOrEmpty(protectedPath)) protectedPath = files.LastOrDefault()?.FullName ?? string.Empty;
            var bytes = files.Sum(file => file.Length);
            foreach (var file in files)
            {
                if (bytes <= byteLimit) break;
                if (string.Equals(file.FullName, protectedPath, StringComparison.OrdinalIgnoreCase) || _previewLeases.ContainsKey(file.FullName)) continue;
                try
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var length = file.Length;
                    file.Delete();
                    bytes -= length;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    // 캐시가 소유한 완성 프록시 파일 이름과 직접 상위 폴더를 검사한다.
    private bool IsPreviewCacheFile(string path)
    {
        var full = Path.GetFullPath(path);
        var name = Path.GetFileNameWithoutExtension(full);
        return string.Equals(Path.GetDirectoryName(full), _cacheRoot, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetExtension(full), ".mp4", StringComparison.OrdinalIgnoreCase) &&
            name.Length == 64 && name.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    // 예상 프록시 공간이 부족하면 이전 캐시를 회수하고 명확한 디스크 부족 오류를 반환한다.
    private void PreparePreviewSpace(string target, TimeSpan duration)
    {
        TrimPreviewCache(target);
        var estimate = checked((long)Math.Ceiling(duration.TotalSeconds * 530_000) + 16 * 1024 * 1024);
        var drive = new DriveInfo(Path.GetPathRoot(_cacheRoot)!);
        if (drive.AvailableFreeSpace >= estimate) return;
        var cacheBytes = Directory.EnumerateFiles(_cacheRoot, "*.mp4").Where(IsPreviewCacheFile).Sum(path => new FileInfo(path).Length);
        var deficit = estimate - drive.AvailableFreeSpace;
        TrimPreviewCache(target, Math.Max(0, cacheBytes - deficit));
        if (drive.AvailableFreeSpace < estimate)
            throw new IOException("미리보기 파일을 만들 디스크 공간이 부족합니다. 저장 공간을 확보한 뒤 다시 시도하세요. 원본은 보존됩니다.");
    }

    // 파형 캐시의 크기와 배열 내용을 제한하여 손상된 캐시를 안전하게 다시 생성한다.
    private static async Task<float[]?> ReadWaveformCacheAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 65536) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            var values = await JsonSerializer.DeserializeAsync<float[]>(stream, cancellationToken: token).ConfigureAwait(false);
            return values is { Length: WaveformBucketCount } && values.All(value => float.IsFinite(value) && value is >= 0 and <= 1) ? values : null;
        }
        catch (JsonException) { return null; }
    }

    // 별도 오디오 시차를 반영한 파형 추출 명령을 셸 인용 없이 구성한다.
    internal static IReadOnlyList<string> BuildWaveformArguments(VideoAsset asset)
    {
        var input = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath;
        var filter = "asetpts=PTS-STARTPTS,";
        if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset > TimeSpan.Zero)
            filter += "adelay=" + Number(asset.AudioOffset.TotalMilliseconds) + ":all=1,";
        else if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset < TimeSpan.Zero)
            filter += "atrim=start=" + Number(-asset.AudioOffset.TotalSeconds) + ",asetpts=PTS-STARTPTS,";
        // 고주파 음성이 1kHz 다운샘플링에서 사라지지 않도록 진폭을 정류한 뒤 축소한다.
        filter += "atrim=duration=" + Number(asset.Duration.TotalSeconds) + ",aformat=channel_layouts=mono,aeval=abs(val(0)),aresample=1000";
        return ["-hide_banner", "-loglevel", "error", "-nostdin", "-i", input, "-map", "0:a:0", "-vn", "-af", filter,
            "-ac", "1", "-ar", "1000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"];
    }

    // 오디오 전체를 저장하지 않고 표준 출력의 작은 버퍼를 즉시 파형으로 집계한다.
    private async Task<float[]> ReadWaveformProcessAsync(VideoAsset asset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(_ffmpegPath) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in BuildWaveformArguments(asset)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("오디오 파형 분석을 시작할 수 없습니다.");
        var errors = ReadErrorsAsync(process.StandardError);
        try
        {
            var peaks = await AggregateWaveformAsync(process.StandardOutput.BaseStream, asset.Duration, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("오디오 파형 분석에 실패했습니다.\n" + error);
            return peaks;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            throw;
        }
    }

    // 최대 8KiB 샘플 버퍼와 1024개 진폭만 유지하면서 임의 길이 음성을 집계한다.
    internal static async Task<float[]> AggregateWaveformAsync(Stream stream, TimeSpan duration, CancellationToken token)
    {
        var peaks = new float[WaveformBucketCount];
        var buffer = new byte[8192];
        var remaining = 0;
        long sample = 0;
        var expectedSamples = Math.Max(1d, duration.TotalSeconds * 1000);
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(remaining), token).ConfigureAwait(false);
            if (count == 0) break;
            var available = remaining + count;
            var complete = available / 4 * 4;
            for (var offset = 0; offset < complete; offset += 4)
            {
                var value = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset, 4));
                var bucket = (int)Math.Min(WaveformBucketCount - 1, sample / expectedSamples * WaveformBucketCount);
                if (float.IsFinite(value)) peaks[bucket] = Math.Max(peaks[bucket], Math.Min(1, Math.Abs(value)));
                sample++;
            }
            remaining = available - complete;
            buffer.AsSpan(complete, remaining).CopyTo(buffer);
        }
        if (remaining != 0) throw new InvalidDataException("오디오 파형 샘플이 불완전합니다.");
        return peaks;
    }

    // 클립을 순차 무손실 정규화한 다음 최종 파일을 한 번 인코딩하여 원자적으로 저장한다.
    public async Task ExportAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, IProgress<FfmpegProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateExport(project, assets, outputPath, options);
        cancellationToken.ThrowIfCancellationRequested();
        var target = Path.GetFullPath(outputPath);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var job = Path.Combine(parent, ".ezshot-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        try
        {
            var fpsNumerator = options.FrameRate ?? project.Settings.FrameRateNumerator;
            var fpsDenominator = options.FrameRate.HasValue ? 1 : project.Settings.FrameRateDenominator;
            var width = EvenDimension(project.Settings.Width * options.Scale);
            var height = EvenDimension(project.Settings.Height * options.Scale);
            var counts = CalculateSegmentFrameCounts(project, fpsNumerator, fpsDenominator);
            var totalFrames = counts.Sum();
            if (totalFrames == 0) throw new InvalidOperationException("출력할 영상 프레임이 없습니다.");
            var totalDuration = TimeSpan.FromSeconds((double)totalFrames * fpsDenominator / fpsNumerator);
            var hasAudio = project.Clips.Where((_, index) => counts[index] > 0)
                .Any(clip => assets[clip.AssetId].AudioKind != VideoAudioKind.None);
            var segments = new List<string>();
            long processedFrames = 0;
            for (var i = 0; i < project.Clips.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (counts[i] == 0) continue;
                var clip = project.Clips[i];
                var name = "segment-" + i.ToString("D6", CultureInfo.InvariantCulture) + ".nut";
                var duration = TimeSpan.FromSeconds((double)counts[i] * fpsDenominator / fpsNumerator);
                var stageProgress = new StageProgress(progress, totalDuration,
                    70d * processedFrames / totalFrames, 70d * counts[i] / totalFrames);
                await _run(BuildSegmentArguments(assets[clip.AssetId], clip, width, height, fpsNumerator,
                    fpsDenominator, project.Settings.PlaybackSpeed, counts[i], duration, hasAudio,
                    Path.Combine(job, name), lossless: true), duration, stageProgress, cancellationToken).ConfigureAwait(false);
                segments.Add("file " + name);
                processedFrames += counts[i];
            }
            var list = Path.Combine(job, "segments.txt");
            await File.WriteAllLinesAsync(list, segments, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var pending = Path.Combine(job, options.Format == VideoTimelineExportFormat.Mp4 ? "result.mp4" : "result.gif");
            if (options.Format == VideoTimelineExportFormat.Mp4)
            {
                var args = CommonArguments();
                args.AddRange(["-f", "concat", "-safe", "1", "-i", list, "-map", "0:v:0", "-c:v", "h264_mf",
                    "-b:v", options.VideoBitrate.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p"]);
                if (hasAudio) args.AddRange(["-map", "0:a:0", "-c:a", "aac", "-b:a", "192k"]);
                else args.Add("-an");
                args.AddRange(["-movflags", "+faststart", "-t", Number(totalDuration.TotalSeconds), pending]);
                await _run(args, totalDuration, new StageProgress(progress, totalDuration, 70, 29), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var palette = Path.Combine(job, "palette.png");
                var firstPass = CommonArguments();
                firstPass.AddRange(["-f", "concat", "-safe", "1", "-i", list, "-vf",
                    "palettegen=max_colors=" + options.PaletteSize.ToString(CultureInfo.InvariantCulture),
                    "-an", "-frames:v", "1", "-update", "1", palette]);
                await _run(firstPass, totalDuration, new StageProgress(progress, totalDuration, 70, 10), cancellationToken).ConfigureAwait(false);
                var secondPass = CommonArguments();
                secondPass.AddRange(["-f", "concat", "-safe", "1", "-i", list, "-i", palette,
                    "-lavfi", "[0:v][1:v]paletteuse=dither=none", "-an", "-loop", "0", pending]);
                await _run(secondPass, totalDuration, new StageProgress(progress, totalDuration, 80, 19), cancellationToken).ConfigureAwait(false);
            }
            await ValidateOutputAsync(pending, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(target)) File.Replace(pending, target, null);
            else File.Move(pending, target);
            progress?.Report(new FfmpegProgress(totalDuration, 100));
        }
        finally { DeleteJobDirectory(job, parent); }
    }

    // 누적 프레임 경계를 반올림하여 작은 클립마다 발생하는 시간 오차의 누적을 막는다.
    internal static long[] CalculateSegmentFrameCounts(VideoTimelineProject project, int numerator, int denominator)
    {
        var result = new long[project.Clips.Count];
        decimal ticks = 0;
        long previous = 0;
        for (var i = 0; i < project.Clips.Count; i++)
        {
            ticks += project.Clips[i].SourceOut.Ticks - project.Clips[i].SourceIn.Ticks;
            var end = checked((long)decimal.Round(ticks * numerator / denominator / TimeSpan.TicksPerSecond /
                (decimal)project.Settings.PlaybackSpeed, 0, MidpointRounding.AwayFromZero));
            result[i] = end - previous;
            previous = end;
        }
        return result;
    }

    // 영상 크기·시간·오디오를 동일한 규격으로 맞추는 구간 명령을 생성한다.
    internal static IReadOnlyList<string> BuildSegmentArguments(VideoAsset asset, VideoTimelineClip clip,
        int width, int height, int fpsNumerator, int fpsDenominator, double speed, long frames,
        TimeSpan duration, bool hasAudio, string output, bool lossless)
    {
        var args = CommonArguments();
        args.AddRange(["-i", asset.VideoPath]);
        if (hasAudio && asset.AudioKind == VideoAudioKind.Sidecar) args.AddRange(["-i", asset.AudioPath!]);
        var seconds = Number(duration.TotalSeconds);
        // 시작 직전 프레임을 버리지 않아 서로 다른 프레임률의 짧은 구간도 빈 영상이 되지 않게 한다.
        // fps는 음수 시각의 선행 프레임을 순차 소비하고 출력 시각 0부터만 내보내므로 메모리는 고정적이다.
        var video = "[0:v:0]setpts=PTS-STARTPTS,trim=end=" + Number(clip.SourceOut.TotalSeconds) +
            ",setpts=(PTS-" + Number(clip.SourceIn.TotalSeconds) + "/TB)/" + Number(speed) +
            ",tpad=stop_mode=clone:stop_duration=" + seconds + ",fps=" + fpsNumerator + "/" + fpsDenominator +
            ":start_time=0,trim=end_frame=" + frames + ",setpts=PTS-STARTPTS,scale=" + width + ":" + height +
            ":force_original_aspect_ratio=decrease,pad=" + width + ":" + height + ":(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p[v]";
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
        if (project.Clips.Count == 0) throw new ArgumentException("내보낼 클립이 없습니다.");
        if (!Enum.IsDefined(options.Format) || !double.IsFinite(options.Scale) || options.Scale <= 0 || options.Scale > 4 ||
            options.FrameRate is <= 0 or > 240 || options.VideoBitrate <= 0 || options.PaletteSize < 4 || options.PaletteSize > 256 ||
            project.Settings.Width * options.Scale > 8192 || project.Settings.Height * options.Scale > 8192)
            throw new ArgumentException("영상 내보내기 설정이 올바르지 않습니다.");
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

    // 원본 파일 상태와 오디오·프레임 설정을 포함한 미리보기 캐시 키를 계산한다.
    internal static string BuildPreviewKey(VideoAsset asset)
    {
        var video = new FileInfo(asset.VideoPath);
        if (!video.Exists) throw new FileNotFoundException("미리보기 원본이 없습니다.", asset.VideoPath);
        var fingerprint = $"preview-v1|{video.FullName}|{video.Length}|{video.LastWriteTimeUtc.Ticks}|{asset.Duration.Ticks}|{asset.Width}|{asset.Height}|{asset.FrameRateNumerator}/{asset.FrameRateDenominator}|{asset.AudioKind}|{asset.AudioOffset.Ticks}";
        if (asset.AudioPath is not null)
        {
            var audio = new FileInfo(asset.AudioPath);
            if (!audio.Exists) throw new FileNotFoundException("미리보기 오디오 원본이 없습니다.", asset.AudioPath);
            fingerprint += $"|{audio.FullName}|{audio.Length}|{audio.LastWriteTimeUtc.Ticks}";
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant();
    }

    // 생성된 결과의 크기와 실제 영상 디코딩 가능 여부를 확인한다.
    private async Task ValidateOutputAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new InvalidDataException("FFmpeg가 유효한 출력 파일을 만들지 못했습니다.");
        await _run(["-hide_banner", "-v", "error", "-xerror", "-nostdin", "-i", path, "-map", "0:v:0", "-frames:v", "1", "-f", "null", "-"],
            TimeSpan.Zero, null, token).ConfigureAwait(false);
    }

    // 인수를 셸 없이 전달하고 제한된 오류 출력과 진행률을 읽으며 취소 시 자식 프로세스를 종료한다.
    private async Task RunProcessAsync(IReadOnlyList<string> arguments, TimeSpan duration,
        IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(_ffmpegPath) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg를 시작할 수 없습니다.");
        var errors = ReadErrorsAsync(process.StandardError);
        var output = ReadProgressAsync(process.StandardOutput, duration, progress);
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(errors, output).ConfigureAwait(false);
            throw;
        }
        await Task.WhenAll(errors, output).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var error = await errors.ConfigureAwait(false);
            if (error.Contains("No space left", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("not enough space", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("disk full", StringComparison.OrdinalIgnoreCase))
                throw new IOException("영상 처리에 필요한 디스크 공간이 부족합니다. 원본 파일은 보존됩니다.");
            throw new InvalidOperationException("FFmpeg 영상 처리에 실패했습니다. 필요한 코덱 또는 필터를 확인하세요.\n" + error);
        }
        progress?.Report(new FfmpegProgress(duration, 100));
    }

    // FFmpeg 오류의 최근 일부만 유지하여 장시간 작업의 로그 메모리를 제한한다.
    private static async Task<string> ReadErrorsAsync(StreamReader reader)
    {
        var builder = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            builder.Append(buffer, 0, count);
            if (builder.Length > 16384) builder.Remove(0, builder.Length - 16384);
        }
        return builder.ToString();
    }

    // 진행 프로토콜의 출력 시각을 전체 단계 진행률로 변환한다.
    private static async Task ReadProgressAsync(StreamReader reader, TimeSpan duration, IProgress<FfmpegProgress>? progress)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds) && duration > TimeSpan.Zero)
            {
                var seconds = Math.Max(0, microseconds / 1_000_000d);
                progress?.Report(new FfmpegProgress(TimeSpan.FromSeconds(seconds), Math.Clamp(seconds / duration.TotalSeconds * 100, 0, 100)));
            }
        }
    }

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

    private sealed class PreviewLease : IDisposable
    {
        private VideoTimelineMediaService? _owner;
        private readonly string _path;
        // 캐시 사용권이 보호하는 프록시 경로를 보관한다.
        public PreviewLease(VideoTimelineMediaService owner, string path) { _owner = owner; _path = path; }
        // 마지막 사용자가 재생을 끝내면 이후 캐시 회수 대상에 포함한다.
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null) return;
            lock (owner._cacheLock)
            {
                if (--owner._previewLeases[_path] == 0) owner._previewLeases.Remove(_path);
            }
            owner.TrimPreviewCache(string.Empty);
        }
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
