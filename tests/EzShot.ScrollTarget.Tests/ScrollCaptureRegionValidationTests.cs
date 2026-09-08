using System.Diagnostics;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.Capture;

namespace EzShot.ScrollTarget.Tests;

public sealed class ScrollCaptureRegionValidationTests
{
    // 누적 패널과 직전 원시 화면을 대조해 고정 패널의 좌표 차이를 검증합니다.
    [Fact]
    public void Accumulated_And_Raw_Fixed_Panel_Evidence()
    {
        var report = new List<object>();
        foreach (var panel in new[] { 25, 40 })
        {
            var first = Frame(1278, 1270, 0, 97531, "패널", false, panel);
            var previousRaw = Frame(1278, 1270, 133, 97531, "패널", true, panel);
            var current = Frame(1278, 1270, 406, 97531, "패널", true, panel);
            var composer = new ShareXScrollCaptureComposer();
            composer.Append(first);
            composer.Append(previousRaw);
            var accumulated = ScrollCaptureRegionMatcher.Match(composer.Result!, current, 127);
            var raw = ScrollCaptureRegionMatcher.Match(previousRaw, current, 127);
            var accumulatedWithRaw = ScrollCaptureRegionMatcher.Match(composer.Result!, current, 127, previousRawFrame: previousRaw);
            var append = composer.Append(current);
            report.Add(new { panel, accumulated, raw, accumulatedWithRaw, append });
            Assert.False(accumulated.IsMatch);
            Assert.True(raw.IsMatch);
            Assert.Equal(273, raw.Evidence!.Displacement);
            Assert.True(accumulatedWithRaw.IsMatch);
            Assert.Equal(273, accumulatedWithRaw.Evidence!.Displacement);
            Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, append.Status);
            Assert.Equal(273, append.AddedRows);
        }
        File.WriteAllText(Path.Combine(OutputFolder(), "누적패널근거.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 기준행 한 픽셀 변화의 원본 실패와 보완 성공을 서로 독립된 정답으로 검증합니다.
    [Fact]
    public void Baseline_Row_Pixel_Change_Produces_Exact_Png()
    {
        var first = Frame(1278, 1270, 0, 0, "행번호");
        var current = Frame(1278, 1270, 133, 0, "행번호", true);
        var oracle = new ShareXBitmapOracle();
        using var initialBitmap = ShareXScrollCaptureMigrationTests.ToBitmap(first);
        using var currentBitmap = ShareXScrollCaptureMigrationTests.ToBitmap(current);
        using var original = oracle.CombineImages(initialBitmap, currentBitmap);
        Assert.Null(original);
        Assert.Equal(0, oracle.MatchCount);
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(first);
        var actual = composer.Append(current);
        Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, actual.Status);
        Assert.NotNull(actual.RegionEvidence);
        Assert.Equal(133, actual.RegionEvidence.Displacement);
        Assert.Equal(1403, actual.OutputHeight);
        Assert.Equal(127, actual.IgnoreBottomOffset);
        var expected = Frame(1278, 1403, 0, 0, "행번호");
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(composer.Result!.Bgra32Pixels.Span));
        SaveAndVerify(composer.Result, expected, "첫재현");
    }

    // 여러 이동과 마지막 17행을 원본 복사 규칙으로 검증하고 최종 PNG 한 장만 저장합니다.
    [Theory]
    [InlineData(0, 97531)]
    [InlineData(10, 97531)]
    [InlineData(25, 97531)]
    [InlineData(40, 97531)]
    [InlineData(25, 846721)]
    [InlineData(40, 846721)]
    public void Sequential_Png_Preserves_Body_And_Source_Pixels(int panel, int seed)
    {
        const int width = 1278, height = 1270;
        var composer = new ShareXScrollCaptureComposer();
        var expected = Frame(width, height, 0, seed, "패널", false, panel);
        composer.Append(expected);
        foreach (var start in new[] { 133, 406, 423 })
        {
            var current = Frame(width, height, start, seed, "패널", true, panel);
            var previousHeight = expected.Height;
            var result = composer.Append(current);
            Assert.True(result.Status == ShareXScrollCaptureAppendStatus.Matched, $"패널 {panel}%, 시작 {start}, 상태 {result.Status}");
            Assert.Equal(height + start, result.OutputHeight);
            var stride = width * 4;
            var pixels = new byte[result.OutputHeight * stride];
            var retained = previousHeight - result.IgnoreBottomOffset;
            expected.Bgra32Pixels.Span[..(retained * stride)].CopyTo(pixels);
            current.Bgra32Pixels.Span[((result.MatchIndex + 1) * stride)..].CopyTo(pixels.AsSpan(retained * stride));
            expected = ScrollCaptureFrame.FromOwnedBgra32Pixels(width, result.OutputHeight, pixels);
            Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(composer.Result!.Bgra32Pixels.Span));
        }
        var body = Frame(width, expected.Height, 0, seed, "패널");
        var bodyStart = width * panel / 100;
        for (var y = 0; y < expected.Height; y++)
            Assert.True(body.Bgra32Pixels.Span.Slice((y * width + bodyStart) * 4, (width - bodyStart) * 4)
                .SequenceEqual(expected.Bgra32Pixels.Span.Slice((y * width + bodyStart) * 4, (width - bodyStart) * 4)));
        SaveAndVerify(composer.Result!, expected, $"연속-패널{panel}-시드{seed}");
    }

    // 서로 다른 검증 시드 30쌍을 예열 뒤 측정하며 보완 실패를 성공으로 집계하지 않습니다.
    [Fact]
    public void Release_Region_Performance_And_Accuracy_Report()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_REGION_BENCHMARK") != "1") return;
        var rows = new List<object>();
        var failures = new List<string>();
        foreach (var size in new[] { (1278, 1270), (3840, 1944), (2500, 3400) })
        foreach (var kind in new[] { "정상", "국소변화", "패널10", "패널25", "패널40", "채널차이", "반복실패" })
        {
            var times = new List<double>();
            var allocations = new List<long>();
            var successes = 0;
            var falseMatches = 0;
            var rowErrors = 0;
            long workingBytes = 0;
            for (var iteration = -3; iteration < 30; iteration++)
            {
                var seed = 731291 + iteration * 104729;
                var displacement = 17 + (iteration + 3) * 7;
                var panel = kind.StartsWith("패널") ? int.Parse(kind[2..]) : 0;
                var first = Frame(size.Item1, size.Item2, 0, seed, kind, false, panel);
                var current = Frame(size.Item1, size.Item2, displacement, seed, kind, true, panel);
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                var began = Stopwatch.GetTimestamp();
                var match = ScrollCaptureRegionMatcher.Match(first, current, size.Item2 / 10);
                var elapsed = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                if (iteration < 0) continue;
                times.Add(elapsed); allocations.Add(allocated);
                if (match.IsMatch)
                {
                    if (kind == "반복실패") falseMatches++;
                    else if (match.Evidence!.Displacement != displacement) rowErrors++;
                    else successes++;
                }
                workingBytes = Math.Max(workingBytes, match.Evidence?.WorkingBytes ?? 0);
            }
            times.Sort();
            rows.Add(new { width = size.Item1, height = size.Item2, kind, pairs = 30,
                successes, falseMatches, rowErrors, p50Ms = times[14], p95Ms = times[28], maxMs = times[^1],
                maxAllocatedBytes = allocations.Max(), workingBytes });
            if (falseMatches != 0 || rowErrors != 0 || (kind != "반복실패" && successes != 30))
                failures.Add($"{size} {kind}: 성공 {successes}, 오연결 {falseMatches}, 행오차 {rowErrors}");
            if (workingBytes > 8 * 1024 * 1024 || allocations.Max() > 8 * 1024 * 1024 || times[^1] >= 1000)
                failures.Add($"{size} {kind}: 메모리 또는 전체 비교 1초 예산 초과");
        }
        File.WriteAllText(Path.Combine(OutputFolder(), "성능.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // 기본 비교·보완 포함 합성·장문 복사·최종 PNG 비용을 각각 별도로 기록합니다.
    [Fact]
    public void Release_Pipeline_Phase_Report()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_REGION_BENCHMARK") != "1") return;
        var report = new List<object>();
        var service = new ScreenshotCaptureService();
        foreach (var size in new[] { (1278, 1270), (3840, 1944), (2500, 3400) })
        {
            var baseline = new List<double>();
            var append = new List<double>();
            var encode = new List<double>();
            var copy = new List<double>();
            for (var index = -3; index < 30; index++)
            {
                var first = Frame(size.Item1, size.Item2, 0, 995377 + index * 7919, "정상");
                var current = Frame(size.Item1, size.Item2, 133 + index + 3, 995377 + index * 7919, "국소변화", true);
                using var firstBitmap = ShareXScrollCaptureMigrationTests.ToBitmap(first);
                using var currentBitmap = ShareXScrollCaptureMigrationTests.ToBitmap(current);
                var oracle = new ShareXBitmapOracle();
                var began = Stopwatch.GetTimestamp();
                using var original = oracle.CombineImages(firstBitmap, currentBitmap);
                var baselineMs = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                var composer = new ShareXScrollCaptureComposer();
                composer.Append(first);
                began = Stopwatch.GetTimestamp();
                var result = composer.Append(current);
                var appendMs = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
                began = Stopwatch.GetTimestamp();
                var png = service.EncodeScrollCaptureOutput(composer.Result!);
                var encodeMs = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                var longBytes = new byte[checked(size.Item1 * Math.Min(10000, 25000000 / size.Item1) * 4)];
                began = Stopwatch.GetTimestamp();
                var copied = longBytes.ToArray();
                var copyMs = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                GC.KeepAlive(copied); GC.KeepAlive(png);
                if (index < 0) continue;
                baseline.Add(baselineMs); append.Add(appendMs); encode.Add(encodeMs); copy.Add(copyMs);
            }
            report.Add(new { width = size.Item1, height = size.Item2, samples = 30,
                baselineOracle = Summary(baseline), appendIncludingFallbackAndCopy = Summary(append),
                finalPng = Summary(encode), longArrayCopy = Summary(copy) });
        }
        File.WriteAllText(Path.Combine(OutputFolder(), "단계성능.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 측정값을 정렬하여 실제 시계의 중앙값과 상위 지연을 반환합니다.
    private static object Summary(List<double> values)
    {
        values.Sort();
        return new { p50Ms = values[14], p95Ms = values[28], maxMs = values[^1] };
    }

    // 실제 긴 누적 상태의 마지막 보완 합성을 측정하고 모든 문서 행과 동시 메모리 예산을 확인합니다.
    [Fact]
    public void Long_Accumulated_Composer_Append_Preserves_Exact_Rows()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_REGION_BENCHMARK") != "1") return;
        var report = new List<object>();
        foreach (var size in new[] { (1278, 1270), (3840, 1944), (2500, 3400) })
        {
            var width = size.Item1;
            var height = size.Item2;
            var composer = new ShareXScrollCaptureComposer();
            composer.Append(Frame(width, height, 0, 0, "행번호"));
            var start = 0;
            while ((long)width * (height + start + height / 2) < 20_000_000)
            {
                start += height / 2;
                var appended = composer.Append(Frame(width, height, start, 0, "행번호"));
                Assert.Equal(height + start, appended.OutputHeight);
            }
            var previousHeight = composer.Result!.Height;
            var final = Frame(width, height, start + 17, 0, "행번호");
            var bytes = final.Bgra32Pixels.ToArray();
            bytes[((height - height / 10 - 17 - 1) * width + width / 2) * 4] ^= 1;
            final = ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, bytes);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var began = Stopwatch.GetTimestamp();
            var result = composer.Append(final);
            var milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, result.Status);
            Assert.NotNull(result.RegionEvidence);
            Assert.Equal(17, result.RegionEvidence.Displacement);
            Assert.Equal(previousHeight + 17, result.OutputHeight);
            var expected = Frame(width, result.OutputHeight, 0, 0, "행번호");
            Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(composer.Result!.Bgra32Pixels.Span));
            var workingBytes = (long)width * (previousHeight + result.OutputHeight + 2L * height) * 4 + result.RegionWorkingBytes;
            Assert.InRange(workingBytes, 1, ScrollCaptureLimits.MaximumCompositionWorkingBytes);
            report.Add(new { width, height, previousHeight, result.OutputHeight, milliseconds, allocated, workingBytes,
                referenceOnly = true, samples = 1, exactPixels = true });
        }
        File.WriteAllText(Path.Combine(OutputFolder(), "장문실제합성.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 문서 좌표 기반 픽셀과 고정 패널·반복·채널 변화를 독립적으로 생성합니다.
    private static ScrollCaptureFrame Frame(int width, int height, int start, int seed, string kind, bool changed = false, int panel = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var row = x < width * panel / 100 ? y : start + y;
            uint value = kind == "행번호" ? (uint)row : unchecked((uint)(row * 7919 + x / 32 * 104729 + seed));
            if (kind == "반복실패") value = (uint)((row % 16) * 151515);
            else if (kind != "행번호") { value ^= value << 13; value ^= value >> 17; value ^= value << 5; }
            if (changed && kind == "국소변화" && x >= width / 3 && x < width / 2 && y >= height / 5 && y < height / 3)
                value ^= 0x005aa5ff;
            var index = (y * width + x) * 4;
            pixels[index] = (byte)value; pixels[index + 1] = (byte)(value >> 8); pixels[index + 2] = (byte)(value >> 16); pixels[index + 3] = 255;
            if (changed && kind == "채널차이") pixels[index] ^= 1;
        }
        if (changed && kind != "정상" && kind != "반복실패")
        {
            var target = Math.Clamp(height - Math.Max(50, height / 10) - start - 1, 0, height - 1);
            pixels[(target * width + width / 2) * 4] ^= 1;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 제품 PNG 인코더로 한 번 저장한 후 디코더로 모든 원본 픽셀을 확인합니다.
    private static void SaveAndVerify(ScrollCaptureFrame actual, ScrollCaptureFrame expected, string name)
    {
        var service = new ScreenshotCaptureService();
        var png = service.EncodeScrollCaptureOutput(actual);
        var folder = Path.Combine(OutputFolder(), name);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "스크롤캡처.png");
        File.WriteAllBytes(path, png);
        var reopened = service.DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        Assert.Equal(expected.Width, reopened.Width);
        Assert.Equal(expected.Height, reopened.Height);
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
        Assert.Single(Directory.GetFiles(folder, "*.png"));
    }

    // 검증 산출물을 전용 폴더에만 기록합니다.
    private static string OutputFolder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "EzShot.sln"))) root = root.Parent;
        var folder = Path.Combine(root!.FullName, "output", "scroll-region-qa");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
