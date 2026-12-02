using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using EzShot.NativeBridge;
using System.Text.RegularExpressions;

internal static partial class Program
{
    // 실제 FPS 필터 결과와 모든 출력 프레임을 비교하고 임의 순서 탐색·EOF·혼합 읽기도 검증합니다.
    private static async Task VerifySamplingAsync(string path, string ffmpeg)
    {
        Require(System.Runtime.InteropServices.Marshal.SizeOf<NativeFrameRequest>() == 32, "표본 요청 ABI 크기가 다릅니다.");
        using var reader = await NativeVideoReader.OpenAsync(path);
        byte[] pixels = new byte[reader.FrameByteCount];
        bool isolateDecoderDifference = Path.GetFileName(path) == "sampling-mpeg4.mp4";
        using var baselineReader = isolateDecoderDifference ? await NativeVideoReader.OpenAsync(path) : null;
        var baselineFrames = new Dictionary<long, (long Timestamp, byte[] Pixels)>();
        foreach (var settings in new[] { (10u, 1u, 1d, 0d), (24u, 1u, .5d, 0d),
            (12u, 1u, 1.75d, 1_230_000d), (30000u, 1001u, 1d, -3_210_000d) })
        {
            var request = new NativeFrameRequest { Frame = 0, FrameRateNumerator = settings.Item1, FrameRateDenominator = settings.Item2, Speed = settings.Item3, OriginTicks = settings.Item4 };
            SamplingReference reference = await SamplingReferenceAsync(ffmpeg, path, request);
            byte[] expected = reference.Pixels;
            Require(expected.Length % pixels.Length == 0, "비교 표본이 전체 프레임 크기와 맞지 않습니다.");
            int count = expected.Length / pixels.Length;
            Require(count is > 0 and < 2000, "비교 표본 프레임 수가 검사 범위를 벗어났습니다.");
            Require(reference.SourceTicks.Length == count, "비교 도구의 원본 프레임 추적 수가 다릅니다.");
            double maximumMean = 0;
            int maximumDifference = 0;
            var clock = Stopwatch.StartNew();
            for (int frame = 0; frame < count; frame++)
            {
                request.Frame = frame;
                NativeVideoFrame actual = await reader.SampleFrameAsync(pixels, request) ?? throw new InvalidDataException($"선택 프레임 부족: {Path.GetFileName(path)}, {frame}/{count}, {settings}");
                PixelDifference difference = Difference(pixels, expected.AsSpan(frame * pixels.Length, pixels.Length).ToArray());
                Require(reference.SourceTicks[frame].Any(ticks => Math.Abs(ticks - actual.TimestampTicks) <= 5), $"선택 원본 시각 불일치: {Path.GetFileName(path)}, {frame}, {actual.TimestampTicks}, {settings}");
                if (baselineReader is null)
                    Require(difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1, $"표본 선택 불일치: {Path.GetFileName(path)}, 프레임 {frame}, 원본 시각 {actual.TimestampTicks}, 설정 {settings}, 차이 {difference}");
                else
                    await CheckSelectedNativePixelsAsync(baselineReader, baselineFrames, reference.SourceTicks[frame], actual, pixels);
                maximumMean = Math.Max(maximumMean, difference.MeanAbsoluteRgb);
                maximumDifference = Math.Max(maximumDifference, difference.Maximum);
            }
            double sequentialMs = clock.Elapsed.TotalMilliseconds;
            request.Frame = count;
            Require(await reader.SampleFrameAsync(pixels, request) is null, $"출력 EOF 불일치: {Path.GetFileName(path)}, {count}, {settings}");
            foreach (int frame in new[] { count - 1, 0, count / 2, 1, count / 3, 0 })
            {
                request.Frame = frame;
                NativeVideoFrame actual = await reader.SampleFrameAsync(pixels, request) ?? throw new InvalidDataException("임의 탐색 프레임이 없습니다.");
                Require(reference.SourceTicks[frame].Any(ticks => Math.Abs(ticks - actual.TimestampTicks) <= 5), $"임의 선택 시각 불일치: {Path.GetFileName(path)}, {frame}");
                PixelDifference difference = Difference(pixels, expected.AsSpan(frame * pixels.Length, pixels.Length).ToArray());
                if (baselineReader is null)
                    Require(difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1, $"임의 표본 선택 불일치: {Path.GetFileName(path)}, {frame}, {settings}");
                else
                    await CheckSelectedNativePixelsAsync(baselineReader, baselineFrames, reference.SourceTicks[frame], actual, pixels);
            }
            string hash = Convert.ToHexString(SHA256.HashData(pixels));
            Require(await reader.SampleFrameAsync(pixels, request) is not null && Convert.ToHexString(SHA256.HashData(pixels)) == hash, "같은 프레임 재사용 결과가 달라졌습니다.");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try { await reader.SampleFrameAsync(pixels, request, cancel.Token); throw new InvalidDataException("취소된 표본 요청이 성공했습니다."); }
            catch (OperationCanceledException) { }
            Results.Add(new { Stage = "출력 격자 선택", Name = Path.GetFileName(path), request.FrameRateNumerator, request.FrameRateDenominator, request.Speed, request.OriginTicks, Frames = count,
                MaximumDifference = maximumDifference, MaximumMean = maximumMean, SequentialMs = sequentialMs, SourceTimeVerified = true, DecoderDifferenceIsolated = isolateDecoderDifference });
        }
        var basic = new NativeFrameRequest { Frame = 0, FrameRateNumerator = 10, FrameRateDenominator = 1, Speed = 1 };
        var first = await reader.SampleFrameAsync(pixels, basic) ?? throw new InvalidDataException("첫 표시 표본이 없습니다.");
        var next = await reader.ReadFrameAsync(pixels) ?? throw new InvalidDataException("일반 읽기 전환 후 다음 프레임이 없습니다.");
        var explicitNext = await reader.ReadFrameAsync(pixels, first.TimestampTicks + 1) ?? throw new InvalidDataException("명시적 다음 프레임이 없습니다.");
        Require(next.TimestampTicks == explicitNext.TimestampTicks, "표본 선택에서 일반 읽기로 전환할 때 미리 읽은 프레임을 건너뛰었습니다.");
        Console.WriteLine($"출력 격자 검증: {Path.GetFileName(path)}");
    }

    // 제품의 시간 변환·FPS 필터와 같은 조건의 독립 비교 출력을 메모리 상한 안에서 읽습니다.
    private static async Task<SamplingReference> SamplingReferenceAsync(string ffmpeg, string path, NativeFrameRequest request)
    {
        string origin = (request.OriginTicks / TimeSpan.TicksPerSecond).ToString("0.#########", CultureInfo.InvariantCulture);
        string speed = request.Speed.ToString("0.#########", CultureInfo.InvariantCulture);
        string filter = $"settb=AVTB,showinfo@source,setpts=(PTS-({origin})/TB)/{speed},fps={request.FrameRateNumerator}/{request.FrameRateDenominator}:start_time=0:eof_action=pass,showinfo@selected,format=bgra";
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string value in new[] { "-v", "info", "-nostdin", "-copyts", "-start_at_zero", "-noautorotate", "-i", path, "-map", "0:v:0", "-vf", filter, "-an", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("표본 비교 도구를 실행하지 못했습니다.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            using var result = new MemoryStream();
            byte[] buffer = new byte[1024 * 1024];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (result.Length + count > 256 * 1024 * 1024) throw new InvalidDataException("비교 출력이 검사 메모리 상한을 초과했습니다.");
                result.Write(buffer, 0, count);
            }
            await process.WaitForExitAsync(timeout.Token);
            string message = await errors;
            if (process.ExitCode != 0) throw new InvalidDataException(message);
            return new SamplingReference(result.ToArray(), ParseSelectedSourceTimes(message));
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
    }
    private sealed record SamplingReference(byte[] Pixels, long[][] SourceTicks);

    // 시간 변환 전후의 YUV 체크섬을 연결해 비교 도구가 선택한 원본 시각을 독립적으로 추적합니다.
    private static long[][] ParseSelectedSourceTimes(string log)
    {
        var source = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        var selected = new List<string>();
        foreach (string line in log.Split('\n'))
        {
            bool isSource = line.Contains("[showinfo@source ", StringComparison.Ordinal);
            bool isSelected = line.Contains("[showinfo@selected ", StringComparison.Ordinal);
            if (!isSource && !isSelected) continue;
            Match match = Regex.Match(line, @"\bn:\s*\d+\s+pts:\s*(-?\d+).*?\bchecksum:([0-9A-F]+)\b", RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            string checksum = match.Groups[2].Value;
            if (isSource)
            {
                if (!source.TryGetValue(checksum, out var times)) source[checksum] = times = [];
                times.Add(checked(long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 10));
            }
            else selected.Add(checksum);
        }
        return selected.Select(checksum => source.TryGetValue(checksum, out var times) ? times.ToArray() : throw new InvalidDataException("선택 프레임의 원본 체크섬이 없습니다.")).ToArray();
    }

    // 디코더 고유 픽셀 차이는 별도로 남기고 선택 결과는 같은 원본 프레임과 완전히 일치해야 합니다.
    private static async Task CheckSelectedNativePixelsAsync(NativeVideoReader reader, Dictionary<long, (long Timestamp, byte[] Pixels)> cache,
        long[] candidates, NativeVideoFrame actual, byte[] pixels)
    {
        long sourceTicks = candidates.First(ticks => Math.Abs(ticks - actual.TimestampTicks) <= 5);
        if (!cache.TryGetValue(sourceTicks, out var reference))
        {
            var bytes = new byte[reader.FrameByteCount];
            var frame = await reader.ReadFrameAsync(bytes, Math.Max(0, sourceTicks - 5)) ?? throw new InvalidDataException("비교할 원본 프레임이 없습니다.");
            reference = (frame.TimestampTicks, bytes);
            cache.Add(sourceTicks, reference);
        }
        Require(reference.Timestamp == actual.TimestampTicks && reference.Pixels.AsSpan().SequenceEqual(pixels), "표본 선택과 원본 직접 읽기의 시각·픽셀이 다릅니다.");
    }    // 통일한 회전 속성을 적용한 픽셀이 기준 엔진의 자동 회전 출력과 같은지 확인합니다.
    private static async Task VerifyRotationAsync(string path,string ffmpeg)
    {
        using var reader = await NativeVideoReader.OpenAsync(path);
        byte[] pixels = new byte[reader.FrameByteCount], rotated = new byte[reader.FrameByteCount];
        Require(await reader.ReadFrameAsync(pixels,0) is not null,"회전 표본의 첫 프레임이 없습니다.");
        int width=(int)reader.Info.Width,height=(int)reader.Info.Height;
        Require(reader.Info.Rotation is 90 or 270,"90도 단위 회전 정보가 없습니다.");
        using (var plan = new NativeRasterPlan(new(width,height,width*4,NativePixelAlpha.Opaque),
            new(height,width,reader.Info.Rotation)))
            plan.Render(pixels,rotated);
        byte[] expected=await DecodeReferenceAsync(ffmpeg,path,0,autorotate:true);
        Require(expected.Length==rotated.Length,"회전 출력 크기가 다릅니다.");
        PixelDifference difference=Difference(rotated,expected);
        Require(difference.Maximum<=3 && difference.MeanAbsoluteRgb<1,"직접 컨테이너의 회전 방향이 기준 출력과 다릅니다.");
        Results.Add(new {Stage="회전 표시",Name=Path.GetFileName(path),reader.Info.Rotation,Difference=difference});
        Console.WriteLine($"회전 표시 검증: {Path.GetFileName(path)}");
    }}