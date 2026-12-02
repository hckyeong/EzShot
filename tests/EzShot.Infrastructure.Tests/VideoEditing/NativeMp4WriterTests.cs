using System.Diagnostics;
using EzShot.NativeBridge;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeMp4WriterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-mp4-" + Guid.NewGuid().ToString("N"));
    // 실제 출력과 독립 디코딩 결과를 검사 전용 폴더에만 저장합니다.
    public NativeMp4WriterTests() => Directory.CreateDirectory(root);

    // 정수·소수 FPS 출력의 프레임 수·상하 방향·끝 프레임·소리 시작 시각을 독립 디코더로 확인합니다.
    [Theory]
    [InlineData(10, 1, false)]
    [InlineData(30000, 1001, true)]
    public async Task ActualOutputPreservesFramesColorsAndAudio(uint numerator, uint denominator, bool sound)
    {
        const int width = 128, height = 96, frames = 30;
        var path = Path.Combine(root, "video.mp4"); var audio = sound ? WriteAudio() : null;
        using (var writer = await NativeMp4Writer.OpenAsync(path, new(width, height, numerator, denominator, 2_000_000, frames), audio))
        {
            for (var frame = 0; frame < frames; frame++) await writer.WriteFrameAsync(Pixels(width, height, frame == frames - 1));
            await writer.FinishAsync();
        }
        var raw = Path.Combine(root, "video.raw");
        await Reference(["-i", path, "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
        var bytes = await File.ReadAllBytesAsync(raw); Assert.Equal(width * height * 4 * frames, bytes.Length);
        Pixel(bytes, (height / 4 * width + width / 2) * 4, 0, 0, 255);
        Pixel(bytes, (height * 3 / 4 * width + width / 2) * 4, 255, 0, 0);
        Pixel(bytes, ((frames - 1) * width * height + height / 2 * width + width / 2) * 4, 0, 255, 0);
        var info = await NativeVideoReader.ProbeAsync(path);
        Assert.Equal((uint)width, info.Width); Assert.Equal((uint)height, info.Height);
        Assert.InRange(Math.Abs(info.DurationTicks / 1e7 - frames * (double)denominator / numerator), 0, .05);
        Assert.Equal(sound ? 1u : 0u, info.HasAudio);
        if (sound)
        {
            var pcm = Path.Combine(root, "audio.raw");
            await Reference(["-i", path, "-map", "0:a:0", "-ar", "48000", "-ac", "2", "-f", "f32le", pcm]);
            var data = await File.ReadAllBytesAsync(pcm); var samples = new float[data.Length / 4]; Buffer.BlockCopy(data, 0, samples, 0, data.Length);
            var onset = Enumerable.Range(0, samples.Length / 2).First(i => Math.Abs(samples[i * 2]) > .1) / 48000d;
            Assert.InRange(onset, .276, .324);
            Assert.InRange(Math.Abs(samples.Length / 2d / 48000 - frames * (double)denominator / numerator), 0, .05);
        }
        var file = await File.ReadAllBytesAsync(path);
        var atoms = new List<string>(); long position = 0;
        while (position + 8 <= file.LongLength)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)position, 4));
            var name = System.Text.Encoding.ASCII.GetString(file, (int)position + 4, 4); atoms.Add(name);
            long length = size == 1 ? (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan((int)position + 8, 8)) : size;
            if (length == 0) break; Assert.True(length >= 8); position += length;
        }
        Assert.True(atoms.IndexOf("moov") >= 0 && atoms.IndexOf("moov") < atoms.IndexOf("mdat"), "MP4 인덱스가 영상 데이터보다 앞에 있어야 합니다.");
    }

    // 잘못된 프레임·미완료 출력·기존 파일·취소는 명시적으로 실패하며 열린 파일을 남기지 않습니다.
    [Fact]
    public async Task InvalidInputCancellationAndExistingFileAreSafe()
    {
        var path = Path.Combine(root, "guard.mp4"); var settings = new NativeMp4Settings(128, 96, 10, 1, 2_000_000, 2);
        await File.WriteAllTextAsync(path, "보존");
        await Assert.ThrowsAnyAsync<Exception>(() => NativeMp4Writer.OpenAsync(path, settings));
        Assert.Equal("보존", await File.ReadAllTextAsync(path)); File.Delete(path);
        using (var writer = await NativeMp4Writer.OpenAsync(path, settings))
        {
            await Assert.ThrowsAsync<ArgumentException>(() => writer.WriteFrameAsync(new byte[10]));
            await writer.WriteFrameAsync(Pixels(128, 96, false));
            await Assert.ThrowsAnyAsync<Exception>(() => writer.FinishAsync());
        }
        File.Delete(path);
        using var cancel = new CancellationTokenSource();
        using (var writer = await NativeMp4Writer.OpenAsync(path, settings))
        {
            await writer.WriteFrameAsync(Pixels(128, 96, false)); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteFrameAsync(Pixels(128, 96, true), cancel.Token));
        }
        File.Delete(path);
    }

    // 실제 프록시 경로가 외부 실행 파일 없이 캐시 프레임·오디오로 저장하고 실패 시 기존 출력을 보존합니다.
    [Fact]
    public async Task ProductProxyExportsWithoutFfmpegAndProtectsOutputOnFailure()
    {
        var source = Path.Combine(root, "source.mp4"); await File.WriteAllTextAsync(source, "캐시가 제공하므로 원본은 재디코딩하지 않습니다.");
        var asset = new VideoAsset { VideoPath = source, AudioKind = VideoAudioKind.Sidecar, AudioPath = WriteAudio(),
            Duration = TimeSpan.FromSeconds(1.5), Width = 128, Height = 96, FrameRateNumerator = 10, Name = "원본" };
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상"); var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 128, 96);
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(128, 96),
            [new(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration, TrackId: track.Id, PlacementId: placement.Id)],
            TimeSpan.Zero, 80, [track], [placement]);
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }; var profile = new VideoPreviewProfile(128, 96, 10, 1, 1);
        var service = new VideoTimelineMediaService(Path.Combine(root, "존재하지않는-ffmpeg.exe"), Path.Combine(root, "cache"));
        var target = Path.Combine(root, "proxy.mp4"); await File.WriteAllTextAsync(target, "이전 결과"); int calls = 0;
        await service.ExportPreviewAsync(project, assets, target, new(), profile, 15, async (index, stream, token) =>
        {
            Assert.Equal(calls++, index); await stream.WriteAsync(Pixels(128, 96, index == 14), token);
        });
        Assert.Equal(15, calls); Assert.Equal(1u, (await NativeVideoReader.ProbeAsync(target)).HasAudio);
        var previous = await File.ReadAllBytesAsync(target);
        await Assert.ThrowsAsync<IOException>(() => service.ExportPreviewAsync(project, assets, target, new(), profile, 15,
            (_, _, _) => throw new IOException("공급 실패")));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExportPreviewAsync(project, assets, target, new(), profile, 15,
            (_, stream, token) => stream.WriteAsync(new byte[10], token).AsTask()));
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExportPreviewAsync(project, assets, target, new(), profile, 15,
            async (index, stream, token) => { await stream.WriteAsync(Pixels(128, 96, false), token); if (index == 1) cancellation.Cancel(); },
            cancellationToken: cancellation.Token));
        Assert.Equal(previous, await File.ReadAllBytesAsync(target));
        Assert.Empty(Directory.GetDirectories(root, ".ezshot-export-*"));
        File.Delete(source); File.Delete(asset.AudioPath!);
    }

    // 위쪽 빨강·아래쪽 파랑과 마지막 초록 프레임을 외부 영상 처리 없이 생성합니다.
    internal static byte[] Pixels(int width, int height, bool last)
    {
        var bytes = new byte[width * height * 4];
        for (var row = 0; row < height; row++) for (var column = 0; column < width; column++)
        {
            int index = (row * width + column) * 4;
            bytes[index + (last ? 1 : row < height / 2 ? 2 : 0)] = 255; bytes[index + 3] = 255;
        }
        return bytes;
    }

    // 손실 압축의 작은 색 오차만 허용하며 방향과 채널 순서를 검사합니다.
    private static void Pixel(byte[] bytes, int index, byte blue, byte green, byte red)
    {
        Assert.InRange(Math.Abs(bytes[index] - blue), 0, 12);
        Assert.InRange(Math.Abs(bytes[index + 1] - green), 0, 12);
        Assert.InRange(Math.Abs(bytes[index + 2] - red), 0, 12);
    }

    // 0.3초에서 시작하는 음을 만들어 영상과 오디오의 실제 동기화를 비교합니다.
    private string WriteAudio()
    {
        var path = Path.Combine(root, "audio.wav"); var samples = new float[48000 * 2];
        for (var i = 14400; i < 28800; i++) samples[i * 2] = samples[i * 2 + 1] = (float)(.4 * Math.Sin(2 * Math.PI * 440 * i / 48000));
        using var writer = new NativePcmWaveWriter(path, 48000, 2, 3, false); writer.Write(samples); writer.Finish(); return path;
    }

    // 비교용 FFmpeg는 창 없이 실행하고 시간 초과나 실패 시 검사 프로세스만 회수합니다.
    internal static async Task Reference(string[] arguments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EzShot.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var start = new ProcessStartInfo(Path.Combine(directory!.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var value in new[] { "-hide_banner", "-v", "error", "-nostdin" }.Concat(arguments)) start.ArgumentList.Add(value);
        using var process = Process.Start(start)!; var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); Assert.True(process.ExitCode == 0, await errors); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }

    // 검사 전용 출력만 제거하고 파일 핸들 누수도 함께 확인합니다.
    public void Dispose() => Directory.Delete(root, true);
}
