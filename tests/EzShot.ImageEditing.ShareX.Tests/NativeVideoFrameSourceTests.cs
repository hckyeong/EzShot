using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class NativeVideoFrameSourceTests
{
    // 앱 공급기가 FFmpeg 없이 같은 영상을 관리·Rust 버퍼에 쓰고 효과 예산을 반환합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplicationAdapterUsesNativeFrames(bool singleFrame)
    {
        string root = Repository();
        string samples = Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root, "artifacts/migration/media-sampling-final/samples");
        var (project, paths) = Scene(samples, true);
        var budget = EzShot.App.Services.VideoPreviewMemoryBudget.Managed;
        long before = budget.UsedBytes;
        using var source = new EzShot.App.Services.VideoCompositionFrameSource(Path.Combine(root, "없는-FFmpeg.exe"), project, paths, 160, 100, null, singleFrame);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await source.PrepareFrameAsync(TimeSpan.FromSeconds(.7), timeout.Token);
            byte[] pixels = await source.RenderFrameAsync(TimeSpan.FromSeconds(.7), timeout.Token);
            Assert.Equal(160 * 100 * 4, pixels.Length);
            Assert.True(pixels.Distinct().Count() > 100);
            using var native = new NativePixelBuffer(source.FrameBytes);
            await source.RenderIntoAsync(TimeSpan.FromSeconds(.7), native, timeout.Token);
            Assert.True(pixels.AsSpan().SequenceEqual(native.GetSpan()));
            Assert.True(budget.UsedBytes > before);
        }
        finally { source.Dispose(); await source.Completion.WaitAsync(timeout.Token); }
        Assert.Equal(before, budget.UsedBytes);
    }

    // 비어 있는 편집본도 지정 배경의 정상 프레임을 만들고 효과 예약을 발생시키지 않습니다.
    [Fact]
    public async Task EmptyProjectRendersBackground()
    {
        var memory = new MemoryCounter();
        using var source = new NativeVideoFrameSource(VideoTimelineProject.Create(), new Dictionary<Guid, string>(), 16, 12,
            ShareXSceneRenderer.RenderVideoEffectPixels, memory.Reserve);
        byte[] pixels = await source.RenderFrameAsync(TimeSpan.Zero, default);
        for (int i = 0; i < pixels.Length; i += 4) Assert.Equal(new byte[] { 0, 0, 0, 255 }, pixels[i..(i + 4)]);
        source.Dispose(); await source.Completion;
        Assert.Equal(0, memory.Used);
    }

    // 두 실제 원본·엇갈린 컷·배속·빈 구간·공통 효과 순서가 기존 제품 공급기와 일치합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FramesMatchPreviousProductSource(bool effects)
    {
        string root = Repository();
        string samples = Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root, "artifacts/migration/media-sampling-final/samples");
        var (project, paths) = Scene(samples, effects);
        string ffmpeg = Path.Combine(root, "third_party/ffmpeg/bin/ffmpeg.exe");
        var memory = new MemoryCounter();
        int rasterized = 0;
        // 실제 제품 래스터 함수를 사용하면서 활성 구간 밖 효과가 준비되지 않는지 셉니다.
        byte[] Raster(VideoEffect e, int w, int h, double sx, double sy, double x, double y)
        { Interlocked.Increment(ref rasterized); return ShareXSceneRenderer.RenderVideoEffectPixels(e, w, h, sx, sy, x, y); }
        using var actual = new NativeVideoFrameSource(project, paths, 160, 100, Raster, memory.Reserve);
        using var expected = new LegacyVideoCompositionFrameSource(ffmpeg, project, paths, 160, 100);
        try
        {
            Assert.Equal(0, rasterized);
            foreach (int frame in new[] { 0, 1, 3, 4, 5, 7, 8, 9, 11, 13, 15, 19, 6, 2, 12, 18 })
            {
                var position = TimeSpan.FromMilliseconds(frame * 100);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                byte[] old = await expected.RenderFrameAsync(position, timeout.Token);
                byte[] value = await actual.RenderFrameAsync(position, timeout.Token);
                Compare(old, value, $"효과={effects}, 프레임={frame}");
            }
            if (effects) Assert.True(rasterized > 0);
            else Assert.Equal(0, rasterized);
        }
        finally
        {
            actual.Dispose(); expected.Dispose();
            await Task.WhenAll(actual.Completion, expected.Completion).WaitAsync(TimeSpan.FromSeconds(20));
        }
        Assert.Equal(0, memory.Used);
    }

    // 필요한 효과만 래스터화하고 Rust 출력 버퍼에서도 같은 구간과 준비 프레임을 재사용합니다.
    [Fact]
    public async Task EffectsAreLazyAndPreparedFrameOwnsPixels()
    {
        Guid track = Guid.NewGuid();
        var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Text, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2),
            4, 4, 100, 50, new(Text: "한글", FontSize: 20));
        var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(120, 80, 10), [], TimeSpan.Zero, 80,
            effects: [effect], effectTracks: [new(track, "텍스트")]);
        int calls = 0; var memory = new MemoryCounter();
        // 마스크 준비 횟수를 집계하면서 제품과 같은 메모리 픽셀을 생성합니다.
        byte[] Raster(VideoEffect e, int w, int h, double sx, double sy, double x, double y)
        { calls++; return ShareXSceneRenderer.RenderVideoEffectPixels(e, w, h, sx, sy, x, y); }
        using var source = new NativeVideoFrameSource(project, new Dictionary<Guid, string>(), 120, 80, Raster, memory.Reserve);
        await source.RenderFrameAsync(TimeSpan.Zero, default);
        Assert.Equal(0, calls); Assert.Equal(0, memory.Used);
        await source.PrepareFrameAsync(TimeSpan.FromSeconds(1.2), default);
        byte[] prepared = await source.RenderFrameAsync(TimeSpan.FromSeconds(1.2), default);
        using var destination = new NativePixelBuffer(source.FrameBytes);
        await source.RenderIntoAsync(TimeSpan.FromSeconds(1.3), destination, default);
        Assert.True(prepared.AsSpan().SequenceEqual(destination.GetSpan())); Assert.Equal(1, calls); Assert.True(memory.Used > 0);
        await source.RenderFrameAsync(TimeSpan.Zero, default);
        Assert.Equal(0, memory.Used);
        source.Dispose(); await source.Completion;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.RenderFrameAsync(TimeSpan.Zero, default));
        Assert.Equal(0, memory.Used);
    }

    // 효과 준비 실패·요청 취소 뒤 자원 예약이 반환되고 같은 공급기가 정상 요청을 다시 처리합니다.
    [Fact]
    public async Task FailedRasterizationAndCancellationReleaseMemory()
    {
        Guid track = Guid.NewGuid();
        var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Rectangle, TimeSpan.Zero, TimeSpan.FromSeconds(2),
            0, 0, 40, 40, new());
        var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(80, 60, 10), [], TimeSpan.Zero, 80,
            effects: [effect], effectTracks: [new(track, "도형")]);
        var memory = new MemoryCounter(); bool fail = true;
        // 한 번의 실제 래스터 실패를 주입해 실패 후 수명·재시도 경로를 검사합니다.
        byte[] Raster(VideoEffect e, int w, int h, double sx, double sy, double x, double y) =>
            fail ? throw new InvalidDataException("검사용 래스터 실패") : ShareXSceneRenderer.RenderVideoEffectPixels(e, w, h, sx, sy, x, y);
        using var source = new NativeVideoFrameSource(project, new Dictionary<Guid, string>(), 80, 60, Raster, memory.Reserve);
        await Assert.ThrowsAsync<InvalidDataException>(() => source.RenderFrameAsync(TimeSpan.Zero, default));
        Assert.Equal(0, memory.Used);
        fail = false;
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.RenderFrameAsync(TimeSpan.Zero, cancelled.Token));
        Assert.Equal(0, memory.Used);
        Assert.Equal(source.FrameBytes, (await source.RenderFrameAsync(TimeSpan.Zero, default)).Length);
        source.Dispose(); await source.Completion;
        Assert.Equal(0, memory.Used);
    }

    // 실제 영상 읽기 중 종료와 대기 요청 취소가 디코더 완료까지 반환되는지 확인합니다.
    [Fact]
    public async Task DisposeCancelsOutstandingFramesAndCompletes()
    {
        string root = Repository();
        string samples = Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root, "artifacts/migration/media-sampling-final/samples");
        var (project, paths) = Scene(samples, false);
        var memory = new MemoryCounter();
        using var source = new NativeVideoFrameSource(project, paths, 160, 100, ShareXSceneRenderer.RenderVideoEffectPixels, memory.Reserve);
        var request = source.RenderFrameAsync(TimeSpan.FromSeconds(1.8), default);
        var queued = source.RenderFrameAsync(TimeSpan.FromSeconds(.5), default);
        source.Dispose();
        // 종료와 완료가 경쟁하는 경우 이미 끝난 프레임도 정상 결과로 허용합니다.
        foreach (var task in new[] { request, queued })
        {
            try { Assert.Equal(source.FrameBytes, (await task.WaitAsync(TimeSpan.FromSeconds(20))).Length); }
            catch (OperationCanceledException) { }
        }
        await source.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, memory.Used);
    }

    // 바운드·종횡비·분수 자르기·중간 효과·투명 배경을 한 실제 프로젝트에 구성합니다.
    private static (VideoTimelineProject, Dictionary<Guid, string>) Scene(string samples, bool effects)
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), ta = Guid.NewGuid(), tb = Guid.NewGuid(), pa = Guid.NewGuid(), pb = Guid.NewGuid();
        var paths = new Dictionary<Guid, string> { [a] = Path.Combine(samples, "sampling-fixed.mp4"), [b] = Path.Combine(samples, "color-tagged-full.mp4") };
        foreach (string path in paths.Values) Assert.True(File.Exists(path), "비교 원본이 없습니다: " + path);
        var clips = new[] {
            new VideoTimelineClip(Guid.NewGuid(), a, TimeSpan.Zero, TimeSpan.FromSeconds(.8), TrackId: ta, PlacementId: pa),
            new VideoTimelineClip(Guid.NewGuid(), a, TimeSpan.FromSeconds(.8), TimeSpan.FromSeconds(2), TrackId: ta, PlacementId: pa, Start: TimeSpan.FromSeconds(.8)),
            new VideoTimelineClip(Guid.NewGuid(), b, TimeSpan.FromSeconds(.2), TimeSpan.FromSeconds(1.2), TrackId: tb, PlacementId: pb, Start: TimeSpan.FromSeconds(.3), PlaybackSpeed: 1.25) };
        var effectTracks = Enum.GetValues<VideoEffectKind>().Select(k => new VideoEffectTrack(Guid.NewGuid(), k.ToString())).ToArray();
        var fx = effects ? Enum.GetValues<VideoEffectKind>().Select((kind, i) => new VideoEffect(Guid.NewGuid(), effectTracks[i].Id, kind,
            TimeSpan.FromSeconds(.2 + i * .08), TimeSpan.FromSeconds(1.3 + i * .08),
            -12 + i * 11, -3 + i * 6, 62, 37,
            new(StrokeColor: "#BF23AB68", FillColor: "#60336799", StrokeWidth: 2.3, Opacity: .6, FontSize: 12,
                Text: "한글\n텍스트", Strength: 7.5, EllipseMask: true, ArrowAtStart: true), FlipX: true)).ToArray() : [];
        Guid[] order = [effectTracks[0].Id, ta, .. effectTracks.Skip(1).Take(4).Select(t => t.Id), tb, .. effectTracks.Skip(5).Select(t => t.Id)];
        return (new(Guid.NewGuid(), 7, new(160, 100, 10), clips, TimeSpan.Zero, 80,
            [new(ta, "아래"), new(tb, "위")], [new(pa, -15, -8, 160, 100), new(pb, 78.3, 14.6, 60, 48, Stretch: false, Crop: new(.13, .07, .89, .94))],
            effects: fx, effectTracks: effectTracks, backgroundColor: "#50335577", layerOrder: order), paths);
    }

    // 기존 합성기 기준의 알파 완전 일치와 색 변환 허용 오차를 각각 검사합니다.
    private static void Compare(byte[] expected, byte[] actual, string label)
    {
        Assert.Equal(expected.Length, actual.Length);
        int maximum = 0; long sum = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int error = Math.Abs(expected[i] - actual[i]);
            if (i % 4 == 3) Assert.True(error == 0, $"{label}: 알파 불일치, {i}, {expected[i]} / {actual[i]}");
            else { maximum = Math.Max(maximum, error); sum += error; }
        }
        double mean = sum / (expected.Length / 4.0 * 3);
        Assert.True(maximum <= 3 && mean < 1, $"{label}: 최대 색 차이 {maximum}, 평균 {mean:F6}");
    }

    // 검사 프로세스의 작업 폴더와 무관하게 기준 FFmpeg·표본이 있는 저장소를 찾습니다.
    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("검사 저장소 경로가 없습니다.");
    }

    private sealed class MemoryCounter
    {
        private long _used;
        public long Used => Interlocked.Read(ref _used);
        // 검사에서도 실제 생성·해제되는 예약량을 누적해 잔여 점유를 찾습니다.
        public Task<IDisposable> Reserve(long bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Assert.True(bytes > 0); Interlocked.Add(ref _used, bytes);
            return Task.FromResult<IDisposable>(new Lease(() => Interlocked.Add(ref _used, -bytes)));
        }
        private sealed class Lease(Action release) : IDisposable
        {
            private Action? _release = release;
            // 중복 종료 호출에도 예약을 한 번만 반환합니다.
            public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }
    }
}
