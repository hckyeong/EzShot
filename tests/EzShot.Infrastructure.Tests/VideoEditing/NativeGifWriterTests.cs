using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeGifWriterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-gif-" + Guid.NewGuid().ToString("N"));
    // 검사 파일을 사용자 파일과 분리합니다.
    public NativeGifWriterTests() => Directory.CreateDirectory(root);

    // 독립 디코더로 코드 폭 증가·사전 초기화·변경 사각형·소수 FPS의 실제 결과를 확인합니다.
    [Theory]
    [InlineData(4, 10, 1)] [InlineData(64, 30, 1)] [InlineData(256, 30000, 1001)]
    public async Task ExactPaletteTimingAndDeltaFrames(int colors, int numerator, int denominator)
    {
        const int width = 257, height = 71, count = 12;
        var settings = new NativeGifSettings(width, height, (uint)numerator, (uint)denominator, (uint)colors, 1, count);
        var pixels = new byte[width * height * 4]; var random = new Random(71);
        for (int i = 0; i < pixels.Length; i += 4) { var v = (byte)(random.Next(colors - 1) * 255 / (colors - 2)); pixels[i] = pixels[i + 1] = pixels[i + 2] = v; pixels[i + 3] = 255; }
        var frames = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            if (i % 3 == 2) for (int y = 5; y < 8; y++) for (int x = 4; x < 9; x++)
                { int at = (y * width + x) * 4; pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)(i % 2 == 0 ? 0 : 255); }
            frames.Add((byte[])pixels.Clone());
        }
        var path = Path.Combine(root, "exact.gif");
        using (var writer = await NativeGifWriter.CreateAsync(settings))
        {
            foreach (var frame in frames) await writer.AnalyzeFrameAsync(frame);
            await writer.BeginAsync(path);
            foreach (var frame in frames) await writer.WriteFrameAsync(frame);
            await writer.FinishAsync();
        }
        await NativeGifWriter.ValidateAsync(path, settings, pixels);
        Assert.Equal(frames[0], pixels);
        var output = Path.Combine(root, "decoded.raw");
        await NativeMp4WriterTests.Reference(["-i", path, "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", output]);
        var decoded = await File.ReadAllBytesAsync(output);
        Assert.Equal(frames.SelectMany(f => f).ToArray(), decoded);
        var structure = Inspect(await File.ReadAllBytesAsync(path));
        Assert.Equal(count, structure.Count); Assert.Equal((1, 1), (structure[1].Width, structure[1].Height));
        Assert.InRange(Math.Abs(structure.Sum(f => f.Delay) / 100d - (double)count * denominator / numerator), 0, .0051);
        Assert.Contains("NETSCAPE2.0", System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(path)));
        File.Delete(path);
    }

    // 복잡한 그라데이션의 전역 팔레트를 기존 필터와 비교하여 색 손실이 과도해지지 않게 합니다.
    [Fact]
    public async Task GradientQualityAndFailureLifetime()
    {
        const int width = 512, height = 256;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int at = (y * width + x) * 4; pixels[at] = (byte)((x + y) / 3); pixels[at + 1] = (byte)y; pixels[at + 2] = (byte)(x / 2); pixels[at + 3] = 255; }
        var settings = new NativeGifSettings(width, height, 10, 1, 256, 1, 1);
        var path = Path.Combine(root, "gradient.gif");
        using (var writer = await NativeGifWriter.CreateAsync(settings))
        { await writer.AnalyzeFrameAsync(pixels); await writer.BeginAsync(path); await writer.WriteFrameAsync(pixels); await writer.FinishAsync(); }
        var input = Path.Combine(root, "input.raw"); await File.WriteAllBytesAsync(input, pixels);
        var reference = Path.Combine(root, "reference.gif");
        await NativeMp4WriterTests.Reference(["-f", "rawvideo", "-pixel_format", "bgra", "-video_size", "512x256", "-framerate", "10", "-i", input,
            "-vf", "split[a][b];[a]palettegen=max_colors=256[p];[b][p]paletteuse=dither=none", "-frames:v", "1", reference]);
        var errors = new List<double>();
        foreach (var file in new[] { reference, path })
        {
            var raw = file + ".raw";
            await NativeMp4WriterTests.Reference(["-i", file, "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
            var value = await File.ReadAllBytesAsync(raw); Assert.Equal(pixels.Length, value.Length);
            double error = 0; for (int i = 0; i < value.Length; i++) if (i % 4 != 3) error += Math.Pow(value[i] - pixels[i], 2);
            errors.Add(error / (width * height * 3));
        }
        Assert.True(errors[1] <= errors[0] * 1.26, $"RGB 제곱 오차: 기존 {errors[0]}, Rust {errors[1]}");
        var saved = await File.ReadAllBytesAsync(path);
        using (var writer = await NativeGifWriter.CreateAsync(settings))
        {
            await Assert.ThrowsAsync<ArgumentException>(() => writer.BeginAsync(Path.Combine(root, "early.gif")));
            await writer.AnalyzeFrameAsync(pixels);
            await Assert.ThrowsAsync<System.Runtime.InteropServices.COMException>(() => writer.BeginAsync(path));
        }
        using (var cancelled = new CancellationTokenSource())
        {
            using var writer = await NativeGifWriter.CreateAsync(settings); await writer.AnalyzeFrameAsync(pixels);
            await writer.BeginAsync(Path.Combine(root, "cancel.gif")); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(pixels, cancelled.Token));
        }
        Assert.Equal(saved, await File.ReadAllBytesAsync(path));
    }

    // 지연과 사각형·하위 블록 경계를 직접 읽어 디코더의 시간 보정과 분리해서 확인합니다.
    internal static List<(int Width, int Height, int Delay)> Inspect(byte[] file)
    {
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(file, 0, 6));
        int offset = 13 + 3 * (1 << ((file[10] & 7) + 1)), delay = 0;
        var result = new List<(int, int, int)>();
        while (file[offset] != 0x3b)
        {
            int marker = file[offset++];
            if (marker == 0x21)
            {
                int label = file[offset++]; if (label == 0xf9) delay = file[offset + 2] | file[offset + 3] << 8;
            }
            else
            {
                Assert.Equal(0x2c, marker); int width = file[offset + 4] | file[offset + 5] << 8;
                int height = file[offset + 6] | file[offset + 7] << 8; int packed = file[offset + 8]; offset += 9;
                if ((packed & 128) != 0) offset += 3 * (1 << ((packed & 7) + 1));
                offset++; result.Add((width, height, delay));
            }
            while (file[offset] != 0) { int length = file[offset++]; offset += length; } offset++;
        }
        Assert.Equal(file.Length - 1, offset); return result;
    }

    // 검사 전용 파일을 지우며 네이티브 핸들이 모두 반환됐는지 확인합니다.
    public void Dispose() => Directory.Delete(root, true);
}
