using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegMediaMetadataProbeTests
{
    // 네이티브 반환값의 원본 크기·정수 FPS·비율·회전을 기존 표시 계약으로 변환합니다.
    [Theory]
    [InlineData(0u, 768d, 360d)]
    [InlineData(90u, 360d, 768d)]
    [InlineData(180u, 768d, 360d)]
    [InlineData(270u, 360d, 768d)]
    public async Task ReadAsync_PreservesDisplayMetadata(uint rotation, double width, double height)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp4");
        await File.WriteAllBytesAsync(path, []);
        try
        {
            var probe = new FfmpegMediaMetadataProbe((input, _) =>
            {
                Assert.Equal(path, input);
                return Task.FromResult(new NativeMediaInfo { Width = 640, Height = 360, FrameRateNumerator = 30000,
                    FrameRateDenominator = 1001, DurationTicks = TimeSpan.FromSeconds(5).Ticks,
                    HasAudio = 1, PixelAspectNumerator = 6, PixelAspectDenominator = 5, Rotation = rotation });
            });
            var info = await probe.ReadAsync(path, CancellationToken.None);
            Assert.Equal(TimeSpan.FromSeconds(5), info.Duration); Assert.Equal(640, info.Width); Assert.Equal(360, info.Height);
            Assert.Equal(30, info.FrameRate); Assert.True(info.HasAudio);
            Assert.Equal(width, info.DisplayWidth); Assert.Equal(height, info.DisplayHeight);
        }
        finally { File.Delete(path); }
    }

    // 확장자·파일 존재·취소 검사에서 네이티브 작업을 시작하지 않습니다.
    [Fact]
    public async Task ReadAsync_RejectsInvalidInputBeforeProbe()
    {
        var probe = new FfmpegMediaMetadataProbe((_, _) => throw new InvalidOperationException("호출되면 안 됩니다."));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp4");
        await Assert.ThrowsAsync<ArgumentException>(() => probe.ReadAsync(Path.ChangeExtension(path, ".mov"), default));
        await Assert.ThrowsAsync<FileNotFoundException>(() => probe.ReadAsync(path, default));
        await File.WriteAllBytesAsync(path, []);
        try
        {
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ReadAsync(path, cancellation.Token));
        }
        finally { File.Delete(path); }
    }

    // MKV 조회는 실제 파일 길이를 사용하고 미지정 픽셀 비율을 정사각형으로 해석합니다.
    [Fact]
    public async Task ReadRecordingAsync_PreservesDurationAndUnknownAspect()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mkv");
        await File.WriteAllBytesAsync(path, []);
        try
        {
            var probe = new FfmpegMediaMetadataProbe((_, _) => Task.FromResult(new NativeMediaInfo
                { Width = 640, Height = 360, FrameRateNumerator = 30, FrameRateDenominator = 1, DurationTicks = 34_700_000 }));
            var info = await probe.ReadRecordingAsync(path, default);
            Assert.Equal(TimeSpan.FromSeconds(3.47), info.Duration); Assert.False(info.HasAudio);
            Assert.Equal(640, info.DisplayWidth); Assert.Equal(360, info.DisplayHeight);
        }
        finally { File.Delete(path); }
    }
}
