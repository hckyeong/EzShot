using EzShot.Infrastructure.Tests.Reference;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoTimelineMediaServiceTests : IDisposable
{
    // 연속 컷은 템포 처리와 출력 디코더를 추가로 나누지 않고 같은 오디오 계약을 재사용합니다.
    [Theory]
    [InlineData(.5)]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ContinuousCutSharesAudioAndOneExportVideoSpan(double speed)
    {
        var asset = Asset() with { Duration = TimeSpan.FromSeconds(4), AudioKind = VideoAudioKind.Embedded };
        var project = Project([Clip(asset) with { PlaybackSpeed = speed }]);
        var editor = new VideoTimelineEditor(project);
        Assert.True(editor.Split(TimeSpan.FromSeconds(1), project.Clips[0].Id));
        var split = editor.Project;
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        Assert.Equal(VideoTimelineMediaService.GetPlaybackAudioKey(project, assets), VideoTimelineMediaService.GetPlaybackAudioKey(split, assets));
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        var audio = await service.EnsurePlaybackAudioAsync(project, assets);
        var count = calls.Count;
        Assert.Equal(audio, await service.EnsurePlaybackAudioAsync(split, assets));
        Assert.Equal(count, calls.Count);
        await service.ExportAsync(split, assets, Path.Combine(_root, "continuous.mp4"), new());
        Assert.Empty(calls);
        Assert.Single(Assert.Single(_videoCalls).Plan.Videos);
        Assert.Single(_audioCalls);
        Assert.Single(_audioCalls[0].Clips);
    }

    // 소수 FPS의 분모가 Rust 합성·출력 계획에 그대로 전달되는지 확인합니다.
    [Fact]
    public async Task Export_PreservesFractionalFrameRate()
    {
        var asset = Asset();
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        await service.ExportAsync(Project([Clip(asset)]), new Dictionary<Guid, VideoAsset> { [asset.Id] = asset },
            Path.Combine(_root, "fractional.mp4"), new() { FrameRate = 2997, FrameRateDenominator = 100 });
        Assert.Empty(calls);
        Assert.Equal(2997u, Assert.Single(_videoCalls).Plan.Settings.FrameRateNumerator);
        Assert.Equal(100u, _videoCalls[0].Plan.Settings.FrameRateDenominator);
    }

    // 잘못된 분모와 실제 FPS 범위는 FFmpeg 실행 전 거절합니다.
    [Theory]
    [InlineData(30, 0)]
    [InlineData(1, 100)]
    [InlineData(24100, 100)]
    public async Task Export_RejectsInvalidRationalRate(int numerator, int denominator)
    {
        var asset = Asset();
        var service = Service((_, _, _, _) => throw new InvalidOperationException("실행되면 안 됩니다."));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.ExportAsync(Project([Clip(asset)]),
            new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, Path.Combine(_root, "invalid.mp4"),
            new() { FrameRate = numerator, FrameRateDenominator = denominator }));
    }

    // 서로 상쇄되는 배속은 영상·음향을 원속도로 유지하고 출력 여백만 전체 배속으로 변환한다.
    [Fact]
    public async Task EffectiveUnitySpeedExportsWithoutSecondTempoAndPreservesOutputGap()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var project = Project([Clip(asset) with { PlaybackSpeed = .5, GapBefore = TimeSpan.FromSeconds(2) }], new(640, 360, PlaybackSpeed: 2));
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        var previewAudio = await service.EnsurePlaybackAudioAsync(project, assets);
        var count = calls.Count;
        Assert.Equal(previewAudio, await service.EnsureCompositionAudioAsync(project, assets));
        Assert.Equal(count, calls.Count);
        await service.ExportAsync(project, assets, Path.Combine(_root, "effective-unity.mp4"), new());
        Assert.Empty(calls);
        Assert.Equal(1, Assert.Single(Assert.Single(_videoCalls).Plan.Videos).Speed);
        var audioCall = Assert.Single(_audioCalls);
        var audioClip = Assert.Single(audioCall.Clips);
        Assert.Equal(1, audioClip.Speed);
        Assert.Equal(TimeSpan.FromSeconds(1).Ticks, audioClip.StartTicks);
        Assert.Equal(TimeSpan.FromSeconds(4).Ticks, audioCall.Duration);
        Assert.Equal(TimeSpan.FromSeconds(4), VideoTimelineLayout.GetDuration(project));
    }

    // 배속 재생 캐시는 제한기를 중복 적용하지 않고 동일한 동시 요청과 배치 변경에서 재사용한다.
    [Theory]
    [InlineData(1)]
    [InlineData(1.37)]
    [InlineData(2)]
    public async Task PlaybackAudioAppliesTempoOnceAndReusesCache(double speed)
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var project = Project([Clip(asset)], new(640, 360, PlaybackSpeed: speed));
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        var outputs = await Task.WhenAll(service.EnsurePlaybackAudioAsync(project, assets), service.EnsurePlaybackAudioAsync(project, assets));
        Assert.Equal(outputs[0], outputs[1]);
        Assert.Equal(speed, Assert.Single(Assert.Single(_audioCalls).Clips).Speed);
        var count = calls.Count;
        var transformed = new VideoTimelineProject(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings, project.Clips, TimeSpan.Zero, 80,
            project.Tracks, [project.Placements[0] with { X = -45, Width = 128 }]);
        Assert.Equal(outputs[0], await service.EnsurePlaybackAudioAsync(transformed, assets));
        Assert.Equal(count, calls.Count);
        using var lease = service.AcquirePreviewLease(outputs[0]!);
        Assert.Single(_audioCalls);
    }

    // 다른 배속의 혼합 작업 취소는 기존 출력 캐시를 보존하고 미완성 파일만 제거한다.
    [Fact]
    public async Task PlaybackAudioCancellationPreservesRawMix()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var project = Project([Clip(asset)], new(640, 360, PlaybackSpeed: 2));
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var cancel = false;
        _audioOverride = (_, _, path, token) => cancel ? throw new OperationCanceledException() : File.WriteAllTextAsync(path, "결과", token);
        var service = Service(async (args, _, _, token) =>
        {
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        var raw = await service.EnsureCompositionAudioAsync(project, assets);
        cancel = true;
        var editor = new VideoTimelineEditor(project);
        editor.SetSettings(project.Settings with { PlaybackSpeed = 3 });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EnsurePlaybackAudioAsync(editor.Project, assets));
        Assert.True(File.Exists(raw));
        Assert.Equal(new[] { raw }, Directory.GetFiles(Path.Combine(_root, "cache")));
    }

    // 실측한 최소 크기와 H.264 매크로블록 상한의 양쪽 경계를 검증한다.
    [Theory]
    [InlineData(34, 34, true)]
    [InlineData(32, 64, false)]
    [InlineData(8192, 4352, true)]
    [InlineData(8192, 4368, false)]
    [InlineData(8194, 64, false)]
    public void CanvasValidationMatchesEncoderBoundaries(int width, int height, bool accepted)
    {
        if (accepted) VideoTimelineMediaService.ValidateCanvasSize(width, height);
        else Assert.Throws<ArgumentException>(() => VideoTimelineMediaService.ValidateCanvasSize(width, height));
    }

    // 혼합 오디오 작업이 취소되면 완성 캐시와 임시 폴더를 남기지 않는다.
    [Fact]
    public async Task CompositionAudioCancellationRemovesJobFiles()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        _audioOverride = async (_, _, path, token) =>
        {
            await File.WriteAllTextAsync(path, "미완성", token);
            throw new OperationCanceledException();
        };
        var service = Service((_, _, _, _) => throw new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EnsureCompositionAudioAsync(Project([Clip(asset)]),
            new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "cache")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "cache")));
    }

    // 겹치는 트랙을 공통 프레임 경계로 나누고 뒤에서 앞으로 합성한다.
    [Fact]
    public void CompositionIntervalsRespectTrackOrderAndSharedBoundaries()
    {
        var asset = Asset();
        var tracks = new[] { new VideoTimelineTrack(Guid.NewGuid(), "뒤"), new VideoTimelineTrack(Guid.NewGuid(), "앞") };
        var placement = new VideoPlacement(Guid.NewGuid(), -13, -7, 640, 360);
        var clips = new[] { Clip(asset) with { TrackId = tracks[1].Id, PlacementId = placement.Id, Start = TimeSpan.FromSeconds(.5) },
            Clip(asset) with { TrackId = tracks[0].Id, PlacementId = placement.Id } };
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(640, 360, PlaybackSpeed: 2), clips, TimeSpan.Zero, 80, tracks, [placement]);
        var intervals = LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1);
        Assert.Equal(new long[] { 8, 37, 8 }, intervals.Select(interval => interval.Frames));
        Assert.Equal(new[] { clips[1].Id, clips[0].Id }, intervals[1].Clips.Select(clip => clip.Id));
    }

    // 화면 배치만 바뀌면 캐시를 재사용하고 전체 배속 또는 음소거 변경은 새 캐시를 생성한다.
    [Fact]
    public void CompositionAudioKeyIgnoresGeometryButIncludesSpeedAndMute()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var project = Project([Clip(asset)]);
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var transformed = new VideoTimelineProject(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings, project.Clips,
            TimeSpan.Zero, 100, project.Tracks, [project.Placements[0] with { X = -117, Width = 200 }]);
        var muted = new VideoTimelineProject(project.ProjectId, VideoTimelineProject.CurrentSchemaVersion, project.Settings, project.Clips,
            TimeSpan.Zero, 80, [project.Tracks[0] with { IsMuted = true }], project.Placements);
        Assert.Equal(VideoTimelineMediaService.BuildCompositionAudioKey(project, assets), VideoTimelineMediaService.BuildCompositionAudioKey(transformed, assets));
        Assert.NotEqual(VideoTimelineMediaService.BuildCompositionAudioKey(project, assets), VideoTimelineMediaService.BuildCompositionAudioKey(muted, assets));
        var editor = new VideoTimelineEditor(project);
        editor.SetSettings(project.Settings with { PlaybackSpeed = 2 });
        Assert.NotEqual(VideoTimelineMediaService.BuildCompositionAudioKey(project, assets), VideoTimelineMediaService.BuildCompositionAudioKey(editor.Project, assets));
    }

    // 여러 원본의 불변 계획을 한 번 전달하고 완성 캐시의 재사용·사용권을 보존합니다.
    [Fact]
    public async Task CompositionAudioUsesBoundedInputsSingleLimiterAndCacheLease()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var project = Project(Enumerable.Range(0, 9).Select(_ => Clip(asset)).ToArray());
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var output = await service.EnsureCompositionAudioAsync(project, assets);
        Assert.NotNull(output);
        Assert.Empty(calls);
        Assert.Equal(9, Assert.Single(_audioCalls).Clips.Length);
        var count = calls.Count;
        Assert.Equal(output, await service.EnsureCompositionAudioAsync(project, assets));
        Assert.Equal(count, calls.Count);
        Assert.Single(_audioCalls);
        using (service.AcquirePreviewLease(output!))
        {
            service.TrimPreviewCache(Path.Combine(_root, "다른파일"), 0);
            Assert.True(File.Exists(output));
        }
    }

    // 빈 구간과 영상 구간을 같은 누적 프레임 경계로 배분한다.
    [Fact]
    public void GapFramesShareTheCumulativeTimeAxis()
    {
        var asset = Asset();
        var project = Project([Clip(asset) with { GapBefore = TimeSpan.FromSeconds(2) },
            Clip(asset) with { GapBefore = TimeSpan.FromSeconds(1) }], new(640, 360, 30000, 1001, 2));
        var segments = LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1);
        Assert.Equal(new long[] { 30, 45, 15, 45 }, segments.Select(segment => segment.Frames));
        Assert.Empty(segments[0].Clips);
        Assert.Empty(segments[2].Clips);
        Assert.Equal(135, segments.Sum(segment => segment.Frames));
    }

    // Rust 계획은 영상 사이 빈 프레임을 배경으로 유지하고 같은 시간축의 무음을 준비합니다.
    [Fact]
    public async Task ExportIncludesBlackSilentGapSegments()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        await service.ExportAsync(Project([Clip(asset), Clip(asset) with { GapBefore = TimeSpan.FromSeconds(2) }]),
            new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, Path.Combine(_root, "gap.mp4"), new());
        Assert.Empty(calls);
        var render = Assert.Single(_videoCalls);
        Assert.Equal(0xFF000000u, render.Plan.Settings.BackgroundArgb);
        Assert.Equal(240, render.Plan.TotalFrames);
        Assert.Equal(new long[] { 0, 150 }, render.Plan.Videos.Select(layer => layer.StartFrame));
        Assert.Equal(new long[] { 90, 240 }, render.Plan.Videos.Select(layer => layer.EndFrame));
        var audioCall = Assert.Single(_audioCalls);
        Assert.Equal(2, audioCall.Clips.Length);
        Assert.Equal(TimeSpan.FromSeconds(5).Ticks, audioCall.Clips[1].StartTicks);
        Assert.Equal(TimeSpan.FromSeconds(8).Ticks, audioCall.Duration);
        Assert.NotNull(render.Audio);
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot-media-" + Guid.NewGuid().ToString("N"));
    private readonly List<(NativeAudioClip[] Clips, long Duration)> _audioCalls = [];
    private Func<IReadOnlyList<NativeAudioClip>, long, string, CancellationToken, Task>? _audioOverride;
    private readonly List<(NativeVideoCompositionPlan Plan, string? Audio, int Bitrate)> _videoCalls = [];
    private NativeMp4CompositionRenderer? _videoOverride;
    // 검사가 사용할 독립 폴더를 만든다.
    public VideoTimelineMediaServiceTests() => Directory.CreateDirectory(_root);

    // 별도 오디오 지연과 원본 트림 및 속도 변경을 명령에 반영한다.
    [Fact]
    public void Segment_SidecarOffsetAndTempoAreExplicit()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = FilePath("audio.wav"), AudioOffset = TimeSpan.FromMilliseconds(750) };
        var args = VideoTimelineMediaService.BuildSegmentArguments(asset, new(Guid.NewGuid(), asset.Id, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(2.5)),
            640, 360, 30, 1, 4, 15, TimeSpan.FromSeconds(.5), true, FilePath("segment.nut"), true);
        var filter = args[args.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("adelay=750:all=1", filter);
        Assert.Contains("atrim=start=0.5:end=2.5", filter);
        Assert.Contains("atempo=2,atempo=2", filter);
        Assert.Contains("trim=end_frame=15", filter);
        Assert.Contains("ffv1", args);
        Assert.Contains("pcm_s16le", args);
        Assert.Contains(asset.AudioPath!, args);
    }

    // 오디오가 빠른 원본은 앞부분을 잘라 영상 기준 시각에 맞춘다.
    [Fact]
    public void Segment_NegativeAudioOffsetTrimsAudio()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = FilePath("audio.wav"), AudioOffset = TimeSpan.FromSeconds(-.25) };
        var args = VideoTimelineMediaService.BuildSegmentArguments(asset, Clip(asset), 640, 360, 30, 1, 1, 90, TimeSpan.FromSeconds(3), true, FilePath("out.nut"), true);
        Assert.Contains(args, item => item.Contains("atrim=start=0.25,asetpts=PTS-STARTPTS"));
    }

    // 클립별 반올림을 누적하지 않고 전체 길이와 일치하는 프레임 수를 배분한다.
    [Fact]
    public void FrameCounts_UseCumulativeBoundaries()
    {
        var asset = Asset();
        var clips = Enumerable.Range(0, 10).Select(_ => new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, TimeSpan.FromMilliseconds(50))).ToArray();
        var project = Project(clips, new(640, 360, 30, 1, 1));
        var counts = LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1).Select(interval => interval.Frames).ToArray();
        Assert.Equal(15, counts.Sum());
        Assert.Contains(1L, counts);
        Assert.Contains(2L, counts);
    }

    // 원본과 별도 오디오 경로를 최종 출력으로 지정할 수 없다.
    [Fact]
    public async Task Export_RejectsAllOriginalPathsBeforeRunning()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = FilePath("audio.wav") };
        var calls = 0;
        var service = Service((_, _, _, _) => { calls++; return Task.CompletedTask; });
        var project = Project([Clip(asset)]);
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync(project, assets, asset.VideoPath, new()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync(project, assets, asset.AudioPath!, new()));
        Assert.Equal(0, calls);
    }

    // 실패한 내보내기는 기존 결과와 원본을 그대로 두고 해당 작업 파일만 정리한다.
    [Fact]
    public async Task Export_FailurePreservesExistingOutputAndSources()
    {
        var asset = Asset();
        var target = FilePath("existing.mp4");
        _videoOverride = (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("검사 실패");
        var service = Service((_, _, _, _) => throw new InvalidOperationException("검사 실패"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync(Project([Clip(asset)]),
            new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, target, new()));
        Assert.Equal("원본", await File.ReadAllTextAsync(target));
        Assert.True(File.Exists(asset.VideoPath));
        Assert.Empty(Directory.GetDirectories(_root, ".ezshot-export-*"));
    }

    // 취소된 내보내기는 기존 출력과 원본을 변경하지 않는다.
    [Fact]
    public async Task Export_CancellationPreservesOutput()
    {
        var asset = Asset();
        var target = FilePath("existing.mp4");
        using var cancellation = new CancellationTokenSource();
        _videoOverride = (_, _, _, _, _, _, _, token) => { cancellation.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        var service = Service((_, _, _, token) => { cancellation.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExportAsync(Project([Clip(asset)]),
            new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, target, new(), cancellationToken: cancellation.Token));
        Assert.Equal("원본", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetDirectories(_root, ".ezshot-export-*"));
    }

    // 모든 구간을 하나의 Rust 출력에 전달하고 파일 게시 뒤에만 백 퍼센트를 보고합니다.
    [Fact]
    public async Task Export_SequentialSegmentsAndAtomicCompletion()
    {
        var asset = Asset();
        var calls = new List<IReadOnlyList<string>>();
        var progress = new ProgressRecorder();
        var service = Service(async (args, duration, reporter, token) =>
        {
            calls.Add(args);
            reporter?.Report(new FfmpegProgress(duration / 2, 50));
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
            reporter?.Report(new FfmpegProgress(duration, 100));
        });
        var output = Path.Combine(_root, "result.mp4");
        await service.ExportAsync(Project([Clip(asset), Clip(asset)]), new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, output, new(), progress);
        Assert.Empty(calls);
        var render = Assert.Single(_videoCalls);
        Assert.Equal(2, render.Plan.Videos.Length);
        Assert.Equal(180, render.Plan.TotalFrames);
        Assert.Null(render.Audio);
        Assert.Equal("결과", await File.ReadAllTextAsync(output));
        Assert.Equal(100, progress.Values[^1]);
        Assert.Equal(progress.Values.OrderBy(value => value), progress.Values);
        Assert.DoesNotContain(100d, progress.Values.Take(progress.Values.Count - 1));
    }

    // GIF는 외부 명령 없이 출력 계획과 선택한 색상 수를 Rust 기록기로 전달합니다.
    [Fact]
    public async Task Export_GifUsesNativeGlobalPalette()
    {
        var asset = Asset();
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        await service.ExportAsync(Project([Clip(asset)]), new Dictionary<Guid, VideoAsset> { [asset.Id] = asset },
            Path.Combine(_root, "result.gif"), new() { Format = VideoTimelineExportFormat.Gif, PaletteSize = 128 });
        Assert.Empty(calls);
        Assert.Equal(128, Assert.Single(_gifCalls).Colors);
        Assert.Equal(90, _gifCalls[0].Plan.TotalFrames);
        Assert.Empty(_audioCalls);
    }

    // 낮은 출력 프레임률에서도 원본 시간축의 오디오는 보존하고 남은 영상 프레임을 할당한다.
    [Fact]
    public async Task Export_SubframeClipsKeepAssignedFrameAndSkipAbsentAudio()
    {
        var silent = Asset();
        var audio = Asset() with { AudioKind = VideoAudioKind.Embedded };
        var clips = new[] { audio, silent, silent }.Select(asset => new VideoTimelineClip(
            Guid.NewGuid(), asset.Id, TimeSpan.Zero, TimeSpan.FromTicks(333333))).ToArray();
        var calls = new List<IReadOnlyList<string>>();
        var service = Service(async (args, _, _, token) =>
        {
            calls.Add(args);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        await service.ExportAsync(Project(clips), new Dictionary<Guid, VideoAsset> { [silent.Id] = silent, [audio.Id] = audio },
            Path.Combine(_root, "short.mp4"), new() { FrameRate = 10 });
        Assert.Empty(calls);
        var render = Assert.Single(_videoCalls);
        Assert.Contains(silent.VideoPath, render.Plan.Paths);
        Assert.DoesNotContain(audio.VideoPath, render.Plan.Paths);
        Assert.NotNull(render.Audio);
        Assert.Equal(1, render.Plan.TotalFrames);
    }

    // 같은 원본의 동시 미리보기 요청은 한 파일만 생성한다.
    [Fact]
    public async Task Preview_ReusesCacheAndSerializesConcurrentRequests()
    {
        var asset = Asset();
        var calls = 0;
        var service = Service(async (args, _, _, token) =>
        {
            Interlocked.Increment(ref calls);
            if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
        });
        File.Delete(asset.VideoPath);
        await Recording.NativeRecordingTestMedia.CreateVideoAsync(asset.VideoPath);
        asset = asset with { Width = 160, Height = 96, Duration = TimeSpan.FromSeconds(2), FrameRateNumerator = 20 };
        var results = await Task.WhenAll(service.EnsurePreviewAsync(asset), service.EnsurePreviewAsync(asset));
        Assert.Equal(results[0], results[1]);
        Assert.Equal(0, calls);
        var before = VideoTimelineMediaService.BuildPreviewKey(asset);
        await File.AppendAllTextAsync(asset.VideoPath, "변경");
        Assert.NotEqual(before, VideoTimelineMediaService.BuildPreviewKey(asset));
    }

    // 사용 중인 프록시와 최신 파일을 보호하면서 오래된 캐시만 회수한다.
    [Fact]
    public void PreviewCache_ProtectsLeasesAndUnrelatedFiles()
    {
        var cache = Path.Combine(_root, "cache");
        Directory.CreateDirectory(cache);
        var oldest = Path.Combine(cache, new string('a', 64) + ".mp4");
        var middle = Path.Combine(cache, new string('b', 64) + ".mp4");
        var newest = Path.Combine(cache, new string('c', 64) + ".mp4");
        foreach (var path in new[] { oldest, middle, newest }) File.WriteAllBytes(path, new byte[10]);
        File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddHours(-3));
        File.SetLastWriteTimeUtc(middle, DateTime.UtcNow.AddHours(-2));
        var unrelated = Path.Combine(cache, "final.mp4");
        File.WriteAllBytes(unrelated, new byte[100]);
        var partial = Path.Combine(cache, new string('d', 64) + ".pending.mp4");
        File.WriteAllBytes(partial, new byte[100]);
        var service = Service((_, _, _, _) => Task.CompletedTask);
        using (service.AcquirePreviewLease(oldest))
        {
            service.TrimPreviewCache(newest, 10);
            Assert.True(File.Exists(oldest));
            Assert.False(File.Exists(middle));
            Assert.True(File.Exists(newest));
        }
        service.TrimPreviewCache(newest, 10);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(newest));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(partial));
    }

    // 상한을 넘는 최신 프록시 하나는 재생 가능하도록 유지한다.
    [Fact]
    public void PreviewCache_KeepsOversizedCurrentPreview()
    {
        var cache = Path.Combine(_root, "cache");
        Directory.CreateDirectory(cache);
        var current = Path.Combine(cache, new string('e', 64) + ".mp4");
        File.WriteAllBytes(current, new byte[20]);
        var service = Service((_, _, _, _) => Task.CompletedTask);
        service.TrimPreviewCache(current, 10);
        Assert.True(File.Exists(current));
        Assert.Throws<FileNotFoundException>(() => service.AcquirePreviewLease(FilePath("outside.mp4")));
    }

    // 작은 단위로 잘려 도착하는 부동소수점 샘플을 고정 크기 파형으로 집계한다.
    [Fact]
    public async Task Waveform_AggregatesSplitSamplesAndClampsInvalidValues()
    {
        var samples = new float[1000];
        samples[0] = .25f;
        samples[500] = -.75f;
        samples[998] = float.NaN;
        samples[999] = 2;
        var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        using var stream = new FragmentedStream(bytes);
        var peaks = await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateWaveformAsync(stream, TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(1024, peaks.Length);
        Assert.Equal(.25f, peaks[0]);
        Assert.Equal(.75f, peaks[512]);
        Assert.Equal(1, peaks.Max());
        Assert.All(peaks, value => Assert.True(float.IsFinite(value)));
    }

    // 취소 요청과 불완전한 샘플 스트림을 명확히 거부한다.
    [Fact]
    public async Task Waveform_CancellationAndTruncatedSampleAreRejected()
    {
        using var stream = new MemoryStream(new byte[3]);
        await Assert.ThrowsAsync<InvalidDataException>(() => EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateWaveformAsync(stream, TimeSpan.FromSeconds(1), CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        stream.Position = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateWaveformAsync(stream, TimeSpan.FromSeconds(1), cancelled.Token));
    }

    // 무음 원본은 FFmpeg를 실행하지 않고 작은 파형 캐시를 공유한다.
    [Fact]
    public async Task Waveform_SilentSourceUsesBoundedSingleCache()
    {
        var asset = Asset();
        var service = Service((_, _, _, _) => throw new InvalidOperationException("실행하면 안 됩니다."));
        var first = await service.GetWaveformAsync(asset, 256);
        var second = await service.GetWaveformAsync(asset, 512);
        Assert.Equal(256, first.Length);
        Assert.Equal(512, second.Length);
        Assert.All(second, value => Assert.Equal(0, value));
        var cached = Assert.Single(Directory.GetFiles(Path.Combine(_root, "cache"), "*.waveform.json"));
        Assert.True(new FileInfo(cached).Length < 65536);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetWaveformAsync(asset, 1025));
    }

    // 파형 추출은 별도 오디오 지연과 고주파 진폭 유지 필터를 포함한다.
    [Fact]
    public void Waveform_CommandAlignsAudioAndPreservesHighFrequencyEnvelope()
    {
        var asset = Asset() with { AudioKind = VideoAudioKind.Sidecar, AudioPath = FilePath("audio.wav"), AudioOffset = TimeSpan.FromSeconds(.75) };
        var args = EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildWaveformArguments(asset);
        Assert.Contains(asset.AudioPath!, args);
        Assert.Contains(args, item => item.Contains("adelay=750:all=1"));
        Assert.Contains(args, item => item.Contains("aeval=abs(val(0)),aresample=1000"));
        Assert.Contains("pcm_f32le", args);
    }

    // 대표 이미지는 한 프레임만 작은 고정 크기로 생성하고 다시 사용한다.
    [Fact]
    public async Task Thumbnail_CachesSingleSmallFrame()
    {
        var asset = Asset();
        int calls = 0;
        var service = new VideoTimelineMediaService(Path.Combine(_root, "없는-ffmpeg.exe"), Path.Combine(_root, "cache"),
            (_, _, _, _) => throw new InvalidOperationException("대표 이미지에서 외부 명령을 실행하면 안 됩니다."), thumbnailRenderer: async (source, path, token) =>
        {
            calls++;
            Assert.Equal(asset, source);
            await File.WriteAllTextAsync(path, "대표 이미지", token);
        });
        var first = await service.EnsureThumbnailAsync(asset);
        Assert.Equal(first, await service.EnsureThumbnailAsync(asset));
        Assert.Equal(1, calls);
        Assert.EndsWith(".thumbnail.png", first);
    }

    // 영상 실행과 오디오 계획을 각각 기록하여 캐시·취소 검사를 엔진 구현과 분리합니다.
    private VideoTimelineMediaService Service(Func<IReadOnlyList<string>, TimeSpan, IProgress<FfmpegProgress>?, CancellationToken, Task> runner) =>
        new(Path.Combine(_root, "ffmpeg.exe"), Path.Combine(_root, "cache"), runner, audioRenderer: async (clips, duration, path, token) =>
        {
            _audioCalls.Add((clips.ToArray(), duration));
            if (_audioOverride is not null) await _audioOverride(clips, duration, path, token);
            else await File.WriteAllTextAsync(path, "오디오 대역", token);
        }, mp4Renderer: async (plan, path, audio, bitrate, rasterizer, reserve, progress, token) =>
        {
            _videoCalls.Add((plan, audio, bitrate));
            if (_videoOverride is not null) await _videoOverride(plan, path, audio, bitrate, rasterizer, reserve, progress, token);
            else
            {
                progress?.Report(new(TimeSpan.Zero, 50));
                await File.WriteAllTextAsync(path, "결과", token);
                progress?.Report(new(TimeSpan.Zero, 100));
            }
        }, gifRenderer: async (plan, path, colors, rasterizer, reserve, progress, token) =>
        {
            _gifCalls.Add((plan, colors));
            await File.WriteAllTextAsync(path, "GIF 결과", token);
            progress?.Report(new(TimeSpan.Zero, 100));
        });
    private readonly List<(NativeVideoCompositionPlan Plan, int Colors)> _gifCalls = [];
    // 단순한 영상 원본 설명을 만든다.
    private VideoAsset Asset() => new() { VideoPath = FilePath(Guid.NewGuid() + ".mkv"), Duration = TimeSpan.FromSeconds(3), Width = 640, Height = 360, FrameRateNumerator = 30, Name = "영상" };
    // 원본 전체를 참조하는 클립을 만든다.
    private static VideoTimelineClip Clip(VideoAsset asset) => new(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration);
    // 현재 저장 형식의 검사용 타임라인 스냅샷을 만든다.
    private static VideoTimelineProject Project(IReadOnlyList<VideoTimelineClip> clips, VideoProjectSettings? settings = null)
    {
        settings ??= new(640, 360);
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, settings.Width, settings.Height);
        var start = TimeSpan.Zero;
        var result = new List<VideoTimelineClip>();
        foreach (var clip in clips)
        {
            start += clip.GapBefore;
            result.Add(clip with { GapBefore = TimeSpan.Zero, TrackId = track.Id, PlacementId = placement.Id, Start = start });
            start += clip.SourceOut - clip.SourceIn;
        }
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, settings, result, TimeSpan.Zero, 80, [track], [placement]);
    }
    // 보존 여부를 확인할 대역 파일을 만든다.
    private string FilePath(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "원본");
        return path;
    }
    // 검사에서 생성한 폴더를 정리한다.
    public void Dispose() => Directory.Delete(_root, true);

    private sealed class ProgressRecorder : IProgress<FfmpegProgress>
    {
        public List<double> Values { get; } = [];
        // 비동기 디스패치 없이 보고 순서를 기록한다.
        public void Report(FfmpegProgress value) => Values.Add(value.Percentage);
    }

    private sealed class FragmentedStream : MemoryStream
    {
        // 파이프처럼 샘플 경계를 나누어 반환하는 검사 스트림을 만든다.
        public FragmentedStream(byte[] bytes) : base(bytes) { }
        // 부동소수점 하나보다 작은 최대 세 바이트씩 반환한다.
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);
    }
}
