using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeImportMediaTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-import-" + Guid.NewGuid().ToString("N"));

    // 사용자 파일과 분리된 실제 영상·PNG 검사 폴더를 준비합니다.
    public NativeImportMediaTests() => Directory.CreateDirectory(root);

    // PNG 기록의 반투명 색·알파와 기존 파일 보호·취소·파일 해제를 확인합니다.
    [Fact]
    public async Task PngWritesStraightAlphaWithoutOverwriting()
    {
        var path = Path.Combine(root, "pixels.png");
        byte[] pixels = [0, 0, 255, 128, 200, 150, 100, 64, 34, 56, 78, 0, 10, 20, 30, 255];
        await NativePng.WriteAsync(path, 2, 2, pixels);
        Assert.Equal(pixels, NativePng.Read(path, 2, 2));
        var previous = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAnyAsync<Exception>(() => NativePng.WriteAsync(path, 2, 2, new byte[16]));
        Assert.Equal(previous, await File.ReadAllBytesAsync(path));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var cancelledPath = Path.Combine(root, "cancelled.png");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativePng.WriteAsync(cancelledPath, 2, 2, pixels, cancelled.Token));
        Assert.False(File.Exists(cancelledPath)); File.Delete(path);
    }

    // 파일 목록은 긴 오디오까지 포함하되 원본 디코더의 영상 종료 시각은 바꾸지 않습니다.
    [Fact]
    public async Task MetadataKeepsContainerAndVideoDurationsSeparate()
    {
        var path = Path.Combine(root, "longer-audio.mp4");
        await NativeMp4WriterTests.Reference(["-f", "lavfi", "-i", "color=c=red:s=128x96:r=10:d=0.4",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=0.8", "-c:v", "h264_mf",
            "-hw_encoding", "0", "-c:a", "aac", "-movflags", "+faststart", path]);
        var metadata = await new FfmpegMediaMetadataProbe(Path.Combine(root, "없는-ffmpeg.exe")).ReadAsync(path, default);
        Assert.InRange(metadata.Duration.TotalSeconds, .79, .81); Assert.True(metadata.HasAudio);
        var video = await NativeVideoReader.ProbeAsync(path);
        using var reader = await NativeVideoReader.OpenAsync(path);
        Assert.Equal(video.DurationTicks, reader.Info.DurationTicks);
        Assert.InRange(TimeSpan.FromTicks(video.DurationTicks).TotalSeconds, .39, .41);
        var mkv = Path.Combine(root, "recording.mkv");
        await NativeMp4WriterTests.Reference(["-i", path, "-c", "copy", mkv]);
        var recorded = await new FfmpegMediaMetadataProbe().ReadRecordingAsync(mkv, default);
        Assert.True(recorded.Duration.TotalSeconds >= .79); Assert.Equal(128, recorded.Width); Assert.True(recorded.HasAudio);
    }

    // 실제 생성·기준 디코딩으로 첫 프레임·회전·픽셀 비율·여백과 동시 캐시 재사용을 확인합니다.
    [Theory]
    [InlineData(128, 96, false, false)]
    [InlineData(96, 128, false, false)]
    [InlineData(178, 96, false, false)]
    [InlineData(128, 96, true, false)]
    [InlineData(128, 96, false, true)]
    public async Task ThumbnailMatchesFirstFrameAndUsesCache(int width, int height, bool rotate, bool anamorphic)
    {
        var path = Path.Combine(root, "source.mp4");
        using (var writer = await NativeMp4Writer.OpenAsync(path, new((uint)width, (uint)height, 10, 1, 1_000_000, 2)))
        {
            await writer.WriteFrameAsync(NativeMp4WriterTests.Pixels(width, height, false));
            await writer.WriteFrameAsync(NativeMp4WriterTests.Pixels(width, height, true));
            await writer.FinishAsync();
        }
        if (rotate || anamorphic)
        {
            var changed = Path.Combine(root, "changed.mp4");
            var args = new List<string>();
            if (rotate) args.AddRange(["-display_rotation", "90"]);
            args.AddRange(["-i", path, "-c", "copy"]);
            if (anamorphic) args.AddRange(["-bsf:v", "h264_metadata=sample_aspect_ratio=2/1", "-aspect", $"{width * 2}:{height}"]);
            args.Add(changed); await NativeMp4WriterTests.Reference(args.ToArray()); path = changed;
        }
        var metadata = await new FfmpegMediaMetadataProbe().ReadAsync(path, default);
        Assert.Equal(rotate ? height : anamorphic ? width * 2 : width, metadata.DisplayWidth);
        Assert.Equal(rotate ? width : height, metadata.DisplayHeight);
        var asset = new VideoAsset { VideoPath = path, Duration = metadata.Duration, Width = width, Height = height, FrameRateNumerator = 10, Name = "검사 영상" };
        var cache = Path.Combine(root, "cache");
        var service = new VideoTimelineMediaService(Path.Combine(root, "없는-ffmpeg.exe"), cache);
        var results = await Task.WhenAll(service.EnsureThumbnailAsync(asset), service.EnsureThumbnailAsync(asset));
        Assert.Equal(results[0], results[1]); Assert.Single(Directory.GetFiles(cache));
        var pixels = NativePng.Read(results[0], 160, 90);
        var raw = Path.Combine(root, "reference.raw");
        await NativeMp4WriterTests.Reference(["-i", path, "-map", "0:v:0", "-an", "-vf",
            "scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2,setsar=1",
            "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
        var expected = await File.ReadAllBytesAsync(raw); Assert.Equal(pixels.Length, expected.Length);
        double difference = pixels.Zip(expected, (a, b) => Math.Abs(a - b)).Average();
        Assert.True(difference < 2.5, $"대표 이미지 평균 채널 차이: {difference}");
        Assert.InRange(pixels[(45 * 160 + 80) * 4 + 1], (byte)0, (byte)30);
        var saved = await File.ReadAllBytesAsync(results[0]); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EnsureThumbnailAsync(asset, cancelled.Token));
        Assert.Equal(saved, await File.ReadAllBytesAsync(results[0]));
    }

    // 검사에서 생성한 파일만 정리하며 남은 핸들이 있으면 실패합니다.
    public void Dispose() => Directory.Delete(root, true);
}
