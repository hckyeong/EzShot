using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using Xunit.Abstractions;

namespace EzShot.ScrollTarget.Tests;

public sealed class ScrollCapturePixelPipelineTests(ITestOutputHelper output)
{
    private readonly ScreenshotCaptureService screenshot = new();

    // 하단 여백 변화 시 기존 자체 보정 대신 원본 ShareX의 누적 결과를 보존합니다.
    [Theory]
    [InlineData(1278, 1270)]
    [InlineData(3840, 1944)]
    public async Task Changing_Blank_Bottom_Preserves_ShareX_Bitmap_Result(int width, int height)
    {
        var positions = new[] { 0, 133, 400, 817, 834 };
        var frames = positions.Select(start => CreateBlankDocumentFrame(width, height, start, height - 90, height + 133)).ToArray();
        var expected = ShareXScrollCaptureMigrationTests.Verify(frames);
        var operations = new PixelOperations(screenshot, [.. frames, frames[^1]]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(SaveProof(result, $"원본-하단여백-{width}x{height}")));
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
    }

    // 하단 띠 변화 시 원본과 동일한 결과를 검증하며 완전한 본문 복원을 보장하지 않습니다.
    [Theory]
    [InlineData(48, 48, 24, 24, 0)]
    [InlineData(0, 0, 24, 48, 48)]
    [InlineData(24, 24, 25, 25, 24)]
    [InlineData(0, 0, 300, 300, 300)]
    public async Task Changing_Footer_Height_Preserves_ShareX_Bitmap_Result(int first, int second, int third, int fourth, int fifth)
    {
        const int width = 1278, height = 1270;
        var footers = new[] { first, second, third, fourth, fifth };
        var positions = new[] { 0, 133, 400, 817, 834 };
        var frames = positions.Select((start, index) => CreateProofFrame(width, height, start, footers[index])).ToArray();
        var operations = new PixelOperations(screenshot, [.. frames, frames[^1], frames[^1]]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        var path = SaveProof(result, $"하단변화-{string.Join('-', footers)}");
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        var expected = ShareXScrollCaptureMigrationTests.Verify(frames);
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span), "하단 변화 구간의 본문 또는 마지막 하단이 원본과 다릅니다.");
    }

    // 늦게 생긴 큰 하단의 보완 이동과 실제 원본 복사 결과를 독립된 행 정답으로 검증합니다.
    [Fact]
    public async Task Late_Large_Footer_Preserves_Ground_Truth_Displacement_And_Source_Copy()
    {
        const int width = 1278, height = 1270;
        var positions = new[] { 0, 1100, 1120, 1140, 1150 };
        var footers = new[] { 0, 0, 300, 300, 300 };
        var frames = positions.Select((start, index) => CreateProofFrame(width, height, start, footers[index])).ToArray();
        var operations = new PixelOperations(screenshot, [.. frames, frames[^1], frames[^1]]);
        var diagnostics = new ScrollCaptureDiagnosticSession("큰 이동 뒤 하단 변화");
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions { Diagnostics = diagnostics }, new VirtualClock()).RunAsync(CancellationToken.None);
        Assert.True(result.FrameCount == frames.Length, string.Join(" / ", diagnostics.GetSnapshot().Measurements.Values));
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(SaveProof(result, "하단변화-이전겹침보다큰하단")));
        var composer = new ShareXScrollCaptureComposer();
        var expected = frames[0];
        composer.Append(expected);
        for (var index = 1; index < frames.Length; index++)
        {
            var append = composer.Append(frames[index]);
            var displacement = positions[index] - positions[index - 1];
            Assert.Equal(ShareXScrollCaptureAppendStatus.Matched, append.Status);
            Assert.Equal(displacement, append.AddedRows);
            var retained = expected.Height - append.IgnoreBottomOffset;
            var sourceStart = height - append.IgnoreBottomOffset - displacement;
            var stride = width * 4;
            var pixels = new byte[(expected.Height + displacement) * stride];
            expected.Bgra32Pixels.Span[..(retained * stride)].CopyTo(pixels);
            frames[index].Bgra32Pixels.Span[(sourceStart * stride)..].CopyTo(pixels.AsSpan(retained * stride));
            expected = ScrollCaptureFrame.FromOwnedBgra32Pixels(width, expected.Height + displacement, pixels);
        }
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
    }

    // 같은 문서 좌표에 넓은 흰 여백을 넣어 실제 고정 UI가 없는 하단 관측 변화를 재현합니다.
    private static ScrollCaptureFrame CreateBlankDocumentFrame(int width, int height, int start, int blankStart, int blankEnd)
    {
        var pixels = CreateProofFrame(width, height, start).Bgra32Pixels.ToArray();
        for (var y = Math.Max(0, blankStart - start); y < Math.Min(height, blankEnd - start); y++)
            pixels.AsSpan(y * width * 4, width * 4).Fill(255);
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 세 번의 실제 이동과 마지막 짧은 이동을 합성한 PNG 한 장을 저장한 뒤 모든 픽셀을 다시 읽습니다.
    [Theory]
    [InlineData(1920, 972, 0)]
    [InlineData(3840, 1944, 0)]
    [InlineData(2500, 3400, 0)]
    [InlineData(3840, 1944, 24)]
    public async Task Single_Png_Reopens_With_Exact_First_Middle_Last_And_Footer(int width, int height, int footer)
    {
        var lastStart = 174 + height * 4 / 5 + 17;
        var last = CreateProofFrame(width, height, lastStart, footer);
        var operations = new PixelOperations(screenshot, [CreateProofFrame(width, height, 0, footer),
            CreateProofFrame(width, height, 174, footer), CreateProofFrame(width, height, lastStart - 17, footer), last, last, last]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        Assert.False(result.IsPartial, result.StopReason);
        Assert.Equal(4, result.FrameCount);
        Assert.Equal(height + lastStart, result.OutputHeight);
        var path = SaveProof(result, $"완료-{width}x{height}-하단{footer}");
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        var expected = CreateProofFrame(width, height + lastStart, 0, footer);
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span), "첫 행·이음부·마지막 행 또는 고정 하단이 원본과 다릅니다.");
        output.WriteLine($"실제 PNG 저장·다시 열기·전 픽셀 일치: {path} · {reopened.Width}×{reopened.Height} · {result.PngBytes.Length}바이트");
    }

    // 수집 중단마다 마지막 확정 구간만 포함한 PNG가 실제로 열리고 원본과 일치합니다.
    [Theory]
    [InlineData("입력", "SC-INPUT")]
    [InlineData("촬영", "SC-CAPTURE")]
    [InlineData("대상크기", "SC-TARGET")]
    [InlineData("처리시간", "SC-PROCESSING-TIMEOUT")]
    public async Task Interrupted_Collection_Still_Saves_One_Exact_Partial_Png(string phase, string code)
    {
        const int width = 1920;
        const int height = 972;
        var clock = new VirtualClock();
        var first = CreateProofFrame(width, height, 0);
        var middle = CreateProofFrame(width, height, 174);
        var third = phase == "대상크기" ? CreateProofFrame(width + 1, height, 348)
            : CreateProofFrame(width, height, 348);
        var operations = new PixelOperations(screenshot, [first, middle, third, third]) { FailurePhase = phase, Clock = clock };
        var diagnostics = new ScrollCaptureDiagnosticSession("부분 PNG 실제 픽셀 검사");
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions { Diagnostics = diagnostics }, clock).RunAsync(CancellationToken.None);
        Assert.True(result.IsPartial);
        Assert.Equal(code, result.StopReason);
        Assert.Equal(2, result.FrameCount);
        var path = SaveProof(result, $"부분-{phase}");
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        var expected = CreateProofFrame(width, height + 174, 0);
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
        Assert.Equal(1, operations.Encoded);
        output.WriteLine($"부분 PNG 저장·다시 열기·전 픽셀 일치: {phase} · {path}");
    }

    // 프레임별 PNG 보관이 사라져 최종 인코딩 실패는 가짜 부분 PNG를 반환할 수 없습니다.
    [Fact]
    public async Task Final_Encoding_Failure_Does_Not_Return_A_Png()
    {
        var first = CreateProofFrame(97, 300, 0);
        var last = CreateProofFrame(97, 300, 133);
        var operations = new PixelOperations(screenshot, [first, last, last]) { FailurePhase = "인코딩" };
        await Assert.ThrowsAnyAsync<Exception>(() => new ScrollCaptureSessionRunner(operations,
            new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None));
        Assert.Equal(1, operations.Encoded);
    }

    // 무겹침 후보는 과거 위치로 추정하지 않고 마지막 검증된 구간만 PNG로 보존합니다.
    [Fact]
    public async Task Failed_Row_Match_Uses_Best_Guess_As_Partial_Png()
    {
        var frames = new[] { CreateProofFrame(97, 400, 0), CreateProofFrame(97, 400, 133), CreateProofFrame(97, 400, 9000) };
        var operations = new PixelOperations(screenshot, [.. frames, frames[^1]]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        Assert.True(result.IsPartial);
        Assert.Equal(2, result.FrameCount);
        Assert.Equal("SC-OVERLAP", result.StopReason);
        Assert.False(result.HasEstimatedJoins);
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(SaveProof(result, "부분-무겹침거절")));
        Assert.True(ShareXScrollCaptureMigrationTests.Verify(frames[..2]).Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
        Assert.Equal(1, operations.Encoded);
    }

    // 애니메이션이 있는 행은 자체 띠 투표 대신 원본의 연속 행 매칭 결과로 검증합니다.
    [Fact]
    public async Task Animation_In_One_Overlap_Strip_Does_Not_Prevent_Png()
    {
        const int width = 1920;
        const int height = 972;
        var first = CreateProofFrame(width, height, 0);
        var middle = CreateProofFrame(width, height, 174);
        var pixels = middle.Bgra32Pixels.ToArray();
        for (var y = 330; y < 410; y++)
        for (var x = 0; x < width; x++) pixels[(y * width + x) * 4] ^= 127;
        var animated = ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
        var last = CreateProofFrame(width, height, 400);
        var operations = new PixelOperations(screenshot, [first, animated, last, last, last]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        Assert.False(result.IsPartial, result.StopReason);
        Assert.Equal(3, result.FrameCount);
        var path = SaveProof(result, "완료-한띠애니메이션");
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(path));
        Assert.True(ShareXScrollCaptureMigrationTests.Verify([first, animated, last]).Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
    }

    // 이동이 확인되지 않아도 첫 화면 PNG를 제공하되 전체 촬영 성공과 구분합니다.
    [Fact]
    public async Task First_Only_Png_Is_Explicitly_Partial()
    {
        var frame = CreateProofFrame(1920, 972, 0);
        var operations = new PixelOperations(screenshot, [frame, frame, frame]);
        var result = await new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock()).RunAsync(CancellationToken.None);
        Assert.True(result.IsPartial);
        Assert.Equal("SC-NOMOVE", result.StopReason);
        Assert.Equal(1, result.FrameCount);
        var reopened = screenshot.DecodeScrollCaptureFrame(File.ReadAllBytes(SaveProof(result, "부분-첫화면")));
        Assert.True(frame.Bgra32Pixels.Span.SequenceEqual(reopened.Bgra32Pixels.Span));
    }

    // 자체 검증 결과마다 하나의 PNG를 프로젝트 산출물 폴더에 저장합니다.
    private static string SaveProof(BrowserScrollCaptureResult result, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "EzShot.sln"))) root = root.Parent;
        if (root is null) throw new DirectoryNotFoundException("프로젝트 경로를 찾지 못했습니다.");
        var folder = Path.Combine(root.FullName, "output", "scroll-region-qa", "png", name);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "스크롤캡처.png");
        File.WriteAllBytes(path, result.PngBytes);
        Assert.Single(Directory.GetFiles(folder, "*.png"));
        return path;
    }

    // 행마다 다른 무늬를 넓은 가로 블록에 배치해 정답이 명확하고 압축 가능한 문서를 만듭니다.
    private static ScrollCaptureFrame CreateProofFrame(int width, int height, int start, int footer = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = unchecked((uint)((start + y) * 7919 + x / 48 * 104729 + 3571));
            value ^= value << 13; value ^= value >> 17; value ^= value << 5;
            var i = (y * width + x) * 4;
            pixels[i] = y >= height - footer ? (byte)230 : (byte)value;
            pixels[i + 1] = y >= height - footer ? (byte)230 : (byte)(value >> 8);
            pixels[i + 2] = y >= height - footer ? (byte)230 : (byte)(value >> 16);
            pixels[i + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 홀수 너비와 최대 크기에서 원시 픽셀·행 방향·알파·PNG 왕복 결과가 일치합니다.
    [Theory]
    [InlineData(97, 131)]
    [InlineData(2239, 1233)]
    [InlineData(2500, 3400)]
    public void Raw_And_Png_Pixels_Roundtrip_Exactly(int width, int height)
    {
        var expected = CreateFrame(width, height, 0);
        using var bitmap = CreateBitmap(expected);
        var raw = ScreenshotCaptureService.ReadScrollCaptureBitmap(bitmap);
        var decoded = screenshot.DecodeScrollCaptureFrame(screenshot.EncodeScrollCaptureFrame(raw));
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(raw.Bgra32Pixels.Span));
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(decoded.Bgra32Pixels.Span));
    }

    // 실제 수집기·비교기·PNG 인코더·합성기를 연결해 행 누락과 중복을 픽셀로 검사합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public async Task Sequential_Collection_Stitches_Exact_Rows_With_An_Optional_Fixed_Footer(int footer)
    {
        const int width = 192;
        const int height = 256;
        const int step = 40;
        var first = CreateFrame(width, height, 0, footer);
        var middle = CreateFrame(width, height, step, footer);
        var last = CreateFrame(width, height, step * 2, footer);
        var operations = new PixelOperations(screenshot, [first, middle, last, last]);
        var runner = new ScrollCaptureSessionRunner(operations, new ScrollCaptureSessionOptions(), new VirtualClock());

        var result = await runner.RunAsync(CancellationToken.None);

        var expected = CreateFrame(width, height + step * 2, 0, footer);
        var actual = screenshot.DecodeScrollCaptureFrame(result.PngBytes);
        Assert.Equal(3, result.FrameCount);
        Assert.Equal(height + step * 2, result.OutputHeight);
        Assert.True(expected.Bgra32Pixels.Span.SequenceEqual(actual.Bgra32Pixels.Span), "합성된 행과 기대 픽셀이 다릅니다.");
        Assert.Equal(1, operations.Encoded);
    }

    // 동일 비트맵에서 기존 PNG 왕복과 원시 읽기의 시간을 측정하며 화면 복사 비용은 포함하지 않습니다.
    [Fact]
    public void Compare_Conversion_Cost_On_The_Same_Large_Bitmap()
    {
        const int width = 2239;
        const int height = 1233;
        var first = CreateFrame(width, height, 0);
        var moved = CreateFrame(width, height, 120);
        using var bitmap = CreateBitmap(first);
        using var warmup = new MemoryStream();
        bitmap.Save(warmup, ImageFormat.Png);
        screenshot.DecodeScrollCaptureFrame(warmup.ToArray());
        ScreenshotCaptureService.ReadScrollCaptureBitmap(bitmap);
        var encodeTimes = new List<double>();
        var decodeTimes = new List<double>();
        var rawTimes = new List<double>();
        var compareTimes = new List<double>();
        var detector = new ScrollCaptureOverlapDetector();
        for (var index = 0; index < 5; index++)
        {
            var started = Stopwatch.GetTimestamp();
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            var png = stream.ToArray();
            encodeTimes.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            started = Stopwatch.GetTimestamp();
            var decoded = screenshot.DecodeScrollCaptureFrame(png);
            decodeTimes.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            started = Stopwatch.GetTimestamp();
            var raw = ScreenshotCaptureService.ReadScrollCaptureBitmap(bitmap);
            rawTimes.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Assert.True(decoded.Bgra32Pixels.Span.SequenceEqual(raw.Bgra32Pixels.Span));
            started = Stopwatch.GetTimestamp();
            var overlap = detector.Detect(raw, moved);
            compareTimes.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Assert.Equal(ScrollCaptureOverlapStatus.Matched, overlap.Status);
        }
        output.WriteLine($"변환 성능 · {width}×{height}, 5회 평균 · 기존 PNG 인코딩={encodeTimes.Average():F2}ms, 디코딩={decodeTimes.Average():F2}ms, 원시 읽기={rawTimes.Average():F2}ms, 겹침 비교={compareTimes.Average():F2}ms");
        output.WriteLine("합성 데이터·메모리 스트림 기준입니다. 실제 화면 복사·임시 파일 I/O·Chrome 렌더 지연은 포함하지 않습니다.");
    }

    // 취소된 변환은 PNG를 반환하지 않으며 같은 서비스를 이어서 정상 사용할 수 있습니다.
    [Fact]
    public void Canceled_Native_Conversion_Releases_Resources_For_The_Next_Run()
    {
        var frame = CreateFrame(97, 131, 0);
        using var bitmap = CreateBitmap(frame);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ScreenshotCaptureService.ReadScrollCaptureBitmap(bitmap, canceled.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => screenshot.EncodeScrollCaptureFrame(frame, canceled.Token));
        var png = screenshot.EncodeScrollCaptureFrame(frame);
        Assert.ThrowsAny<OperationCanceledException>(() => screenshot.StitchScrollCapturePngs([png], [], cancellationToken: canceled.Token));
        Assert.NotEmpty(screenshot.StitchScrollCapturePngs([png], []));
    }

    // 행 번호에 대응하는 자체 무늬와 고정 하단을 생성합니다.
    private static ScrollCaptureFrame CreateFrame(int width, int height, int start, int footer = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = (y * width + x) * 4;
            var value = unchecked((uint)((start + y) * 7919 + x * 104729 + 3571));
            value ^= value << 13; value ^= value >> 17; value ^= value << 5;
            pixels[index] = y >= height - footer ? (byte)230 : (byte)value;
            pixels[index + 1] = y >= height - footer ? (byte)230 : (byte)(value >> 8);
            pixels[index + 2] = y >= height - footer ? (byte)230 : (byte)(value >> 16);
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 사용자 화면을 읽지 않고 동일 원시 데이터를 가진 GDI 비트맵을 만듭니다.
    private static Bitmap CreateBitmap(ScrollCaptureFrame frame)
    {
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = frame.Bgra32Pixels.ToArray();
            for (var row = 0; row < frame.Height; row++)
                Marshal.Copy(pixels, row * frame.Width * 4, IntPtr.Add(data.Scan0, row * data.Stride), frame.Width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }

    private sealed class VirtualClock : ScrollCaptureSessionClock
    {
        private TimeSpan elapsed;
        public override TimeSpan Elapsed => elapsed;
        // 수집 시간 초과를 주입하되 최종 PNG는 독립 예산으로 실행합니다.
        public void Advance(TimeSpan value) => elapsed += value;
        // 렌더 대기만 가상으로 경과시키고 실제 픽셀 처리 코드는 그대로 실행합니다.
        public override Task DelayAsync(TimeSpan delay, CancellationToken token)
        { token.ThrowIfCancellationRequested(); elapsed += delay; return Task.CompletedTask; }
    }

    private sealed class PixelOperations(ScreenshotCaptureService screenshot, ScrollCaptureFrame[] frames) : IScrollCaptureSessionOperations
    {
        private int captured;
        public int Encoded;
        private int wheels;
        public string? FailurePhase;
        public VirtualClock? Clock;
        // 실제 사용자 창에 입력하지 않고 수집기 전송 완료 경계를 실행합니다.
        public Task ScrollAsync(int detents, Action sent, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); wheels++;
            if (wheels == 2 && FailurePhase == "입력") throw new ScrollCaptureOperationException("SC-INPUT", "검사용 입력 중단");
            if (wheels == 2 && FailurePhase == "처리시간") Clock!.Advance(TimeSpan.FromSeconds(11));
            sent(); return Task.CompletedTask;
        }
        // 직접 만든 정적 화면을 정해진 순서대로 공급합니다.
        public Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (captured == 2 && FailurePhase == "촬영") throw new ScrollCaptureOperationException("SC-CAPTURE", "검사용 촬영 중단");
            return Task.FromResult(frames[captured++]);
        }
        // 누적 원시 결과를 실제 제품 인코더로 딱 한 번 PNG로 변환합니다.
        public Task<byte[]> EncodeResultAsync(ScrollCaptureFrame frame, CancellationToken token)
        {
            Encoded++;
            if (FailurePhase == "인코딩") throw new ScrollCaptureOperationException("SC-CAPTURE", "검사용 최종 인코딩 중단");
            return Task.FromResult(screenshot.EncodeScrollCaptureOutput(frame, token));
        }
    }
}
