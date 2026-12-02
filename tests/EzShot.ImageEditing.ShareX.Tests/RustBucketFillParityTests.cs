using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class RustBucketFillParityTests
{
    // 고정 난수의 반투명 픽셀·허용 오차·선택 영역에서 기준 C#과 Rust 출력을 바이트 단위로 비교합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedAndNativeProduceIdenticalPixels(bool contiguous)
    {
        var random = new Random(20261130);
        for (int sample = 0; sample < 80; sample++)
        {
            int width = random.Next(1, 80), height = random.Next(1, 70);
            using var baseline = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                baseline.SetPixel(x, y, sample % 3 == 0 ? SKColors.Transparent :
                    new SKColor((byte)(x / 7 * 35), (byte)(y / 8 * 41), (byte)(sample % 4 * 60), (byte)(sample % 3 == 1 ? 128 : 255)));
            using var native = baseline.Copy();
            SKPoint[]? selection = sample % 4 == 0 ? [new(0, 0), new(width - 1, 0), new(width / 2f, height)] : null;
            var point = new SKPoint(random.Next(width), random.Next(height));
            var color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            int tolerance = random.Next(256); double opacity = sample % 7 == 0 ? 0 : random.NextDouble() * 100;
            var expected = ManagedBucketFillReference.Apply(baseline, point, color, tolerance, opacity, contiguous, selection, default);
            var actual = PixelBucketFill.Apply(native, point, color, tolerance, opacity, contiguous, selection, default);
            Assert.Equal(expected, actual);
            Assert.Equal(baseline.GetPixelSpan().ToArray(), native.GetPixelSpan().ToArray());
        }
    }

    // 행 패딩이 있는 비트맵도 동일한 결과를 내며 패딩 바이트를 건드리지 않습니다.
    [Fact]
    public void NativeFillPreservesPaddedRows()
    {
        const int width = 13, height = 7, stride = 80, maskStride = 24;
        var pixels = Enumerable.Repeat((byte)173, stride * height).ToArray();
        for (int y = 0; y < height; y++) Array.Clear(pixels, y * stride, width * 4);
        var mask = Enumerable.Repeat((byte)255, maskStride * height).ToArray();
        var changed = NativeBridge.NativeBackend.BucketFill(pixels, mask, width, height, stride, maskStride, 0, 0, 0xFFFF0000, 0, true, default);
        Assert.Equal(width * height, changed);
        for (int y = 0; y < height; y++)
            Assert.All(pixels.AsSpan(y * stride + width * 4, stride - width * 4).ToArray(), value => Assert.Equal(173, value));
    }

    // 취소와 잘못된 입력은 네이티브 메모리를 수정하지 않고 기존 예외로 전달합니다.
    [Fact]
    public void CancellationAndValidationPreserveBuffers()
    {
        var pixels = new byte[16]; var mask = new byte[] {255,255,255,255};
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => NativeBridge.NativeBackend.BucketFill(pixels, mask, 2, 2, 8, 2, 0, 0, 0xFFFFFFFF, 0, true, cancellation.Token));
        Assert.Throws<ArgumentException>(() => NativeBridge.NativeBackend.BucketFill(pixels, mask, 2, 2, 4, 2, 0, 0, 0xFFFFFFFF, 0, true, default));
        Assert.All(pixels, value => Assert.Equal(0, value));
    }
}