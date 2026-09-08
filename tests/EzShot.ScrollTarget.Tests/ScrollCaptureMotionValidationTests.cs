using System.Diagnostics;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Tests.Capture;

namespace EzShot.ScrollTarget.Tests;

[CollectionDefinition("본문 이동 검증", DisableParallelization = true)]
public sealed class ScrollCaptureMotionValidationCollection;

[Collection("본문 이동 검증")]
public sealed class ScrollCaptureMotionValidationTests
{
    // 별도 시드 120쌍에서 실제 이동량과 전체 비교·누적 비용을 함께 확인합니다.
    [Fact]
    public void Independent_Seeds_Have_Exact_Motion_Within_Existing_Budget()
    {
        var report = new List<object>();
        foreach (var (width, height) in new[] { (1278, 1270), (2560, 1271), (3840, 1944), (2500, 3400) })
        {
            var elapsed = new List<double>();
            long maximumAllocated = 0;
            for (var index = -1; index < 30; index++)
            {
                var seed = 91009 + Math.Max(0, index) * 7919;
                var displacement = new[] { 1, 2, 3, 5, 8, 17, 31, 64, 133, 267 }[Math.Max(0, index) % 10];
                var first = ScrollCaptureMotionSamples.Web(113, 3, seed, width, height);
                var next = ScrollCaptureMotionSamples.Web(113 + displacement, 7, seed, width, height);
                var composer = new ShareXScrollCaptureComposer();
                composer.Append(first);
                using var cancellation = new CancellationTokenSource(ScrollCaptureLimits.ComparisonTimeout);
                var allocation = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                var result = composer.AppendVerified(next, cancellation.Token);
                watch.Stop();
                allocation = GC.GetAllocatedBytesForCurrentThread() - allocation;
                Assert.True(result.Status == ShareXScrollCaptureAppendStatus.Matched,
                    $"{width}×{height}, 시드={seed}, 이동={displacement}, {result.MotionEvidence}, {result.AccumulationVerification}");
                Assert.Equal(displacement, result.AddedRows);
                Assert.Equal(height + displacement, composer.Result!.Height);
                Assert.False(result.Status == ShareXScrollCaptureAppendStatus.Estimated);
                Assert.True(watch.Elapsed < ScrollCaptureLimits.ComparisonTimeout);
                var auxiliary = allocation - composer.Result.Bgra32Pixels.Length;
                Assert.InRange(auxiliary, 0, ScrollCaptureMotionTracker.MaximumWorkingBytes);
                if (index < 0) continue;
                elapsed.Add(watch.Elapsed.TotalMilliseconds);
                maximumAllocated = Math.Max(maximumAllocated, auxiliary);
            }
            elapsed.Sort();
            report.Add(new { width, height, count = elapsed.Count, p95Ms = elapsed[28], maximumMs = elapsed[^1], maximumAuxiliaryBytes = maximumAllocated });
        }
        var assembly = typeof(ShareXScrollCaptureComposer).Assembly.Location;
        var assemblySha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly)));
        File.WriteAllText(Path.Combine(OutputFolder(), "본문이동-성능.json"), JsonSerializer.Serialize(
            new { assemblySha256, measurements = report }, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 별도 시드의 본문 소실과 무겹침을 고정 패널의 정지 또는 과거 이동으로 대체하지 않습니다.
    [Fact]
    public void Independent_Negatives_Do_Not_Join_Or_Falsely_Finish()
    {
        for (var index = 0; index < 30; index++)
        {
            var seed = 33013 + index * 3571;
            var composer = new ShareXScrollCaptureComposer();
            composer.Append(ScrollCaptureMotionSamples.Web(0, 0, seed));
            Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, composer.AppendVerified(ScrollCaptureMotionSamples.Web(133, 1, seed)).Status);
            var before = composer.Result;
            var unknown = ScrollCaptureMotionSamples.Web(index % 2 == 0 ? 9000 : 133, 2, seed, bodyVisible: index % 2 == 0);
            var result = composer.AppendVerified(unknown);
            Assert.True(result.Status == ShareXScrollCaptureAppendStatus.NoMatch, result.MotionEvidence?.ToString());
            Assert.Same(before, composer.Result);
            Assert.Equal(2, composer.AcceptedFrameCount);
            Assert.Equal(0, composer.EstimatedJoinCount);
        }
    }

    // 실제 수집·인코딩·재열기를 거친 PNG에서 정답 문서 좌표의 본문과 마지막 작은 이동을 검사합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(64)]
    public async Task Animated_End_Png_Roundtrips_With_Exact_Document_Rows(int lastDisplacement)
    {
        const int width = 2560, height = 1271, seed = 67003;
        var lastPosition = 133 + lastDisplacement;
        var frames = new[] { ScrollCaptureMotionSamples.Web(0, 0, seed), ScrollCaptureMotionSamples.Web(133, 1, seed),
            ScrollCaptureMotionSamples.Web(lastPosition, 2, seed), ScrollCaptureMotionSamples.Web(lastPosition, 3, seed),
            ScrollCaptureMotionSamples.Web(lastPosition, 4, seed) };
        var operations = new Operations(frames);
        var diagnostics = new ScrollCaptureDiagnosticSession("애니메이션 마지막 이동 PNG");
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions { Diagnostics = diagnostics }, new VirtualClock()).RunAsync(default);
        Assert.False(result.IsPartial, result.StopReason);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(height + lastPosition, result.OutputHeight);
        Assert.Equal(5, operations.Captures);
        Assert.Equal(3, operations.Wheels);
        Assert.Equal(1, operations.Encodings);
        var path = Path.Combine(OutputFolder(), $"마지막-{lastDisplacement}행.png");
        File.WriteAllBytes(path, result.PngBytes);
        var decoded = new ScreenshotCaptureService().DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        Assert.True(operations.EncodedFrame!.Bgra32Pixels.Span.SequenceEqual(decoded.Bgra32Pixels.Span));
        var expected = ScrollCaptureMotionSamples.Web(0, -1, seed, width, result.OutputHeight, fixedPanels: false);
        foreach (var (left, right) in new[] { (width * 2 / 5, width * 9 / 20), (width * 11 / 20, width * 3 / 5) })
        for (var y = 0; y < result.OutputHeight; y++)
        {
            var offset = (y * width + left) * 4;
            var bytes = (right - left) * 4;
            Assert.True(expected.Bgra32Pixels.Span.Slice(offset, bytes).SequenceEqual(decoded.Bgra32Pixels.Span.Slice(offset, bytes)),
                $"마지막 {lastDisplacement}행 이동 후 문서 {y}행의 본문이 다릅니다.");
        }
    }

    // 사용자 화면과 분리된 합성 표본의 PNG와 성능 기록 경로를 만듭니다.
    private static string OutputFolder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "EzShot.sln"))) root = root.Parent;
        if (root is null) throw new DirectoryNotFoundException("검사 프로젝트 경로를 찾지 못했습니다.");
        var path = Path.Combine(root.FullName, "output", "scroll-motion-qa");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class VirtualClock : ScrollCaptureSessionClock
    {
        private TimeSpan elapsed;
        public override TimeSpan Elapsed => elapsed;
        // 입력과 확인의 순서를 유지하면서 운영체제 대기만 가상 시간으로 대체합니다.
        public override Task DelayAsync(TimeSpan delay, CancellationToken token)
        { token.ThrowIfCancellationRequested(); elapsed += delay; return Task.CompletedTask; }
    }

    private sealed class Operations(ScrollCaptureFrame[] frames) : IScrollCaptureSessionOperations
    {
        public int Captures, Wheels, Encodings;
        public ScrollCaptureFrame? EncodedFrame;
        // 휠 성공을 전달하며 확인 촬영에서는 휠이 호출되지 않는지 세어 확인합니다.
        public Task ScrollAsync(int detents, Action sent, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Assert.Equal(2, detents); Wheels++; sent(); return Task.CompletedTask; }
        // 애니메이션이 매번 다른 후보를 정해진 순서로 공급합니다.
        public Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(frames[Captures++]); }
        // 제품 PNG 인코더에 누적 이미지를 그대로 전달합니다.
        public Task<byte[]> EncodeResultAsync(ScrollCaptureFrame frame, CancellationToken token)
        { Encodings++; EncodedFrame = frame; return Task.FromResult(new ScreenshotCaptureService().EncodeScrollCaptureOutput(frame, token)); }
    }
}
