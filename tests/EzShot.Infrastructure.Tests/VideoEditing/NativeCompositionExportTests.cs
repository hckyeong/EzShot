using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeCompositionExportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-export-" + Guid.NewGuid().ToString("N"));
    // 실제 합성·저장·실패 검사의 파일을 사용자 원본과 분리합니다.
    public NativeCompositionExportTests() => Directory.CreateDirectory(root);

    // FFmpeg 없는 제품 경로에서 컷·배속·배치·효과와 형식별 오디오 계약을 실제 파일로 확인합니다.
    [Theory]
    [InlineData(10, 1, 1, VideoTimelineExportFormat.Mp4)]
    [InlineData(30000, 1001, .75, VideoTimelineExportFormat.Mp4)]
    [InlineData(10, 1, .37, VideoTimelineExportFormat.Mp4)]
    [InlineData(10, 1, .5, VideoTimelineExportFormat.Gif)]
    [InlineData(30000, 1001, .37, VideoTimelineExportFormat.Gif)]
    public async Task ActualCompositionAndFailurePreserveContracts(int numerator, int denominator, double scale, VideoTimelineExportFormat format)
    {
        var asset = await Source(); var left = new VideoPlacement(Guid.NewGuid(), 0, 0, 64, 96);
        var right = new VideoPlacement(Guid.NewGuid(), 64, 0, 64, 96, Crop: new(.25, 0, .75, 1));
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상"); var effectTrack = Guid.NewGuid();
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack, VideoEffectKind.Rectangle, TimeSpan.FromSeconds(1.2),
            TimeSpan.FromSeconds(1.5), 64, 0, 64, 96, new(StrokeWidth: 0, FillColor: "#FFFFFFFF"));
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(128, 96),
            [new(Guid.NewGuid(), asset.Id, TimeSpan.FromSeconds(.5), TimeSpan.FromSeconds(1.5), TrackId: track.Id, PlacementId: left.Id, PlaybackSpeed: 2),
             new(Guid.NewGuid(), asset.Id, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TrackId: track.Id, PlacementId: right.Id,
                Start: TimeSpan.FromSeconds(.8), PlaybackSpeed: .5)], TimeSpan.Zero, 80, [track], [left, right],
            effects: [effect], effectTracks: [new(effectTrack, "도형")], backgroundColor: "#FF102030");
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }; var budget = new Budget(); var calls = 0;
        // 제품에서는 PNG 경로를 건너뛰고 현재 활성 효과의 독립 알파 픽셀만 한 번 전달합니다.
        byte[] Raster(VideoEffect _, int w, int h, double sx, double sy, double ox, double oy)
        { calls++; return Enumerable.Repeat((byte)255, w * h * 4).ToArray(); }
        var service = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), Path.Combine(root, "cache"),
            (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("PNG 콜백을 사용하면 안 됩니다."), Raster, budget.Reserve);
        var options = new VideoTimelineExportOptions { FrameRate = numerator, FrameRateDenominator = denominator, Scale = scale, Format = format };
        var path = Path.Combine(root, format == VideoTimelineExportFormat.Gif ? "output.gif" : "output.mp4"); await service.ExportAsync(project, assets, path, options);
        Assert.Equal(format == VideoTimelineExportFormat.Gif ? 2 : 1, calls); Assert.Equal(0, budget.Used);
        var raw = Path.Combine(root, "pixels.raw");
        await NativeMp4WriterTests.Reference(["-i", path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
        var pixels = await File.ReadAllBytesAsync(raw); var width = (int)(128 * scale / 2) * 2; var height = (int)(96 * scale / 2) * 2;
        var fps = (double)numerator / denominator; var expectedFrames = (int)Math.Round(2.8 * fps, MidpointRounding.AwayFromZero);
        Assert.Equal(expectedFrames * width * height * 4, pixels.Length);
        // 복잡한 경계 대신 각 활성 구간 내부의 알려진 색으로 컷과 배속의 결과를 확인합니다.
        void Color(double time, double x, byte b, byte g, byte r)
        {
            var frame = (int)Math.Round(time * fps); var at = (frame * width * height + height / 2 * width + (int)(x * scale)) * 4;
            Assert.InRange(Math.Abs(pixels[at] - b), 0, 15); Assert.InRange(Math.Abs(pixels[at + 1] - g), 0, 15); Assert.InRange(Math.Abs(pixels[at + 2] - r), 0, 15);
        }
        Color(.1, 32, 0, 0, 255); Color(.3, 32, 0, 255, 0); Color(.6, 32, 48, 32, 16);
        Color(.9, 96, 255, 0, 0); Color(1.3, 96, 255, 255, 255); Color(2.6, 96, 255, 0, 0);
        if (format == VideoTimelineExportFormat.Mp4) Assert.Equal(1u, (await NativeVideoReader.ProbeAsync(path)).HasAudio);
        else Assert.Equal(expectedFrames, NativeGifWriterTests.Inspect(await File.ReadAllBytesAsync(path)).Count);
        var saved = await File.ReadAllBytesAsync(path);
        var failing = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), Path.Combine(root, "cache"), null,
            (_, _, _, _, _, _, _) => throw new IOException("도형 준비 실패"), budget.Reserve);
        await Assert.ThrowsAsync<IOException>(() => failing.ExportAsync(project, assets, path, options));
        using var cancel = new CancellationTokenSource();
        int cancelCalls = 0;
        var cancelling = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), Path.Combine(root, "cache"), null,
            (e, w, h, sx, sy, ox, oy) =>
            {
                if (++cancelCalls == (format == VideoTimelineExportFormat.Gif ? 2 : 1)) cancel.Cancel();
                return Raster(e, w, h, sx, sy, ox, oy);
            }, budget.Reserve);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelling.ExportAsync(project, assets, path, options, cancellationToken: cancel.Token));
        Assert.Equal(saved, await File.ReadAllBytesAsync(path)); Assert.Equal(0, budget.Used);
        Assert.Empty(Directory.GetDirectories(root, ".ezshot-export-*")); File.Delete(asset.VideoPath); File.Delete(asset.AudioPath!);
    }

    // 알려진 세 색의 영상과 음원을 Rust 기록기로 생성해 출력 검사가 기존 인코더에 의존하지 않게 합니다.
    private async Task<VideoAsset> Source()
    {
        var path = Path.Combine(root, "source.mp4"); var audio = Path.Combine(root, "source.wav");
        using (var writer = await NativeMp4Writer.OpenAsync(path, new(128, 96, 30, 1, 2_000_000, 90)))
        {
            var pixels = new byte[128 * 96 * 4];
            for (var frame = 0; frame < 90; frame++)
            {
                int channel = frame < 30 ? 2 : frame < 60 ? 1 : 0;
                for (int at = 0; at < pixels.Length; at += 4) { pixels[at] = pixels[at + 1] = pixels[at + 2] = 0; pixels[at + channel] = 255; pixels[at + 3] = 255; }
                await writer.WriteFrameAsync(pixels);
            }
            await writer.FinishAsync();
        }
        using (var writer = new NativePcmWaveWriter(audio, 48000, 2, 3, false))
        {
            var samples = new float[48000 * 3 * 2];
            for (int i = 0; i < samples.Length / 2; i++) samples[i * 2] = samples[i * 2 + 1] = (float)(.1 * Math.Sin(i * 2 * Math.PI * 440 / 48000));
            writer.Write(samples); writer.Finish();
        }
        return new() { VideoPath = path, AudioPath = audio, AudioKind = VideoAudioKind.Sidecar, Width = 128, Height = 96,
            Duration = TimeSpan.FromSeconds(3), FrameRateNumerator = 30, Name = "세 색 원본" };
    }

    // PNG 호환 경로는 반투명 색을 미리 곱하지 않고 원래 픽셀·알파로 읽습니다.
    [Fact]
    public void LegacyPngPreservesStraightAlphaAndReleasesFile()
    {
        var path = Path.Combine(root, "mask.png");
        File.WriteAllBytes(path, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAF0lEQVR4nGP4z8DQwPAfCBmAOGXaCQcAOQcGf1qHZKcAAAAASUVORK5CYII="));
        var pixels = NativePng.Read(path, 2, 2);
        Assert.Equal(new byte[] { 0, 0, 255, 128 }, pixels[..4]);
        Assert.Equal(new byte[] { 200, 150, 100, 64 }, pixels[12..]);
        Assert.Throws<ArgumentException>(() => NativePng.Read(path, 1, 2));
        using var token = new CancellationTokenSource(); token.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => NativePng.Read(path, 2, 2, token.Token));
        File.Delete(path);
    }

    private sealed class Budget
    {
        internal long Used;
        // 실제 출력 버퍼와 효과 예약이 종료·실패 후 모두 반환되는지 집계합니다.
        internal Task<IDisposable> Reserve(long bytes, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Interlocked.Add(ref Used, bytes); return Task.FromResult<IDisposable>(new Lease(this, bytes)); }
        private sealed class Lease(Budget owner, long bytes) : IDisposable
        {
            private long remaining = bytes;
            // 같은 임대를 중복 반환하지 않습니다.
            public void Dispose() => Interlocked.Add(ref owner.Used, -Interlocked.Exchange(ref remaining, 0));
        }
    }

    // 검사 폴더만 제거해 영상·오디오 핸들 누수를 함께 확인합니다.
    public void Dispose() => Directory.Delete(root, true);
}
