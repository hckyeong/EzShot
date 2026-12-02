using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 기존 필터 그래프를 독립 실행하여 다중 원본·컷·빈 구간·배치·탐색의 실제 픽셀을 비교합니다.
    private static async Task VerifyCompositionAsync(string root, string ffmpeg)
    {
        Require(Marshal.SizeOf<NativeCompositionSettings>() == 56 && Marshal.SizeOf<NativeCompositionVideoLayer>() == 104,
            "합성 구조체의 ABI 크기가 다릅니다.");
        string[] paths = ["sampling-fixed.mp4", "sampling-vfr.mp4", "capture-h264.mkv", "anamorphic.mp4",
            "rotated-avc90.mp4", "color-tagged-full.mp4", "color-tagged-709.mp4"];
        paths = paths.Select(name => Path.Combine(root, name)).ToArray();
        var settings = new NativeCompositionSettings {
            Width = 160, Height = 100, Stride = 160 * 4 + 12, FrameRateNumerator = 10, FrameRateDenominator = 1,
            BackgroundArgb = 0xff1e2733, BoundsWidth = 640, BoundsHeight = 400,
        };
        var baseLayer = new NativeCompositionVideoLayer { Source = 0, Stretch = 1, StartFrame = 0, EndFrame = 35,
            Speed = 1, Width = 640, Height = 400, Right = 1, Bottom = 1 };
        var scenarios = new (string Name, NativeCompositionSettings Settings, NativeCompositionVideoLayer[] Layers)[] {
            ("단일 원본과 끝", settings, [baseLayer]),
            ("겹친 원본과 빈 구간", settings, [baseLayer with { EndFrame = 4 }, baseLayer with { Source = 1, StartFrame = 6, EndFrame = 23,
                X = 120, Y = 80, Width = 360, Height = 260, OriginTicks = -4_000_000, Speed = 1.75 }]),
            ("같은 원본의 다른 시각", settings, [baseLayer, baseLayer with { StartFrame = 3, OriginTicks = 1_230_000, Speed = .5,
                X = 200, Y = 120, Width = 300, Height = 220 }]),
            ("회전과 픽셀 비율", settings, [baseLayer with { Source = 3, Stretch = 0 }, baseLayer with {
                Source = 4, Stretch = 0, StartFrame = 4, EndFrame = 18, X = -25, Y = 13, Width = 321, Height = 277 }]),
            ("소수 자르기와 화면 밖", settings, [baseLayer with { Source = 6, X = -82.5, Y = 66.5,
                Width = 670, Height = 370, Left = .13, Top = .27, Right = .83, Bottom = .94 }]),
            ("자르기 이후 비율 유지", settings, [baseLayer with { Source = 3, Stretch = 0, X = -75, Y = -21, Width = 481, Height = 301,
                Left = .21, Top = .13, Right = .81, Bottom = .97 }, baseLayer with { Source = 4, Stretch = 0, X = 331, Y = 155,
                Width = 279, Height = 231, Left = .2, Top = .3, Right = .9, Bottom = .8 }]),
            ("컷 경계 동일 원본", settings, [baseLayer with { EndFrame = 4 }, baseLayer with { StartFrame = 4, EndFrame = 14 },
                baseLayer with { StartFrame = 14, EndFrame = 25 }]),
            ("캔버스 음수 원점", settings with { BoundsX = -100, BoundsY = -40 }, [baseLayer with { Source = 5, X = -100, Y = -40 },
                baseLayer with { Source = 4, X = 100, Y = 130, Width = 330, Height = 210 }]),
            ("역순 겹침과 투명 배경", settings with { BackgroundArgb = 0x50335077 }, [baseLayer with { Source = 6, X = 100, Y = 100, Width = 380, Height = 180 },
                baseLayer with { Source = 5, X = -20, Y = -10, Width = 300, Height = 210 }]),
            ("분수 FPS와 배속", settings with { FrameRateNumerator = 30000, FrameRateDenominator = 1001 }, [baseLayer with {
                Source = 1, OriginTicks = -3_210_000, Speed = 1.75, EndFrame = 200 }]),
            ("출력 범위만 있고 원본은 종료", settings, [baseLayer with { Source = 2, EndFrame = 200, Speed = 2 }]),
        };
        bool allCompatible = true;
        foreach (var scenario in scenarios)
        {
            using var composition = NativeVideoComposition.Create(scenario.Settings, paths, scenario.Layers);
            byte[] pixels = Enumerable.Repeat((byte)91, composition.FrameByteCount + 16).ToArray();
            int maximum = 0; double maximumMean = 0;
            int[] frames = [0, 1, 3, 4, 5, 6, 9, 14, 18, 23, 29, 35, 45, 9, 0, 23];
            foreach (int frame in frames)
            {
                await composition.RenderFrameAsync(frame, pixels);
                byte[] expected = await CompositionReferenceAsync(ffmpeg, paths, scenario.Settings, scenario.Layers, frame);
                byte[] packed = PackComposition(pixels, scenario.Settings);
                var difference = CompositionDifference(packed, expected);
                maximum = Math.Max(maximum, difference.Maximum); maximumMean = Math.Max(maximumMean, difference.MeanAbsoluteRgb);
                Require(pixels.AsSpan(composition.FrameByteCount).ToArray().All(b => b == 91), "합성이 출력 버퍼 끝을 침범했습니다.");
                for (int y = 0; y < scenario.Settings.Height; y++)
                    Require(pixels.AsSpan((int)(y * scenario.Settings.Stride + scenario.Settings.Width * 4), 12).ToArray().All(b => b == 91),
                        "합성이 행 패딩을 덮어썼습니다.");
                Results.Add(new { Stage = "다중 원본 합성", scenario.Name, Frame = frame, Difference = difference });
                allCompatible &= difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1;
                if (difference.Maximum > 3 || difference.MeanAbsoluteRgb >= 1)
                    Console.WriteLine($"합성 차이: {scenario.Name}, {frame}번, 최대 {difference.Maximum}, 평균 {difference.MeanAbsoluteRgb:F4}");
            }
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            byte[] previous = (byte[])pixels.Clone();
            try { await composition.RenderFrameAsync(0, pixels, cancellation.Token); throw new InvalidDataException("취소된 합성이 성공했습니다."); }
            catch (OperationCanceledException) { }
            Require(previous.AsSpan().SequenceEqual(pixels), "사전 취소가 출력 버퍼를 변경했습니다.");
            await composition.RenderFrameAsync(0, pixels);
            Console.WriteLine($"합성 검증 {scenario.Name}: {frames.Length}프레임, 최대 {maximum}, 평균 {maximumMean:F4}");
        }
        VerifyEmptyComposition(settings);
        Require(allCompatible, "다중 원본 합성 결과가 기존 미리보기와 다릅니다.");
    }

    // 투명 배경의 알파도 완전 일치해야 하며 색 오차는 기존 영상 검사와 같은 단위로 측정합니다.
    private static PixelDifference CompositionDifference(byte[] actual, byte[] expected)
    {
        Require(actual.Length == expected.Length, "합성 출력 길이가 다릅니다.");
        long sum = 0, changed = 0; int maximum = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            if (i % 4 == 3) { Require(actual[i] == expected[i], "합성 알파가 다릅니다."); continue; }
            int error = Math.Abs(actual[i] - expected[i]);
            sum += error; maximum = Math.Max(maximum, error);
            if (error != 0) changed++;
        }
        return new PixelDifference((double)sum / (actual.Length / 4 * 3), maximum, changed);
    }

    // 패딩이 있는 출력에서 실제 픽셀만 독립 비교용 연속 배열로 모읍니다.
    private static byte[] PackComposition(byte[] pixels, NativeCompositionSettings settings)
    {
        byte[] packed = new byte[settings.Width * settings.Height * 4];
        for (int y = 0; y < settings.Height; y++)
            pixels.AsSpan((int)(y * settings.Stride), (int)settings.Width * 4).CopyTo(packed.AsSpan(y * (int)settings.Width * 4));
        return packed;
    }

    // 빈 합성 계획은 파일 접근 없이 생성·반환되고 잘못된 시간 범위는 생성 시 거절됩니다.
    private static void VerifyEmptyComposition(NativeCompositionSettings settings)
    {
        using var empty = NativeVideoComposition.Create(settings, [], []);
        try
        {
            using var invalid = NativeVideoComposition.Create(settings, [], [new NativeCompositionVideoLayer { EndFrame = 1 }]);
            throw new InvalidDataException("없는 원본을 참조하는 합성 계획이 허용됐습니다.");
        }
        catch (ArgumentException) { }
    }

    // 독립 필터 그래프를 기존 제품의 입력 스레드 설정 또는 별도 비교용 자동 설정으로 만듭니다.
    private static ProcessStartInfo CompositionReferenceStart(string ffmpeg, string[] paths, NativeCompositionSettings s,
        NativeCompositionVideoLayer[] layers, long frame, int frames, int decoderThreads, IReadOnlyList<EffectReference>? effects = null)
    {
        // 비교 필터의 숫자 정밀도를 실제 제품 명령과 동일하게 유지합니다.
        string N(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        string fps = $"{s.FrameRateNumerator}/{s.FrameRateDenominator}";
        string argb = s.BackgroundArgb.ToString("X8", CultureInfo.InvariantCulture);
        var filter = new StringBuilder($"color=c=0x{argb[2..]}{argb[..2]}:s={s.Width}x{s.Height}:r={fps}:d={N((double)frames * s.FrameRateDenominator / s.FrameRateNumerator)},format=bgra[b0];");
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "-hide_banner", "-v", "error", "-nostdin", "-copyts", "-start_at_zero", "-filter_complex_threads", "1" }) start.ArgumentList.Add(a);
        string composed = "b0";
        int nextInput = 0;
        for (int layerIndex = 0; layerIndex <= layers.Length; layerIndex++)
        {
            foreach (var effect in effects ?? [])
                if (effect.Settings.BeforeVideo == layerIndex && effect.Settings.StartFrame <= frame && frame < effect.Settings.EndFrame)
                    composed = AppendEffectReference(filter, start, composed, effect, s, ref nextInput);
            if (layerIndex == layers.Length) break;
            var layer = layers[layerIndex];
            if (layer.StartFrame > frame || frame >= layer.EndFrame) continue;
            int index = nextInput++;
            foreach (string a in new[] { "-threads", decoderThreads.ToString(CultureInfo.InvariantCulture), "-i", paths[layer.Source] }) start.ArgumentList.Add(a);
            double x = Math.Round((layer.X - s.BoundsX) * s.Width / s.BoundsWidth, MidpointRounding.AwayFromZero);
            double y = Math.Round((layer.Y - s.BoundsY) * s.Height / s.BoundsHeight, MidpointRounding.AwayFromZero);
            int w = Math.Max(1, (int)Math.Round(layer.Width * s.Width / s.BoundsWidth, MidpointRounding.AwayFromZero));
            int h = Math.Max(1, (int)Math.Round(layer.Height * s.Height / s.BoundsHeight, MidpointRounding.AwayFromZero));
            string size = layer.Stretch == 1 ? $"{w}:{h}" : $"w='max(1,round(min({w},{h}*dar)))':h='max(1,round(min({h},{w}/dar)))'";
            filter.Append($"[{index}:v:0]settb=AVTB,setpts=(PTS-({N(layer.OriginTicks / TimeSpan.TicksPerSecond)})/TB)/{N(layer.Speed)},fps={fps}:start_time={N((double)frame * s.FrameRateDenominator / s.FrameRateNumerator)}:eof_action=pass,trim=end_frame={frames},setpts=PTS-STARTPTS");
            if (layer.Left != 0 || layer.Top != 0 || layer.Right != 1 || layer.Bottom != 1)
                filter.Append($",format=bgra,crop=w='max(1,round(iw*{N(layer.Right)})-round(iw*{N(layer.Left)}))':h='max(1,round(ih*{N(layer.Bottom)})-round(ih*{N(layer.Top)}))':x='round(iw*{N(layer.Left)})':y='round(ih*{N(layer.Top)})':exact=1");
            filter.Append($",scale={size}:flags=bilinear,setsar=1,format=bgra[v{index}];[{composed}][v{index}]overlay=x={N(x)}");
            if (layer.Stretch == 0) filter.Append($"+({w}-overlay_w)/2");
            filter.Append($":y={N(y)}");
            if (layer.Stretch == 0) filter.Append($"+({h}-overlay_h)/2");
            composed = $"video{index}out";
            filter.Append($":format=rgb:eof_action=pass:repeatlast=0[{composed}];");
        }
        filter.Append($"[{composed}]format=bgra[out]");
        foreach (string a in new[] { "-filter_complex", filter.ToString(), "-map", "[out]", "-an", "-sn", "-frames:v", frames.ToString(CultureInfo.InvariantCulture), "-threads", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) start.ArgumentList.Add(a);
        return start;
    }

    // 한 프레임만 읽고 오류·시간 초과 시 비교 프로세스를 확실하게 회수합니다.
    private static async Task<byte[]> CompositionReferenceAsync(string ffmpeg, string[] paths, NativeCompositionSettings s,
        NativeCompositionVideoLayer[] layers, long frame, IReadOnlyList<EffectReference>? effects = null)
    {
        var start = CompositionReferenceStart(ffmpeg, paths, s, layers, frame, 1, 1, effects);
        using var process = Process.Start(start) ?? throw new IOException("합성 비교 실행을 시작하지 못했습니다.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            byte[] result = new byte[s.Width * s.Height * 4];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(result, timeout.Token);
            Require(await process.StandardOutput.BaseStream.ReadAsync(new byte[1], timeout.Token) == 0, "합성 비교 출력이 한 프레임을 초과했습니다.");
            await process.WaitForExitAsync(timeout.Token);
            Require(process.ExitCode == 0, await errors);
            return result;
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
    }
}
