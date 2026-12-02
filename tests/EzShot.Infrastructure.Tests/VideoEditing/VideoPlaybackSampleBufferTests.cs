using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;
using Windows.Media.Core;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoPlaybackSampleBufferTests
{
    // 원본 Rust 픽셀을 반환한 뒤에도 실제 WinRT 샘플이 동일 바이트와 시각을 유지합니다.
    [Fact]
    public void WinRtSampleOwnsOneCopyOfNativeFrame()
    {
        var released = 0;
        using var pixels = new NativePixelBuffer(64 * 1024, () => released++);
        for (var index = 0; index < pixels.Length; index++) pixels[index] = (byte)(index % 251);
        var buffer = VideoPlaybackSampleBuffer.Copy(pixels);
        ((IDisposable)pixels).Dispose();
        Assert.Equal(1, released);
        var timestamp = TimeSpan.FromMilliseconds(750);
        var sample = MediaStreamSample.CreateFromBuffer(buffer, timestamp);
        Assert.Equal(timestamp, sample.Timestamp);
        Assert.Equal(64u * 1024, sample.Buffer.Length);
        using var stream = sample.Buffer.AsStream();
        var copied = new byte[64 * 1024];
        stream.ReadExactly(copied);
        for (var index = 0; index < copied.Length; index++) Assert.Equal((byte)(index % 251), copied[index]);
    }
}
