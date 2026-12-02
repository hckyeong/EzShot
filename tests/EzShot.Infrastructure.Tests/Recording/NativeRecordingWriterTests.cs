using System.Diagnostics;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class NativeRecordingWriterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-record-" + Guid.NewGuid().ToString("N"));
    // 인코딩 검사는 합성 프레임만 사용하며 사용자 화면은 캡처하지 않습니다.
    public NativeRecordingWriterTests() => Directory.CreateDirectory(root);

    // 소프트웨어 녹음의 각 품질 모드를 독립 디코더로 확인합니다.
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    public async Task SoftwareModesPreserveMkvFramesAndSeek(uint mode) => await Verify(0, mode);

    // 이 PC에 실제 등록된 제조사별 인코더도 같은 저장·디코딩 계약을 만족해야 합니다.
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    public async Task RegisteredHardwareEncodersProduceValidMkv(uint mode)
    {
        var mask = await NativeRecordingWriter.GetAvailableEncodersAsync();
        Assert.NotEqual(0u, mask & 1u);
        for (uint kind = 1; kind <= 3; kind++)
            if ((mask & (1u << (int)kind)) != 0) await Verify(kind, mode);
    }

    // 기존 파일·잘못된 입력·시작 전 취소는 원본을 손상시키지 않습니다.
    [Fact]
    public async Task InvalidInputAndCancellationPreserveExistingOutput()
    {
        var path = Path.Combine(root, "existing.mkv");
        await File.WriteAllTextAsync(path, "이전 원본");
        await Assert.ThrowsAnyAsync<Exception>(() => NativeRecordingWriter.OpenAsync(path, Options(0, 1)));
        Assert.Equal("이전 원본", await File.ReadAllTextAsync(path));
        using var stop = new CancellationTokenSource(); stop.Cancel();
        var cancelled = Path.Combine(root, "cancelled.mkv");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeRecordingWriter.OpenAsync(cancelled, Options(0, 1), stop.Token));
        Assert.False(File.Exists(cancelled));
        using var writer = await NativeRecordingWriter.OpenAsync(Path.Combine(root, "invalid.mkv"), Options(0, 1));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.WriteFrameAsync(new byte[3]));
    }

    // 키프레임이 여러 개 있는 출력을 만들고 프레임 수·색·끝·탐색을 확인합니다.
    private async Task Verify(uint kind, uint mode)
    {
        var path = Path.Combine(root, $"encoder-{kind}-{mode}.mkv");
        using (var writer = await NativeRecordingWriter.OpenAsync(path, Options(kind, mode)))
        {
            for (int frame = 0; frame < 45; frame++) await writer.WriteFrameAsync(Pixels(frame));
            Assert.Equal(45uL, await writer.FinishAsync());
            using var unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        var info = await NativeVideoReader.ProbeAsync(path);
        Assert.Equal(160u, info.Width); Assert.Equal(96u, info.Height);
        Assert.InRange(Math.Abs(info.DurationTicks / 1e7 - 1.5), 0, .002);
        var raw = Path.Combine(root, $"decoded-{kind}-{mode}.raw");
        await Reference(["-i", path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
        var decoded = await File.ReadAllBytesAsync(raw);
        Assert.Equal(45 * 160 * 96 * 4, decoded.Length);
        var first = (24 * 160 + 80) * 4;
        Assert.InRange(decoded[first + 2], (byte)240, (byte)255);
        var last = (44 * 160 * 96 + 48 * 160 + 80) * 4;
        Assert.InRange(decoded[last + 1], (byte)240, (byte)255);
        using var reader = await NativeVideoReader.OpenAsync(path);
        byte[] pixels = new byte[160 * 96 * 4];
        Assert.NotNull(await reader.ReadFrameAsync(pixels, TimeSpan.FromSeconds(1.46).Ticks));
        Assert.InRange(pixels[(48 * 160 + 80) * 4 + 1], (byte)240, (byte)255);
        var firstFrame = await reader.ReadFrameAsync(pixels, 0);
        Assert.NotNull(firstFrame);
        Assert.Equal(0, firstFrame.Value.TimestampTicks);
        Assert.InRange(pixels[first + 2], (byte)240, (byte)255);
    }

    // 실제 녹화와 같은 비트레이트·키프레임·품질 옵션을 사용합니다.
    private static NativeRecordingSettings Options(uint kind, uint mode) => new(160, 96, 30, 4_000_000, 50_000_000, 75, 15, kind, mode);

    // 상하 방향과 마지막 프레임을 구분할 수 있는 불투명 BGRA 표본을 만듭니다.
    private static byte[] Pixels(int frame)
    {
        var pixels = new byte[160 * 96 * 4];
        for (int y = 0; y < 96; y++) for (int x = 0; x < 160; x++)
        {
            int offset = (y * 160 + x) * 4;
            pixels[offset + (frame == 44 ? 1 : y < 48 ? 2 : 0)] = 255;
            pixels[offset + 3] = 255;
        }
        return pixels;
    }

    // 기존 FFmpeg는 검사 전용 독립 디코더로만 창 없이 실행합니다.
    private static async Task<string> Reference(string[] arguments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var start = new ProcessStartInfo(Path.Combine(directory!.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-hide_banner", "-nostdin", "-y" }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(process.ExitCode == 0, await error);
            return await output;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        }
    }

    // 이번 검사에서 만든 합성 파일만 정리합니다.
    public void Dispose() => Directory.Delete(root, recursive: true);
}
