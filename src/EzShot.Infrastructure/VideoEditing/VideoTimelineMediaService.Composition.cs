using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    private const int CompositionBatchSize = 4;
    internal sealed record CompositionInterval(long StartFrame, long Frames, IReadOnlyList<VideoTimelineClip> Clips);
    internal sealed record CompositionLayerBatch(IReadOnlyList<VideoTimelineClip> Clips, Guid? EffectTrackId = null);

    // 공통 레이어 순서를 유지하며 효과 경계와 네 영상 제한에서 합성 작업을 나눕니다.
    internal static IReadOnlyList<CompositionLayerBatch> BuildCompositionLayerBatches(VideoTimelineProject project,
        CompositionInterval interval, int numerator, int denominator)
    {
        var result = new List<CompositionLayerBatch>();
        var pending = new List<VideoTimelineClip>();
        var effectTracks = project.EffectTracks.Where(t => t.IsVisible).Select(t => t.Id).ToHashSet();
        foreach (var layer in project.LayerOrder)
        {
            if (effectTracks.Contains(layer) && project.Effects.Any(e => e.TrackId == layer && e.IsVisible && e.Style.Opacity > 0 &&
                VideoEffectTiming.GetBoundaryFrame(e.Start, numerator, denominator) <= interval.StartFrame &&
                VideoEffectTiming.GetBoundaryFrame(e.End, numerator, denominator) > interval.StartFrame))
            {
                if (pending.Count > 0) { result.Add(new(pending.ToArray())); pending.Clear(); }
                if (result.Count == 0) result.Add(new([]));
                result.Add(new([], layer));
            }
            foreach (var clip in interval.Clips.Where(c => c.TrackId == layer))
            {
                pending.Add(clip);
                if (pending.Count == CompositionBatchSize) { result.Add(new(pending.ToArray())); pending.Clear(); }
            }
        }
        if (pending.Count > 0) result.Add(new(pending.ToArray()));
        if (result.Count == 0) result.Add(new([]));
        return result;
    }

    // 모든 클립 경계를 같은 출력 프레임 격자에 맞춘 뒤 동시에 활성인 구간으로 나눈다.
    internal static IReadOnlyList<CompositionInterval> CalculateCompositionIntervals(VideoTimelineProject project, int numerator, int denominator)
    {
        var ranges = project.Clips.Select(clip => (Clip: clip,
            Start: QuantizeCompositionTime(VideoTimelineLayout.GetClipStart(project, clip), numerator, denominator),
            End: QuantizeCompositionTime(VideoTimelineLayout.GetClipEnd(project, clip), numerator, denominator))).ToArray();
        var boundaries = ranges.SelectMany(range => new[] { range.Start, range.End })
            .Concat(project.Effects.SelectMany(effect => new[] { VideoEffectTiming.GetBoundaryFrame(effect.Start, numerator, denominator), VideoEffectTiming.GetBoundaryFrame(effect.End, numerator, denominator) }))
            .Append(QuantizeCompositionTime(VideoTimelineLayout.GetDuration(project), numerator, denominator)).Append(0L).Distinct().Order().ToArray();
        var order = project.LayerOrder.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var result = new List<CompositionInterval>();
        for (var index = 1; index < boundaries.Length; index++)
        {
            var start = boundaries[index - 1];
            var end = boundaries[index];
            if (end <= start) continue;
            result.Add(new(start, end - start, ranges.Where(range => range.Start <= start && range.End > start)
                .OrderBy(range => order[range.Clip.TrackId]).Select(range => range.Clip).ToArray()));
        }
        return result;
    }

    // 시간 경계를 누적 오차 없이 정수 프레임 번호로 반올림한다.
    private static long QuantizeCompositionTime(TimeSpan time, int numerator, int denominator) =>
        checked((long)decimal.Round((decimal)time.Ticks * numerator / denominator / TimeSpan.TicksPerSecond,
            0, MidpointRounding.AwayFromZero));

    // 내보내기와 같은 출력 시간축의 혼합 오디오를 재사용해 배속 중복 처리를 방지한다.
    public Task<string?> EnsurePlaybackAudioAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CancellationToken cancellationToken = default) =>
        EnsureCompositionAudioAsync(project, assets, cancellationToken);

    // 원본 파일 버전을 포함한 실제 혼합 오디오 계약을 준비된 재생본과 비교합니다.
    public static string GetPlaybackAudioKey(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets)
    {
        project = VideoPreviewCanonicalizer.Normalize(project, audio: true);
        var audible = GetAudibleCompositionClips(project, assets);
        return audible.Length == 0 ? "silent" : BuildCompositionAudioKey(project, assets, audible);
    }

    // 각 클립의 실효 배속을 한 번 적용한 출력 시간축의 합산 오디오를 제한하여 저장한다.
    public async Task<string?> EnsureCompositionAudioAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CancellationToken cancellationToken = default)
    {
        VideoTimelineEditor.Validate(project);
        project = VideoPreviewCanonicalizer.Normalize(project, audio: true);
        var duration = VideoTimelineLayout.GetDuration(project);
        var audible = GetAudibleCompositionClips(project, assets);
        if (audible.Length == 0) return null;
        var key = BuildCompositionAudioKey(project, assets, audible);
        await _previewGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? job = null;
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            var target = Path.Combine(_cacheRoot, key + ".wav");
            if (File.Exists(target) && new FileInfo(target).Length > 0)
            {
                File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
                TrimPreviewCache(target);
                return target;
            }
            PreparePreviewSpace(target, duration, 1_000_000);
            job = Path.Combine(_cacheRoot, ".ezshot-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            string? previous = null;
            for (var index = 0; index < audible.Length; index += CompositionBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var next = Path.Combine(job, "mix-" + index.ToString(CultureInfo.InvariantCulture) + ".w64");
                var args = BuildCompositionAudioBatch(project, assets, audible.Skip(index).Take(CompositionBatchSize).ToArray(), previous, next);
                await _run(args, duration, null, cancellationToken).ConfigureAwait(false);
                if (previous is not null) File.Delete(previous);
                previous = next;
            }
            var pending = Path.Combine(job, "result.wav");
            var finish = CommonArguments();
            finish.AddRange(["-i", previous!, "-map", "0:a:0", "-af",
                "alimiter=limit=0.95:level=false:latency=true,apad,atrim=duration=" + Number(duration.TotalSeconds),
                "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", "-rf64", "auto", pending]);
            await _run(finish, duration, null, cancellationToken).ConfigureAwait(false);
            if (!File.Exists(pending) || new FileInfo(pending).Length == 0) throw new InvalidDataException("혼합 오디오를 만들지 못했습니다.");
            await _run(["-hide_banner", "-v", "error", "-xerror", "-nostdin", "-i", pending, "-map", "0:a:0", "-t", "0.05", "-f", "null", "-"],
                TimeSpan.Zero, null, cancellationToken).ConfigureAwait(false);
            if (key != BuildCompositionAudioKey(project, assets, audible)) throw new IOException("혼합 오디오를 만드는 동안 원본 파일이 변경되었습니다.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(pending, target, true);
            TrimPreviewCache(target);
            return target;
        }
        finally
        {
            try { if (job is not null) DeleteJobDirectory(job, _cacheRoot); }
            finally { _previewGate.Release(); }
        }
    }

    // 원본 오디오와 트랙 음소거를 확인하여 실제 합산 대상만 선택한다.
    private static VideoTimelineClip[] GetAudibleCompositionClips(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets)
    {
        var muted = project.Tracks.Where(track => track.IsMuted).Select(track => track.Id).ToHashSet();
        return VideoPreviewCanonicalizer.Normalize(project, audio: true).Clips
            .Where(clip => !muted.Contains(clip.TrackId) && assets[clip.AssetId].AudioKind != VideoAudioKind.None).ToArray();
    }

    // 화면 배치는 제외하고 실효 배속을 결정하는 전체·클립 배속과 소리의 시간축을 캐시 키에 포함한다.
    internal static string BuildCompositionAudioKey(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        IReadOnlyList<VideoTimelineClip>? audible = null)
    {
        audible ??= GetAudibleCompositionClips(project, assets);
        var value = new StringBuilder("composition-audio-v6|48000|stereo|gain=1|limit=.95|latency=1|")
            .Append(VideoTimelineLayout.GetDuration(project).Ticks)
            .Append('|').Append(project.Settings.PlaybackSpeed.ToString("R", CultureInfo.InvariantCulture));
        foreach (var clip in audible)
            value.Append('|').Append(BuildPreviewKey(assets[clip.AssetId])).Append('|').Append(clip.Start.Ticks)
                .Append('|').Append(clip.SourceIn.Ticks).Append('|').Append(clip.SourceOut.Ticks)
                .Append('|').Append(clip.PlaybackSpeed.ToString("R", CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToString()))).ToLowerInvariant();
    }

    // 최대 네 원본과 앞 배치의 부동소수 합산을 열어 클리핑 없는 전체 시간축을 만든다.
    internal static IReadOnlyList<string> BuildCompositionAudioBatch(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, IReadOnlyList<VideoTimelineClip> clips, string? previous, string output)
    {
        var duration = VideoTimelineLayout.GetDuration(project);
        var args = CommonArguments();
        var graph = new StringBuilder();
        var labels = new StringBuilder();
        var input = 0;
        if (previous is not null)
        {
            args.AddRange(["-i", previous]);
            labels.Append("[0:a:0]");
            input++;
        }
        foreach (var clip in clips)
        {
            var asset = assets[clip.AssetId];
            var offset = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset.TotalSeconds : 0;
            var sourceStart = clip.SourceIn.TotalSeconds - offset;
            var length = (clip.SourceOut - clip.SourceIn).TotalSeconds;
            var lead = Math.Min(length, Math.Max(0, -sourceStart));
            var hasRange = lead < length;
            args.AddRange(["-ss", Number(hasRange ? Math.Max(0, sourceStart) : 0), "-t", Number(hasRange ? length - lead : .001),
                "-i", asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath]);
            var label = "a" + input;
            graph.Append('[').Append(input).Append(":a:0]asetpts=PTS-STARTPTS,aresample=48000,")
                .Append("aformat=sample_fmts=fltp:channel_layouts=stereo,");
            // 오디오와 겹치지 않는 구간도 입력 스트림을 검증하고 그 구간 전체를 무음으로 만든다.
            if (!hasRange) graph.Append("volume=0,");
            graph.Append("apad,atrim=duration=").Append(Number(hasRange ? length - lead : length))
                .Append(",asetpts=N/SR/TB[raw").Append(input).Append("];");
            if (hasRange && lead > 0)
                graph.Append("anullsrc=r=48000:cl=stereo,atrim=end_sample=").Append(AudioSample(lead))
                    .Append(",asetpts=N/SR/TB[lead").Append(input).Append("];[lead").Append(input)
                    .Append("][raw").Append(input).Append("]concat=n=2:v=0:a=1,");
            else graph.Append("[raw").Append(input).Append(']');
            var startSample = AudioSample(VideoTimelineLayout.GetClipStart(project, clip).TotalSeconds);
            var endSample = AudioSample(VideoTimelineLayout.GetClipEnd(project, clip).TotalSeconds);
            var speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip);
            graph.Append(speed == 1 ? "" : BuildTempoFilter(speed)).Append("apad,atrim=end_sample=")
                .Append(endSample - startSample).Append(",asetpts=N/SR/TB[sped").Append(input).Append("];");
            // 긴 시작 여백은 지연 버퍼 대신 순차 생성하는 무음 스트림으로 연결한다.
            if (startSample > 0)
                graph.Append("anullsrc=r=48000:cl=stereo,atrim=end_sample=").Append(startSample)
                    .Append(",asetpts=N/SR/TB[silence").Append(input).Append("];[silence").Append(input)
                    .Append("][sped").Append(input).Append("]concat=n=2:v=0:a=1,");
            else graph.Append("[sped").Append(input).Append(']');
            graph.Append("apad,asetpts=N/SR/TB,atrim=end_sample=").Append(AudioSample(duration.TotalSeconds))
                .Append('[').Append(label).Append("]; ");
            labels.Append('[').Append(label).Append(']');
            input++;
        }
        // 샘플 수로 시각을 다시 계산하여 지연된 첫 입력의 타임스탬프로 합산이 조기 종료되거나 무한 패딩되는 일을 막는다.
        graph.Append(labels).Append("amix=inputs=").Append(input).Append(":normalize=0:duration=longest:dropout_transition=0,")
            .Append("asetpts=N/SR/TB,atrim=duration=").Append(Number(duration.TotalSeconds)).Append("[mix]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[mix]", "-vn", "-c:a", "pcm_f32le", "-ar", "48000", "-ac", "2", output]);
        return args;
    }

    // 오디오 경계를 같은 48kHz 샘플 격자로 변환한다.
    private static long AudioSample(double seconds) => checked((long)Math.Round(seconds * 48000, MidpointRounding.AwayFromZero));

    // 연속 원본을 미리보기와 같이 정규화한 뒤 무손실 합성 구간을 최종 형식으로 인코딩합니다.
    private async Task ExportCompositionAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, IProgress<FfmpegProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        project = VideoPreviewCanonicalizer.Normalize(project);
        var target = Path.GetFullPath(outputPath);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var job = Path.Combine(parent, ".ezshot-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        IDisposable? audioLease = null;
        using var effects = project.Effects.Count == 0 ? null : new VideoEffectResources(_effectRasterizer ??
            throw new InvalidOperationException("효과 도형 렌더러가 연결되지 않았습니다."));
        try
        {
            var numerator = options.FrameRate ?? project.Settings.FrameRateNumerator;
            var denominator = options.FrameRate.HasValue ? options.FrameRateDenominator : project.Settings.FrameRateDenominator;
            var width = EvenDimension(project.Settings.Width * options.Scale);
            var height = EvenDimension(project.Settings.Height * options.Scale);
            var timeline = CalculateCompositionIntervals(project, numerator, denominator);
            var totalFrames = timeline.Sum(interval => interval.Frames);
            if (totalFrames == 0) throw new InvalidOperationException("출력할 영상 프레임이 없습니다.");
            var duration = TimeSpan.FromSeconds((double)totalFrames * denominator / numerator);
            var audio = options.Format == VideoTimelineExportFormat.Mp4
                ? await EnsureCompositionAudioAsync(project, assets, token).ConfigureAwait(false) : null;
            if (audio is not null) audioLease = AcquirePreviewLease(audio);
            var segments = new List<string>();
            long processed = 0;
            for (var index = 0; index < timeline.Count; index++)
            {
                var interval = timeline[index];
                effects?.BeginBatch();
                var intervalDuration = TimeSpan.FromSeconds((double)interval.Frames * denominator / numerator);
                string? previous = null;
                var batches = BuildCompositionLayerBatches(project, interval, numerator, denominator);
                for (var batch = 0; batch < batches.Count; batch++)
                {
                    var operation = batches[batch];
                    var output = Path.Combine(job, $"segment-{index:D6}-{batch:D6}.nut");
                    IReadOnlyList<string> args;
                    if (operation.EffectTrackId is { } effectTrack)
                    {
                        var effectArgs = CommonArguments();
                        effectArgs.AddRange(["-i", previous!]);
                        var graph = new StringBuilder();
                        var label = VideoEffectFilter.Append(graph, effectArgs, "0:v", project, interval.StartFrame, interval.Frames,
                            width, height, numerator, denominator, 1, effects!, options.Scale, options.Scale, effectTrack);
                        graph.Append('[').Append(label).Append("]format=yuv444p[v]");
                        effectArgs.AddRange(["-filter_complex", graph.ToString(), "-map", "[v]", "-an", "-c:v", "ffv1", "-threads:v", "1",
                            "-pix_fmt", "yuv444p", "-frames:v", interval.Frames.ToString(CultureInfo.InvariantCulture), output]);
                        args = effectArgs;
                    }
                    else args = BuildCompositionVideoBatch(project, assets, interval, operation.Clips,
                        previous, width, height, numerator, denominator, options.Scale, output);
                    var portion = 70d * interval.Frames / totalFrames / batches.Count;
                    await _run(args, intervalDuration, new StageProgress(progress, duration,
                        70d * processed / totalFrames + batch * portion, portion), token).ConfigureAwait(false);
                    if (previous is not null) File.Delete(previous);
                    previous = output;
                }
                segments.Add("file " + Path.GetFileName(previous!));
                // NUT의 마지막 패킷 시각을 길이로 오인하여 연결 경계의 한 프레임이 겹치지 않도록 명시한다.
                segments.Add("duration " + Number(intervalDuration.TotalSeconds));
                processed += interval.Frames;
            }
            var list = Path.Combine(job, "segments.txt");
            await File.WriteAllLinesAsync(list, segments, new UTF8Encoding(false), token).ConfigureAwait(false);
            var pending = Path.Combine(job, options.Format == VideoTimelineExportFormat.Mp4 ? "result.mp4" : "result.gif");
            if (options.Format == VideoTimelineExportFormat.Mp4)
            {
                var args = CommonArguments();
                args.AddRange(["-f", "concat", "-safe", "1", "-i", list]);
                if (audio is not null) args.AddRange(["-i", audio]);
                args.AddRange(["-map", "0:v:0", "-c:v", "h264_mf", "-b:v", options.VideoBitrate.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p"]);
                if (audio is not null) args.AddRange(["-map", "1:a:0", "-af", "apad,atrim=duration=" + Number(duration.TotalSeconds), "-c:a", "aac", "-b:a", "192k"]);
                else args.Add("-an");
                args.AddRange(["-movflags", "+faststart", "-t", Number(duration.TotalSeconds), pending]);
                await _run(args, duration, new StageProgress(progress, duration, 70, 29), token).ConfigureAwait(false);
            }
            else
            {
                var palette = Path.Combine(job, "palette.png");
                var first = CommonArguments();
                first.AddRange(["-f", "concat", "-safe", "1", "-i", list, "-vf", "palettegen=max_colors=" + options.PaletteSize.ToString(CultureInfo.InvariantCulture), "-an", "-frames:v", "1", "-update", "1", palette]);
                await _run(first, duration, new StageProgress(progress, duration, 70, 10), token).ConfigureAwait(false);
                var second = CommonArguments();
                second.AddRange(["-f", "concat", "-safe", "1", "-i", list, "-i", palette, "-lavfi", "[0:v][1:v]paletteuse=dither=none", "-an", "-loop", "0", pending]);
                await _run(second, duration, new StageProgress(progress, duration, 80, 19), token).ConfigureAwait(false);
            }
            await ValidateOutputAsync(pending, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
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

    // 미리보기와 같은 절대 표본 격자로 원본을 선택한 뒤 기존 444 색 공간과 배율로 합성합니다.
    internal static IReadOnlyList<string> BuildCompositionVideoBatch(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CompositionInterval interval, IReadOnlyList<VideoTimelineClip> clips,
        string? previous, int width, int height, int numerator, int denominator, double scale, string output)
    {
        var args = CommonArguments();
        args.AddRange(["-copyts", "-start_at_zero"]);
        var graph = new StringBuilder();
        var input = 0;
        var seconds = (double)interval.Frames * denominator / numerator;
        if (previous is null)
            graph.Append($"color=c={VideoEffectFilter.Background(project.BackgroundColor)}:s={width}x{height}:r={numerator}/{denominator},format=yuv444p,trim=end_frame={interval.Frames},setpts=PTS-STARTPTS[b0];");
        else
        {
            args.AddRange(["-i", previous]);
            graph.Append("[0:v:0]setpts=PTS-STARTPTS,format=yuv444p[b0];");
            input++;
        }
        for (var index = 0; index < clips.Count; index++, input++)
        {
            var clip = clips[index];
            var asset = assets[clip.AssetId];
            var placement = project.Placements.Single(item => item.Id == clip.PlacementId);
            var speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip);
            var outputTime = TimeSpan.FromTicks(checked((long)decimal.Round((decimal)interval.StartFrame * denominator * TimeSpan.TicksPerSecond / numerator)));
            var sourceStart = VideoTimelineLayout.GetSourceTime(project, clip, outputTime).TotalSeconds;
            // 이전 키프레임을 포함하고 컷을 입력 EOF로 만들지 않아 긴 VFR 간격에서도 표본을 보존합니다.
            var preroll = 2d * asset.FrameRateDenominator / asset.FrameRateNumerator;
            var seek = Math.Max(0, sourceStart - preroll);
            args.AddRange(["-ss", Number(seek), "-noaccurate_seek", "-i", asset.VideoPath]);
            var x = Math.Round((placement.X - project.CanvasBounds.X) * scale, MidpointRounding.AwayFromZero);
            var y = Math.Round((placement.Y - project.CanvasBounds.Y) * scale, MidpointRounding.AwayFromZero);
            var contentWidth = Math.Max(1, (int)Math.Round(placement.Width * scale, MidpointRounding.AwayFromZero));
            var contentHeight = Math.Max(1, (int)Math.Round(placement.Height * scale, MidpointRounding.AwayFromZero));
            // 회전 적용 뒤의 실제 표시 비율을 사용하여 비정방형 픽셀도 중앙에 정확히 배치한다.
            var sizing = placement.Stretch ? $"{contentWidth}:{contentHeight}" :
                $"w='max(1,round(if(gt(dar,{contentWidth}/{contentHeight}),{contentWidth},{contentHeight}*dar)))':h='max(1,round(if(gt(dar,{contentWidth}/{contentHeight}),{contentWidth}/dar,{contentHeight})))'";
            var overlayX = placement.Stretch ? Number(x) : $"{Number(x)}+({contentWidth}-overlay_w)/2";
            var overlayY = placement.Stretch ? Number(y) : $"{Number(y)}+({contentHeight}-overlay_h)/2";
            graph.Append('[').Append(input).Append(":v:0]settb=AVTB,setpts=(PTS-(")
                .Append(Number((double)(VideoPreviewCanonicalizer.SourceOriginTicks(clip) / TimeSpan.TicksPerSecond))).Append(")/TB)/").Append(Number(speed))
                .Append(",fps=").Append(numerator).Append('/').Append(denominator).Append(":start_time=")
                .Append(Number((double)interval.StartFrame * denominator / numerator)).Append(":eof_action=pass,trim=end_frame=").Append(interval.Frames)
                .Append(",setpts=PTS-STARTPTS")
                .Append(VideoCropFilter.Create(placement.Crop))
                .Append(",scale=").Append(sizing).Append(",setsar=1,format=yuv444p[v").Append(index).Append("];")
                .Append("[b").Append(index).Append("][v").Append(index).Append("]overlay=x=").Append(overlayX).Append(":y=").Append(overlayY)
                .Append(":format=yuv444:eof_action=pass:repeatlast=0[b").Append(index + 1).Append("];");
        }
        graph.Append("[b").Append(clips.Count).Append("]trim=end_frame=").Append(interval.Frames).Append(",setpts=PTS-STARTPTS,setsar=1[v]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[v]", "-an", "-c:v", "ffv1", "-threads:v", "1", "-pix_fmt", "yuv444p", "-t", Number(seconds), output]);
        return args;
    }
}
