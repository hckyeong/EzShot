using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;
using EzShot.NativeBridge;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class VideoEffectMemoryRasterTests
{
    // 모든 8비트 색·알파 조합의 변환이 기존 PNG 인코더·디코더 결과와 일치합니다.
    [Fact]
    public void UnpremultiplyMatchesEveryPngByteCombination()
    {
        using var bitmap = new SKBitmap(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul);
        var source = bitmap.GetPixelSpan();
        for (int a = 0; a < 256; a++)
        for (int c = 0; c < 256; c++)
        {
            int offset = (a * 256 + c) * 4;
            source[offset] = (byte)c; source[offset + 1] = (byte)(255 - c); source[offset + 2] = (byte)((c + 71) % 256); source[offset + 3] = (byte)a;
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var codec = SKCodec.Create(png);
        using var expected = new SKBitmap(256, 256, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(expected.Info, expected.GetPixels()));
        byte[] actual = source.ToArray();
        NativeBackend.UnpremultiplyRaster(actual, new(256, 256, 1024, NativePixelAlpha.Premultiplied));
        Assert.True(expected.GetPixelSpan().SequenceEqual(actual), "PNG와 알파 변환의 반올림이 다릅니다.");
    }

    // 실제 PNG를 독립 알파로 다시 읽은 결과와 메모리 전달 결과가 종류·불투명도별로 일치합니다.
    [Fact]
    public void MemoryPixelsMatchPngForEveryEffect()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EzShot-raster-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var kind in Enum.GetValues<VideoEffectKind>())
            foreach (double opacity in new[] { .01, .5, 1d })
            {
                var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), kind, TimeSpan.Zero, TimeSpan.FromSeconds(1),
                    10, 12, 150, 65, new VideoEffectStyle(StrokeColor: "#AF12AB56", FillColor: "#705581DD", StrokeWidth: 3.5,
                        Opacity: opacity, FontSize: 17, Text: "한글 효과\n두 번째 줄", EllipseMask: true, ArrowAtStart: true), FlipX: true);
                string path = Path.Combine(directory, "effect.png");
                ShareXSceneRenderer.WriteVideoEffectPng(effect, 181, 95, 1.1, .9, 8.5, 9.25, path);
                byte[] actual = ShareXSceneRenderer.RenderVideoEffectPixels(effect, 181, 95, 1.1, .9, 8.5, 9.25);
                using var stream = new SKMemoryStream(File.ReadAllBytes(path));
                using var codec = SKCodec.Create(stream);
                using var expected = new SKBitmap(new SKImageInfo(181, 95, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                Assert.Equal(SKCodecResult.Success, codec.GetPixels(expected.Info, expected.GetPixels()));
                byte[] reference = expected.GetPixelSpan().ToArray();
                var changes = Enumerable.Range(0, actual.Length).Where(i => actual[i] != reference[i]).Take(12)
                    .Select(i => $"{i}: {actual[i]} / {reference[i]}, 알파 {actual[i / 4 * 4 + 3]}");
                Assert.True(reference.AsSpan().SequenceEqual(actual), $"메모리 효과 픽셀이 PNG와 다릅니다: {kind}, {opacity}; {string.Join(", ", changes)}");
            }
        }
        finally
        {
            File.Delete(Path.Combine(directory, "effect.png"));
            Directory.Delete(directory);
        }
    }
}
