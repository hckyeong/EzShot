using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using EzShot.NativeBridge;

internal static partial class Program
{
    private static readonly List<object> Results = [];

    // 사용자 화면에 접근하지 않고 색 태그·변환·수명을 포함한 Rust 미디어 검사를 기록합니다.
    private static async Task<int> Main(string[] args)
    {
        if (args.Length is not (3 or 4)) throw new ArgumentException("표본 폴더, 기준 실행 파일, 결과 JSON 경로와 선택적으로 표본 파일명을 지정하세요.");
        string root = Path.GetFullPath(args[0]), ffmpeg = Path.GetFullPath(args[1]), output = Path.GetFullPath(args[2]);
        try
        {
            if (args.Length == 4 && args[3] == "--audio-mp3-benchmark")
            {
                await BenchmarkMp3Async(root,ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--audio-aac-benchmark")
            {
                await BenchmarkAacAsync(root,ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--audio-aac-mp4-benchmark")
            {
                await BenchmarkAacAsync(root,ffmpeg,true);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--audio-flac-benchmark")
            {
                await BenchmarkFlacAsync(root,ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--audio-mkv-benchmark")
            {
                await BenchmarkFlacAsync(root,ffmpeg,true);
                return 0;
            }
            if (args.Length == 4 && args[3] is "--audio" or "--audio-pcm" or "--audio-flac")
            {
                await VerifyAudioAsync(root,args[3]=="--audio-pcm",args[3]=="--audio-flac");
                return 0;
            }
            if (args.Length == 4 && args[3] == "--composition-effects")
            {
                await VerifyCompositionEffectsAsync(root, ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--composition-benchmark")
            {
                await BenchmarkCompositionAsync(root, ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--composition")
            {
                await VerifyCompositionAsync(root, ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--render-benchmark")
            {
                await BenchmarkRenderedSourceAsync(root,ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--video-raster")
            {
                await VerifyVideoRasterAsync(root,ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--raster-contracts")
            {
                VerifyRasterContracts();
                return 0;
            }
            if (args.Length == 4 && args[3] == "--raster")
            {
                await VerifyRasterAsync(ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--rotation")
            {
                foreach (string name in new[] { "rotated-avc90.mp4", "rotated-avc270.mp4" })
                    await VerifyRotationAsync(Path.Combine(root,name),ffmpeg);
                return 0;
            }
            if (args.Length == 4 && args[3] == "--sampling")
            {
                foreach (string name in new[] { "sampling-fixed.mp4", "sampling-vfr.mp4", "sampling-mpeg4.mp4", "bframes-mf.mp4", "bframes-mf.mkv" })
                    await VerifySamplingAsync(Path.Combine(root, name), ffmpeg);
                return 0;
            }
            if (args.Length == 4)
            {
                if (Path.GetFileName(args[3]) != args[3]) throw new ArgumentException("개별 검사는 표본 폴더 안의 파일명만 지정하세요.");
                await VerifyAsync(Path.Combine(root,args[3]),ffmpeg);
                return 0;
            }
            foreach (string name in new[] { "embedded.mp4", "silent.mp4", "capture-h264.mkv", "rotated.mp4", "anamorphic.mp4" })
                await VerifyAsync(Path.Combine(root, name), ffmpeg);
            foreach (string name in new[] { "color-709.mp4", "color-full.mp4", "color-tagged-709.mp4", "color-tagged-full.mp4", "seek-1080-h264.mkv", "seek-2160-h264.mkv", "seek-1080-h264.mp4", "seek-2160-h264.mp4", "fractional-h264.mp4", "bframes.mp4", "bframes-mf.mp4", "bframes-mf.mkv" })
                if (File.Exists(Path.Combine(root, name))) await VerifyAsync(Path.Combine(root, name), ffmpeg);
            foreach (string name in new[] { "sampling-fixed.mp4", "sampling-vfr.mp4", "sampling-mpeg4.mp4", "bframes-mf.mp4", "bframes-mf.mkv" })
                if (File.Exists(Path.Combine(root, name))) await VerifySamplingAsync(Path.Combine(root, name), ffmpeg);
            foreach (string name in new[] { "rotated-avc90.mp4", "rotated-avc270.mp4" })
                if (File.Exists(Path.Combine(root,name))) await VerifyRotationAsync(Path.Combine(root,name),ffmpeg);
            await VerifyLifetimeAsync(Path.Combine(root, "embedded.mp4"));
            await VerifyLifetimeAsync(Path.Combine(root, "capture-h264.mkv"));
            await VerifyCancellationAsync(Path.Combine(root, File.Exists(Path.Combine(root, "seek-2160-h264.mkv")) ? "seek-2160-h264.mkv" : "capture-h264.mkv"));
            if (File.Exists(Path.Combine(root, "seek-2160-h264.mp4")))
            {
                await VerifyCancellationAsync(Path.Combine(root, "seek-2160-h264.mp4"));
                await VerifyLifetimeAsync(Path.Combine(root, "seek-2160-h264.mp4"));
            }
            return 0;
        }
        catch (Exception error)
        {
            Results.Add(new { Stage = "실패", Error = error.ToString() });
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(Results, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    // 동일 원본의 메타데이터·순차 읽기·끝 처리와 앞뒤 탐색 결과를 비교합니다.
    private static async Task VerifyAsync(string path, string ffmpeg)
    {
        string name = Path.GetFileName(path);
        var clock = Stopwatch.StartNew();
        NativeMediaInfo probe = await NativeVideoReader.ProbeAsync(path);
        double probeMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        using var reader = await NativeVideoReader.OpenAsync(path);
        double openMs = clock.Elapsed.TotalMilliseconds;
        NativeMediaInfo info = reader.Info;
        Require(info.Width == probe.Width && info.Height == probe.Height && info.DurationTicks == probe.DurationTicks, "조회와 디코더의 정보가 다릅니다.");
        Require(info.FrameRateNumerator > 0 && info.FrameRateDenominator > 0, "원본 FPS가 없습니다.");
        if (name == "rotated.mp4") Require(info.Rotation is 90 or 270, "원본 회전이 누락됐습니다.");
        if (name == "anamorphic.mp4") Require(Math.Abs((double)info.PixelAspectNumerator / info.PixelAspectDenominator - 4d / 3) < 0.000001, "원본 픽셀 비율이 다릅니다.");
        Results.Add(new { Stage = "원본 준비", Name = name, info.Width, info.Height, info.DurationTicks,
            info.FrameRateNumerator, info.FrameRateDenominator, info.PixelAspectNumerator, info.PixelAspectDenominator,
            info.Rotation, info.HasAudio, ProbeMs = probeMs, OpenMs = openMs });
        byte[] pixels = new byte[reader.FrameByteCount];
        var initial = await reader.ReadFrameAsync(pixels);
        Results.Add(new { Stage = "탐색 전 첫 프레임", Name = name, TimestampTicks = initial?.TimestampTicks, DurationTicks = initial?.DurationTicks });
        var nativeTimes = new List<double>();
        var referenceTimes = new List<double>();
        for (int index = 0; index < 9; index++)
        {
            long ticks = index % 2 == 0 ? 0 : info.DurationTicks / 2;
            clock.Restart();
            NativeVideoFrame frame = await reader.ReadFrameAsync(pixels, ticks) ?? throw new InvalidDataException("프레임이 없습니다.");
            nativeTimes.Add(clock.Elapsed.TotalMilliseconds);
            Require(frame.TimestampTicks >= ticks && frame.TimestampTicks - ticks < 2L * TimeSpan.TicksPerSecond * info.FrameRateDenominator / info.FrameRateNumerator + 10000, "탐색 시각이 범위를 벗어났습니다.");
            clock.Restart();
            byte[] expected = await DecodeReferenceAsync(ffmpeg, path, ticks);
            referenceTimes.Add(clock.Elapsed.TotalMilliseconds);
            Require(expected.Length == pixels.Length && frame.ByteCount == pixels.Length, "프레임 크기가 다릅니다.");
            if (name.StartsWith("bframes",StringComparison.Ordinal))
            {
                PixelDifference difference = Difference(pixels,expected);
                Require(difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1, "B 프레임의 표시 시각 또는 디코딩 결과가 기준과 다릅니다.");
            }
            if (index < 2) Results.Add(new { Stage = "픽셀 비교", Name = name, RequestedTicks = ticks, frame.TimestampTicks,
                NativeHash = Convert.ToHexString(SHA256.HashData(pixels)), ReferenceHash = Convert.ToHexString(SHA256.HashData(expected)),
                Difference = Difference(pixels, expected),
                Explicit709Difference = Difference(pixels, await DecodeReferenceAsync(ffmpeg, path, ticks, "bt709")) });
        }
        Results.Add(new { Stage = "탐색 측정", Name = name, Samples = nativeTimes.Count, NativeMs = nativeTimes, ReferenceMs = referenceTimes,
            Note = "Rust는 열린 디코더 재사용, 기준은 FFmpeg 단일 요청 프로세스. 앱 전체 성능 비교가 아님." });
        clock.Restart();
        int frames = 0;
        long last = -1;
        NativeVideoFrame? next = await reader.ReadFrameAsync(pixels, 0);
        while (next is { } value)
        {
            Require(value.TimestampTicks > last, "프레임 시각이 증가하지 않습니다.");
            last = value.TimestampTicks;
            frames++;
            Require(frames < 10000, "끝 프레임에 도달하지 못했습니다.");
            next = await reader.ReadFrameAsync(pixels);
        }
        double sequentialMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        long referenceBytes = await DecodeAllReferenceAsync(ffmpeg, path);
        double referenceSequentialMs = clock.Elapsed.TotalMilliseconds;
        Require(referenceBytes == (long)frames * reader.FrameByteCount, "연속 디코딩의 전체 프레임 수가 기준과 다릅니다.");
        long expectedCount = (long)Math.Round((double)info.DurationTicks / TimeSpan.TicksPerSecond * info.FrameRateNumerator / info.FrameRateDenominator);
        Require(frames == expectedCount, $"프레임 수 불일치: {frames}/{expectedCount}");
        Require(await reader.ReadFrameAsync(pixels, info.DurationTicks) is null, "끝 위치의 읽기가 종료되지 않습니다.");
        Require(await reader.ReadFrameAsync(pixels, 0) is not null, "종료 후 처음으로 탐색하지 못했습니다.");
        Results.Add(new { Stage = "전체 프레임", Name = name, Frames = frames, Expected = expectedCount, LastTimestampTicks = last,
            NativeSequentialMs = sequentialMs, ReferenceSequentialMs = referenceSequentialMs });
        Console.WriteLine($"검증: {name}, {info.Width}×{info.Height}, {frames}프레임");
    }

    // 실제 탐색 중 취소와 재탐색을 반복해 이전 요청의 표본이 다음 요청에 섞이지 않는지 확인합니다.
    private static async Task VerifyCancellationAsync(string path)
    {
        using var reader = await NativeVideoReader.OpenAsync(path);
        var pixels = new byte[reader.FrameByteCount];
        Require(await reader.ReadFrameAsync(pixels, 0) is not null, "취소 기준 프레임이 없습니다.");
        string expected = Convert.ToHexString(SHA256.HashData(pixels));
        var times = new List<double>();
        int cancelledCount = 0, completedCount = 0;
        for (int i = 0; i < 16; i++)
        {
            using var cancellation = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();
            Task<NativeVideoFrame?> task = reader.ReadFrameAsync(pixels, reader.Info.DurationTicks / 2, cancellation.Token);
            cancellation.CancelAfter(3);
            try { await task; completedCount++; }
            catch (OperationCanceledException) { cancelledCount++; }
            times.Add(clock.Elapsed.TotalMilliseconds);
            NativeVideoFrame frame = await reader.ReadFrameAsync(pixels, 0) ?? throw new InvalidDataException("취소 후 첫 프레임이 없습니다.");
            Require(frame.TimestampTicks == 0, "취소된 요청의 시각이 새 탐색에 섞였습니다.");
            Require(Convert.ToHexString(SHA256.HashData(pixels)) == expected, "취소된 요청의 픽셀이 새 탐색에 섞였습니다.");
        }
        Require(cancelledCount > 0, "실제 읽기 취소가 발생하지 않았습니다.");
        Results.Add(new { Stage = "진행 중 취소", Name = Path.GetFileName(path), Cancelled = cancelledCount, CompletedBeforeCancel = completedCount, ElapsedMs = times });
    }
    // 원래 컨테이너 형식을 유지한 채 반복 생성·취소·해제 후 파일 잠금이 남지 않는지 확인합니다.
    private static async Task VerifyLifetimeAsync(string sample)
    {
        string copy = Path.Combine(Path.GetDirectoryName(sample)!, $"수명 검사-{Guid.NewGuid():N}{Path.GetExtension(sample)}");
        File.Copy(sample, copy);
        try
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            for (int i = 0; i < 12; i++)
            {
                using var reader = await NativeVideoReader.OpenAsync(copy);
                var pixels = new byte[reader.FrameByteCount];
                try { await reader.ReadFrameAsync(pixels, 0, cancelled.Token); throw new InvalidOperationException("취소된 읽기가 성공했습니다."); }
                catch (OperationCanceledException) { }
                Require(await reader.ReadFrameAsync(pixels, 0) is not null, "취소 후 재사용에 실패했습니다.");
            }
            using var exclusive = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Results.Add(new { Stage = "수명·취소", Iterations = 12, ExclusiveFileAccess = true });
        }
        finally { File.Delete(copy); }
    }

    // 기준 엔진의 회전·변환 필터를 지정하여 한 장의 BGRA 프레임을 읽습니다.
    private static async Task<byte[]> DecodeReferenceAsync(string ffmpeg, string path, long ticks, string? matrix = null, bool autorotate = false, string? filter = null)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-noautorotate", "-ss",
            ((double)ticks / TimeSpan.TicksPerSecond).ToString("R", CultureInfo.InvariantCulture), "-i", path,
            "-map", "0:v:0", "-frames:v", "1", "-an", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) start.ArgumentList.Add(value);
        if (autorotate) start.ArgumentList.Remove("-noautorotate");
        if (matrix is not null && filter is not null) throw new ArgumentException("색상 비교와 변환 필터는 따로 지정하세요.");
        filter ??= matrix is null ? null : "scale=in_color_matrix="+matrix;
        if (filter is not null) { start.ArgumentList.Insert(start.ArgumentList.Count - 1, "-vf"); start.ArgumentList.Insert(start.ArgumentList.Count - 1, filter); }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("기준 디코더를 실행하지 못했습니다.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            using var bytes = new MemoryStream();
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(bytes, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string message = await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException(message);
            return bytes.ToArray();
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
    }

    // 기준 디코더의 연속 출력은 고정 버퍼로 소비해 전체 영상이 메모리에 쌓이지 않게 합니다.
    private static async Task<long> DecodeAllReferenceAsync(string ffmpeg, string path)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-noautorotate", "-i", path,
            "-map", "0:v:0", "-an", "-fps_mode", "passthrough", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("기준 연속 디코더를 실행하지 못했습니다.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            byte[] buffer = new byte[1024 * 1024];
            long total = 0;
            int read;
            while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0) total += read;
            await process.WaitForExitAsync(timeout.Token);
            string message = await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException(message);
            return total;
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
    }
    private sealed record PixelDifference(double MeanAbsoluteRgb, int Maximum, long ChangedChannels);

    // RGB 채널의 오차를 실제 수치로 남기고 알파 채널은 별도로 검사합니다.
    private static PixelDifference Difference(byte[] actual, byte[] expected)
    {
        long sum = 0, changed = 0;
        int maximum = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            if (i % 4 == 3) { Require(actual[i] == 255 && expected[i] == 255, "불투명 영상의 알파가 다릅니다."); continue; }
            int error = Math.Abs(actual[i] - expected[i]);
            sum += error; maximum = Math.Max(maximum, error);
            if (error > 0) changed++;
        }
        return new PixelDifference((double)sum / (actual.Length / 4 * 3), maximum, changed);
    }

    // 검증 실패를 종료 코드와 결과 JSON에 함께 전달합니다.
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidDataException(message); }
}
