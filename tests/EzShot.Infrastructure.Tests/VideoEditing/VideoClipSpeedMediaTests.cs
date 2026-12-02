using EzShot.Infrastructure.Tests.Reference;
using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Xunit.Abstractions;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoClipSpeedMediaTests
{
    private readonly ITestOutputHelper output;

    // 실제 동기 및 피치 측정값을 검사 결과에 기록한다.
    public VideoClipSpeedMediaTests(ITestOutputHelper output) => this.output = output;

    // 이전 세 형식은 기본 배속으로 이관하고 클립 배속이 있는 형식은 지정한 값을 보존한다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task SchemaMigrationAndSpeedRoundTrip(int schema)
    {
        var folder = Path.Combine(Path.GetTempPath(), "EzShotClipSpeed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var asset = new VideoAsset { Duration = TimeSpan.FromSeconds(4) };
            var original = Project(asset, 2);
            var json = JsonSerializer.SerializeToNode(original)!;
            json["SchemaVersion"] = schema;
            if (schema < 4) json["Clips"]![0]!.AsObject().Remove("PlaybackSpeed");
            var path = Path.Combine(folder, "project.json");
            await File.WriteAllTextAsync(path, json.ToJsonString());
            var before = await File.ReadAllBytesAsync(path);
            var store = new VideoProjectStore(path);
            var loaded = (await store.LoadAsync())!;
            Assert.Equal(VideoTimelineProject.CurrentSchemaVersion, loaded.SchemaVersion);
            Assert.Equal(schema < 4 ? 1 : 2, loaded.Clips[0].PlaybackSpeed);
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
            var editor = new VideoTimelineEditor(loaded);
            editor.SetClipPlaybackSpeed(loaded.Clips[0].Id, 1.37);
            await store.SaveAsync(editor.Project);
            Assert.Equal(1.37, (await store.LoadAsync())!.Clips[0].PlaybackSpeed);
        }
        finally { Directory.Delete(folder, true); }
    }

    // 실제 필터 실행으로 배속 영상 프레임 수와 오디오 샘플 수 및 무음 선행 구간을 검증한다.
    [Theory]
    [InlineData(.5, .75)]
    [InlineData(2, .75)]
    [InlineData(2, 10)]
    [InlineData(1.37, -.25)]
    public async Task ActualMediaKeepsSampleAndFrameBoundaries(double speed, double offset)
    {
        var root = FindRoot();
        var ffmpeg = Path.Combine(root, "third_party", "ffmpeg", "bin", "ffmpeg.exe");
        Assert.True(File.Exists(ffmpeg), "실제 미디어 검증용 FFmpeg가 필요합니다.");
        var folder = Path.Combine(Path.GetTempPath(), "EzShotClipSpeed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var video = Path.Combine(folder, "source.mkv");
            var audio = Path.Combine(folder, "source.wav");
            await Run(ffmpeg, ["-y", "-f", "lavfi", "-i", "color=c=red:s=64x64:r=30:d=4", "-c:v", "ffv1", video]);
            await Run(ffmpeg, ["-y", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=4", "-c:a", "pcm_s16le", audio]);
            var asset = new VideoAsset { VideoPath = video, AudioPath = audio, AudioKind = VideoAudioKind.Sidecar,
                AudioOffset = TimeSpan.FromSeconds(offset), Duration = TimeSpan.FromSeconds(4), Width = 64, Height = 64, FrameRateNumerator = 30 };
            var project = Project(asset, speed);
            var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
            var mixed = Path.Combine(folder, "mix.w64");
            await Run(ffmpeg, LegacyCompositionAudio.BuildBatch(project, assets, project.Clips, null, mixed));
            var rawAudio = Path.Combine(folder, "audio.raw");
            await Run(ffmpeg, ["-y", "-i", mixed, "-f", "s16le", "-c:a", "pcm_s16le", rawAudio]);
            var bytes = await File.ReadAllBytesAsync(rawAudio);
            var expectedSamples = (long)Math.Round(VideoTimelineLayout.GetDuration(project).TotalSeconds * 48000, MidpointRounding.AwayFromZero);
            Assert.Equal(expectedSamples * 4, bytes.LongLength);
            var quietSamples = (int)(Math.Max(0, Math.Min(offset, 4)) / (speed * project.Settings.PlaybackSpeed) * 48000);
            if (offset >= 4) Assert.All(bytes, value => Assert.Equal(0, value));
            else
            {
                if (quietSamples > 4800) Assert.All(bytes.Take((quietSamples - 4800) * 4), value => Assert.Equal(0, value));
                Assert.Contains(bytes.Skip(Math.Max(0, quietSamples) * 4), value => value != 0);
            }
            var interval = Assert.Single(LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1));
            var rendered = Path.Combine(folder, "video.nut");
            await Run(ffmpeg, LegacyCompositionVideo.BuildCompositionVideoBatch(project, assets, interval, project.Clips,
                null, 64, 64, 30, 1, 1, rendered));
            var rawVideo = Path.Combine(folder, "video.raw");
            await Run(ffmpeg, ["-y", "-i", rendered, "-f", "rawvideo", "-pix_fmt", "rgb24", rawVideo]);
            Assert.Equal(interval.Frames * 64 * 64 * 3, new FileInfo(rawVideo).Length);
        }
        finally { Directory.Delete(folder, true); }
    }

    // 같은 원본 시각의 흰 화면과 440Hz 시작음을 사용해 두 배속 뒤의 동기와 피치를 측정한다.
    [Theory]
    [InlineData(.3)]
    [InlineData(1.37)]
    [InlineData(2)]
    public async Task ActualMediaPreservesPitchAndAudiovisualEventSync(double speed)
    {
        var ffmpeg = Path.Combine(FindRoot(), "third_party", "ffmpeg", "bin", "ffmpeg.exe");
        var folder = Path.Combine(Path.GetTempPath(), "EzShotClipSpeed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var video = Path.Combine(folder, "event.mkv");
            var audio = Path.Combine(folder, "tone.wav");
            await Run(ffmpeg, ["-y", "-f", "lavfi", "-i", "color=c=black:s=64x64:r=30:d=4",
                "-vf", "drawbox=x=0:y=0:w=iw:h=ih:color=white:t=fill:enable='gte(t,2)'", "-c:v", "ffv1", video]);
            await Run(ffmpeg, ["-y", "-f", "lavfi", "-i", "aevalsrc=if(gte(t\\,2)\\,0.5*sin(2*PI*440*t)\\,0):s=48000:d=4",
                "-c:a", "pcm_s16le", audio]);
            var asset = new VideoAsset { VideoPath = video, AudioPath = audio, AudioKind = VideoAudioKind.Sidecar,
                Duration = TimeSpan.FromSeconds(4), Width = 64, Height = 64, FrameRateNumerator = 30, Name = "동기 검사" };
            var project = Project(asset, speed);
            var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
            var service = new VideoTimelineMediaService(ffmpeg, Path.Combine(folder, "cache"));
            var playbackAudio = await service.EnsurePlaybackAudioAsync(project, assets);
            var rawAudio = Path.Combine(folder, "tone.raw");
            await Run(ffmpeg, ["-y", "-i", playbackAudio!, "-ac", "1", "-f", "s16le", "-c:a", "pcm_s16le", rawAudio]);
            var bytes = await File.ReadAllBytesAsync(rawAudio);
            var samples = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            var audioOnset = Array.FindIndex(samples, value => Math.Abs((int)value) > 1000) / 48000d;
            Assert.True(audioOnset >= 0, "출력 오디오의 시작음을 찾지 못했습니다.");
            var expected = 2 / (speed * 2);
            var frequency = MeasureToneFrequency(samples, expected + .12, 4 / (speed * 2) - .08);
            Assert.InRange(frequency, 440 * .99, 440 * 1.01);
            var interval = Assert.Single(LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1));
            var rendered = Path.Combine(folder, "event.nut");
            await Run(ffmpeg, LegacyCompositionVideo.BuildCompositionVideoBatch(project, assets, interval, project.Clips,
                null, 64, 64, 30, 1, 1, rendered));
            var rawVideo = Path.Combine(folder, "event.raw");
            await Run(ffmpeg, ["-y", "-i", rendered, "-f", "rawvideo", "-pix_fmt", "gray", rawVideo]);
            var pixels = await File.ReadAllBytesAsync(rawVideo);
            var firstWhite = Enumerable.Range(0, pixels.Length / (64 * 64)).First(index => pixels[index * 64 * 64] > 200);
            var videoOnset = firstWhite / 30d;
            var tolerance = 1 / 30d + .020;
            output.WriteLine($"클립 배속={speed}, 전체 배속=2, 주파수={frequency:F3}Hz, 영상 시작={videoOnset:F6}초, 오디오 시작={audioOnset:F6}초, 차이={Math.Abs(videoOnset - audioOnset) * 1000:F3}ms");
            Assert.InRange(Math.Abs(videoOnset - audioOnset), 0, tolerance);
            Assert.InRange(Math.Abs(videoOnset - expected), 0, tolerance);
            Assert.InRange(Math.Abs(audioOnset - expected), 0, tolerance);
        }
        finally { Directory.Delete(folder, true); }
    }

    // 안정 구간의 양의 영교차를 선형 보간하여 정수 주기 수의 피치를 측정한다.
    private static double MeasureToneFrequency(short[] samples, double start, double end)
    {
        var crossings = new List<double>();
        for (var index = Math.Max(1, (int)(start * 48000)); index < Math.Min(samples.Length, (int)(end * 48000)); index++)
            if (samples[index - 1] <= 0 && samples[index] > 0)
                crossings.Add(index - 1 + -(double)samples[index - 1] / (samples[index] - samples[index - 1]));
        Assert.True(crossings.Count > 20, "피치 측정에 필요한 안정된 파형이 부족합니다.");
        return (crossings.Count - 1) * 48000 / (crossings[^1] - crossings[0]);
    }

    // 작업 디렉터리와 관계없이 저장소의 실제 미디어 도구 위치를 찾는다.
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "third_party"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("저장소 경로를 찾을 수 없습니다.");
    }

    // 창을 띄우지 않고 실제 FFmpeg 필터를 실행하며 실패 내용을 보존한다.
    private static async Task Run(string executable, IReadOnlyList<string> args)
    {
        var info = new ProcessStartInfo(executable) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        await output;
    }

    // 클립 배속과 전체 배속이 다른 단일 클립 프로젝트를 만든다.
    private static VideoTimelineProject Project(VideoAsset asset, double speed)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 64, 64);
        var clip = new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration,
            TrackId: track.Id, PlacementId: placement.Id, PlaybackSpeed: speed);
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(64, 64, PlaybackSpeed: 2), [clip], TimeSpan.Zero, 80, [track], [placement]);
    }
}
