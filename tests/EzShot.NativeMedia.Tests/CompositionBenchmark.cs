using System.Diagnostics;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 네 개의 4K 원본 시계를 같은 960×540 화면에 합성하여 첫 표시와 지속 처리량을 교차 비교합니다.
    private static async Task BenchmarkCompositionAsync(string root, string ffmpeg)
    {
        string[] paths = [Path.Combine(root, "seek-2160-h264.mkv")];
        var settings = new NativeCompositionSettings { Width = 960, Height = 540, Stride = 960 * 4,
            FrameRateNumerator = 10, FrameRateDenominator = 1, BackgroundArgb = 0xff000000,
            BoundsWidth = 3840, BoundsHeight = 2160 };
        var layers = Enumerable.Range(0, 4).Select(i => new NativeCompositionVideoLayer {
            Source = 0, Stretch = 1, EndFrame = 40, OriginTicks = i * 1_000_000, Speed = 1,
            X = i % 2 * 1920, Y = i / 2 * 1080, Width = 1920, Height = 1080, Right = 1, Bottom = 1,
        }).ToArray();
        var expected = new List<byte[]>();
        await MeasureCompositionReferenceAsync(ffmpeg, paths, settings, layers, 1, expected);
        await MeasureCompositionNativeAsync(paths, settings, layers, expected);
        expected.Clear();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        for (int iteration = 0; iteration < 7; iteration++)
        {
            foreach (int engine in iteration % 2 == 0 ? new[] { -1, 1, 0 } : new[] { 0, 1, -1 })
            {
                var measurement = engine < 0
                    ? await MeasureCompositionNativeAsync(paths, settings, layers, null)
                    : await MeasureCompositionReferenceAsync(ffmpeg, paths, settings, layers, engine, null);
                Results.Add(new { Stage = "4K 네 원본 합성 측정", Iteration = iteration, Warmup = iteration == 0, Measurement = measurement });
                Console.WriteLine($"네 원본 합성 {measurement.Engine}, 반복 {iteration}: 첫 프레임 {measurement.FirstFrameMs:F2} ms, 전체 {measurement.TotalMs:F2} ms");
            }
        }
    }

    // 계획 생성·첫 원본 열기부터 네 시계의 40프레임 처리까지 연결 계층 비용을 포함합니다.
    private static async Task<RenderMeasurement> MeasureCompositionNativeAsync(string[] paths, NativeCompositionSettings settings,
        NativeCompositionVideoLayer[] layers, IReadOnlyList<byte[]>? reference)
    {
        byte[] pixels = new byte[settings.Stride * settings.Height];
        var clock = Stopwatch.StartNew();
        using var composition = NativeVideoComposition.Create(settings, paths, layers);
        double first = 0, mean = 0; int maximum = 0;
        for (int frame = 0; frame < 40; frame++)
        {
            await composition.RenderFrameAsync(frame, pixels);
            if (frame == 0) first = clock.Elapsed.TotalMilliseconds;
            if (reference is not null)
            {
                var difference = CompositionDifference(pixels, reference[frame]);
                maximum = Math.Max(maximum, difference.Maximum); mean = Math.Max(mean, difference.MeanAbsoluteRgb);
                Require(difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1, "네 원본 합성의 프레임이 기준과 다릅니다.");
            }
        }
        double elapsed = clock.Elapsed.TotalMilliseconds;
        if (reference is not null) Results.Add(new { Stage = "4K 네 원본 합성 비교", Frames = 40, Maximum = maximum, MaximumMean = mean });
        return new("Rust", first, elapsed, 40);
    }

    // 실제 제품 설정과 자동 병렬 디코더를 같은 필터·동일 프레임 수로 별도 측정합니다.
    private static async Task<RenderMeasurement> MeasureCompositionReferenceAsync(string ffmpeg, string[] paths, NativeCompositionSettings settings,
        NativeCompositionVideoLayer[] layers, int threads, List<byte[]>? retain)
    {
        var start = CompositionReferenceStart(ffmpeg, paths, settings, layers, 0, 40, threads);
        byte[] pixels = new byte[settings.Stride * settings.Height];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new IOException("합성 비교 프로세스를 시작하지 못했습니다.");
        Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            double first = 0;
            for (int frame = 0; frame < 40; frame++)
            {
                await process.StandardOutput.BaseStream.ReadExactlyAsync(pixels, timeout.Token);
                if (frame == 0) first = clock.Elapsed.TotalMilliseconds;
                retain?.Add((byte[])pixels.Clone());
            }
            Require(await process.StandardOutput.BaseStream.ReadAsync(new byte[1], timeout.Token) == 0, "합성 비교 프레임 수가 초과했습니다.");
            await process.WaitForExitAsync(timeout.Token);
            double elapsed = clock.Elapsed.TotalMilliseconds;
            Require(process.ExitCode == 0, await errors);
            return new(threads == 1 ? "FFmpeg 제품 설정" : "FFmpeg 자동 병렬", first, elapsed, 40);
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            try { await errors; } catch (OperationCanceledException) { }
            throw;
        }
    }
}
