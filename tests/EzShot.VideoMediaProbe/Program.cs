using System.Diagnostics;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Graphics.Imaging;

internal static class Program
{
    private static readonly List<object> Results = [];
    private static bool _skipThumbnails;

    // 창을 만들지 않고 합성·탐색·배속·수명과 출력 표식을 검증합니다.
    private static async Task<int> Main(string[] args)
    {
        var directory = Path.GetFullPath(args[0]);
        _skipThumbnails = args.Contains("--skip-thumbnails");
        try
        {
            var playbackOnly = args.Contains("--playback-only");
            if (!playbackOnly)
            {
                ValidateExport(directory);
                ValidateExport(directory, "concat-nut");
            }
            foreach (var count in playbackOnly ? new[] { 3, 3, 3 } : new[] { 3, 10, 100, 10 })
            {
                Results.Add(new { Stage = "before", Count = count, Resource = Resources() });
                await ProbeAsync(directory, count);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(2000);
                Results.Add(new { Stage = "released", Count = count, Resource = Resources() });
            }
            return 0;
        }
        catch (Exception error)
        {
            Results.Add(new { Stage = "failure", Error = error.ToString() });
            return 1;
        }
        finally
        {
            var json = JsonSerializer.Serialize(Results, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), json);
            Console.WriteLine(json);
        }
    }

    // 실제 프로세스의 전용 메모리·작업 집합·핸들 개수를 기록합니다.
    private static object Resources()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new { PrivateMiB = process.PrivateMemorySize64 / 1048576d, WorkingMiB = process.WorkingSet64 / 1048576d, Handles = process.HandleCount };
    }

    // 트림된 서로 다른 파일을 연결하고 이벤트 기반 재생·탐색을 측정합니다.
    private static async Task ProbeAsync(string directory, int count)
    {
        var composition = new MediaComposition();
        var files = new[] { "capture.mp4", "embedded.mp4", "silent.mp4" };
        var starts = new[] { 0.5, 1d, 2d };
        var watch = Stopwatch.StartNew();
        for (var index = 0; index < count; index++)
        {
            var sourcePath = Path.Combine(directory, files[index % 3]);
            if (count >= 10)
            {
                var distinctPath = Path.Combine(directory, $"source-{index:D3}.mp4");
                File.Copy(sourcePath, distinctPath, true);
                sourcePath = distinctPath;
            }
            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(sourcePath));
            clip.TrimTimeFromStart = TimeSpan.FromSeconds(starts[index % 3]);
            clip.TrimTimeFromEnd = clip.OriginalDuration - clip.TrimTimeFromStart - TimeSpan.FromSeconds(2);
            composition.Clips.Add(clip);
        }
        Results.Add(new { Stage = "composed", Count = count, Milliseconds = watch.Elapsed.TotalMilliseconds, Duration = composition.Duration.TotalSeconds, Resource = Resources() });
        if (count == 3 && !_skipThumbnails)
        {
            foreach (var position in new[] { 0.05, 1.95, 2.05, 3.95, 4.05, 5.95 })
            {
                using var thumbnail = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(position), 64, 36, VideoFramePrecision.NearestFrame);
                var decoder = await BitmapDecoder.CreateAsync(thumbnail);
                var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
                var offset = pixels.Length / 8 * 4;
                var color = pixels[offset + 2] > pixels[offset + 1] && pixels[offset + 2] > pixels[offset] ? 0 : pixels[offset + 1] > pixels[offset] ? 1 : 2;
                Results.Add(new { Stage = "thumbnail", Position = position, Color = color });
                if (color != (int)(position / 2)) throw new InvalidOperationException("합성 썸네일 컷 경계가 다릅니다.");
            }
        }
        using var player = new MediaPlayer { AutoPlay = false, IsMuted = true, IsVideoFrameServerEnabled = true };
        var frames = 0;
        // 창 없이 디코딩되는 영상 프레임의 이벤트 수를 누적합니다.
        player.VideoFrameAvailable += (_, _) => Interlocked.Increment(ref frames);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 미디어 열림·종료·오류 이벤트를 비동기 대기로 전달합니다.
        player.MediaOpened += (_, _) => opened.TrySetResult();
        player.MediaEnded += (_, _) => ended.TrySetResult();
        player.MediaFailed += (_, error) =>
        {
            var exception = new InvalidOperationException($"{error.Error}: {error.ErrorMessage} ({error.ExtendedErrorCode})");
            opened.TrySetException(exception);
            ended.TrySetException(exception);
        };
        var stream = composition.GeneratePreviewMediaStreamSource(640, 360);
        using var source = MediaSource.CreateFromMediaStreamSource(stream);
        watch.Restart();
        player.Source = source;
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Results.Add(new { Stage = "opened", Count = count, Milliseconds = watch.Elapsed.TotalMilliseconds, Duration = player.PlaybackSession.NaturalDuration.TotalSeconds, CanSeek = player.PlaybackSession.CanSeek, Resource = Resources() });
        foreach (var position in new[] { 0.25, 1.95, 2.05, 3.95, 4.05, count * 2d - 0.2 })
            await SeekAsync(player, count, position);
        foreach (var rate in new[] { 0.8, 1.37, 2.5 })
        {
            await SeekAsync(player, count, 0.1);
            player.PlaybackSession.PlaybackRate = rate;
            var start = player.PlaybackSession.Position;
            watch.Restart();
            player.Play();
            await Task.Delay(1000);
            player.Pause();
            Results.Add(new { Stage = "rate", Count = count, Requested = rate, Actual = player.PlaybackSession.PlaybackRate, Supported = player.PlaybackSession.IsSupportedPlaybackRateRange(rate, rate), AdvancedSeconds = (player.PlaybackSession.Position - start).TotalSeconds, WallSeconds = watch.Elapsed.TotalSeconds, Resource = Resources() });
        }
        player.PlaybackSession.PlaybackRate = 1;
        await SeekAsync(player, count, count == 3 ? 0.01 : count * 2d - 0.5);
        var sequentialStartFrames = frames;
        watch.Restart();
        player.Play();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Results.Add(new { Stage = "ended", Count = count, WallSeconds = watch.Elapsed.TotalSeconds, Position = player.PlaybackSession.Position.TotalSeconds, Frames = frames, SequentialFrameEvents = frames - sequentialStartFrames, Resource = Resources() });
        player.Source = null;
        composition.Clips.Clear();
    }

    // 탐색 완료 이벤트와 요청 위치 오차를 기록합니다.
    private static async Task SeekAsync(MediaPlayer player, int count, double seconds)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 이번 탐색의 완료만 대기 작업에 전달합니다.
        void OnSeekCompleted(MediaPlaybackSession sender, object args) => completed.TrySetResult();
        player.PlaybackSession.SeekCompleted += OnSeekCompleted;
        var watch = Stopwatch.StartNew();
        try
        {
            player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Results.Add(new { Stage = "seek", Count = count, Requested = seconds, Actual = player.PlaybackSession.Position.TotalSeconds, Milliseconds = watch.Elapsed.TotalMilliseconds });
        }
        finally { player.PlaybackSession.SeekCompleted -= OnSeekCompleted; }
    }

    // 최종 파일의 RGB 프레임과 PCM 구간을 분석하여 컷·지연·무음을 확인합니다.
    private static void ValidateExport(string directory, string prefix = "concat")
    {
        var rgb = File.ReadAllBytes(Path.Combine(directory, prefix + ".rgb"));
        var pcm = File.ReadAllBytes(Path.Combine(directory, prefix + ".pcm"));
        var transitions = new List<object>();
        var last = -1;
        for (var frame = 0; frame < rgb.Length / 3; frame++)
        {
            var span = rgb.AsSpan(frame * 3, 3);
            var color = span[0] > span[1] && span[0] > span[2] ? 0 : span[1] > span[2] ? 1 : 2;
            if (color != last) transitions.Add(new { Frame = frame, Seconds = frame / 30d, Color = color });
            last = color;
            if (color != frame / 60) throw new InvalidOperationException($"출력 {frame}번 프레임의 컷 색상이 다릅니다.");
        }
        var audio = new List<object>();
        foreach (var range in new[] { (0d, 0.20), (0.30, 1.90), (2.1, 3.9), (4.1, 5.9) })
        {
            var sum = 0d;
            var crossings = 0;
            short prior = 0;
            var start = (int)(range.Item1 * 48000);
            var end = Math.Min(pcm.Length / 2, (int)(range.Item2 * 48000));
            for (var index = start; index < end; index++)
            {
                var sample = BitConverter.ToInt16(pcm, index * 2);
                sum += (double)sample * sample;
                if (prior <= 0 && sample > 0) crossings++;
                prior = sample;
            }
            var rms = Math.Sqrt(sum / (end - start));
            var frequency = crossings / ((end - start) / 48000d);
            audio.Add(new { Start = range.Item1, End = range.Item2, Rms = rms, FrequencyEstimate = frequency });
            var expected = range.Item1 < 0.2 || range.Item1 > 4 ? 0 : range.Item1 < 2 ? 440 : 880;
            if ((expected == 0 && rms > 1) || (expected != 0 && (Math.Abs(frequency - expected) > 2 || rms < 1000)))
                throw new InvalidOperationException("출력 오디오 지연·주파수·무음 검증에 실패했습니다.");
        }
        Results.Add(new { Stage = "export", Prefix = prefix, Frames = rgb.Length / 3, VideoSeconds = rgb.Length / 90d, AudioSeconds = pcm.Length / 96000d, Transitions = transitions, Audio = audio });
        if (rgb.Length / 3 != 180 || transitions.Count != 3) throw new InvalidOperationException("출력 프레임 개수 또는 색상 컷 경계가 다릅니다.");
    }
}
