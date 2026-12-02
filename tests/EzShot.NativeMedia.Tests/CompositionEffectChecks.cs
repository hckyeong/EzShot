using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using EzShot.NativeBridge;

internal static partial class Program
{
    private sealed record EffectReference(NativeCompositionEffectSettings Settings, string Path);

    // 동일한 도형 마스크를 기존 영상 필터 그래프와 Rust 합성기에 넣어 효과 순서·알파·영역 처리를 비교합니다.
    private static async Task VerifyCompositionEffectsAsync(string root, string ffmpeg)
    {
        Require(Marshal.SizeOf<NativeCompositionEffectSettings>() == 72, "효과 설정 ABI 크기가 다릅니다.");
        string folder = Path.GetFullPath(Path.Combine(root, "..", "composition-masks"));
        Directory.CreateDirectory(folder);
        string[] paths = [Path.Combine(root, "sampling-fixed.mp4"), Path.Combine(root, "color-tagged-full.mp4")];
        var settings = new NativeCompositionSettings { Width = 160, Height = 100, Stride = 640,
            FrameRateNumerator = 10, FrameRateDenominator = 1, BackgroundArgb = 0x50335577, BoundsWidth = 160, BoundsHeight = 100 };
        var baseLayer = new NativeCompositionVideoLayer { Stretch = 1, Speed = 1, EndFrame = 10, Width = 120, Height = 90, Right = 1, Bottom = 1 };
        NativeCompositionVideoLayer[] layers = [baseLayer, baseLayer with { Source = 1, StartFrame = 3, X = 90, Y = 5, Width = 60, Height = 38 }];
        bool compatible = true;
        foreach (var kind in Enum.GetValues<NativeCompositionEffectKind>())
        foreach (double strength in new[] { .01, 3.5, 16d, 1024d })
        {
            var effect = new NativeCompositionEffectSettings { BeforeVideo = 1, Kind = kind, X = 17, Y = 13, Width = 99, Height = 71, Stride = 99 * 4,
                StartFrame = 2, EndFrame = 7, SigmaX = strength, SigmaY = Math.Clamp(strength * .7, .01, 1024),
                BlockWidth = (uint)Math.Clamp(Math.Round(strength), 1, 1024), BlockHeight = (uint)Math.Clamp(Math.Round(strength * .7), 1, 1024) };
            var bottom = effect with { BeforeVideo = 0, Kind = NativeCompositionEffectKind.Bitmap, X = 2, Y = 2, Width = 80, Height = 80, Stride = 320, StartFrame = 0, EndFrame = 12 };
            var top = effect with { BeforeVideo = 2, Kind = NativeCompositionEffectKind.Bitmap, X = 125, Y = 80, Width = 35, Height = 20, Stride = 140, StartFrame = 0, EndFrame = 12 };
            var masks = new[] { bottom, effect, top }.Select((s, i) => new NativeCompositionEffect(s, EffectPixels(s, i + 17))).ToArray();
            var reference = new List<EffectReference>();
            for (int i = 0; i < masks.Length; i++)
            {
                string path = Path.Combine(folder, $"mask-{i}.bgra");
                await File.WriteAllBytesAsync(path, masks[i].Pixels.ToArray());
                reference.Add(new(masks[i].Settings, path));
            }
            using var composition = NativeVideoComposition.Create(settings, paths, layers, masks);
            byte[] actual = new byte[composition.FrameByteCount];
            int maximum = 0; double mean = 0;
            foreach (int frame in new[] { 0, 2, 4, 7, 11, 4 })
            {
                await composition.RenderFrameAsync(frame, actual);
                byte[] expected = await CompositionReferenceAsync(ffmpeg, paths, settings, layers, frame, reference);
                var difference = CompositionDifference(actual, expected);
                maximum = Math.Max(maximum, difference.Maximum); mean = Math.Max(mean, difference.MeanAbsoluteRgb);
                compatible &= difference.Maximum <= 3 && difference.MeanAbsoluteRgb < 1;
                Results.Add(new { Stage = "영상 효과 합성", Kind = kind.ToString(), Strength = strength, Frame = frame, Difference = difference });
            }
            Console.WriteLine($"효과 합성 {kind}, 강도 {strength}: 최대 {maximum}, 평균 {mean:F4}");
        }
        Require(compatible, "영상 효과 합성 결과가 기존 필터와 다릅니다.");
    }

    // 투명·거의 투명·반투명·불투명 픽셀을 섞어 독립 알파의 수치 경계를 검사합니다.
    private static byte[] EffectPixels(NativeCompositionEffectSettings settings, int seed)
    {
        var random = new Random(seed);
        byte[] values = new byte[settings.Stride * settings.Height];
        random.NextBytes(values);
        byte[] alpha = [0, 1, 32, 127, 128, 254, 255];
        for (int y = 0; y < settings.Height; y++)
        for (int x = 0; x < settings.Width; x++)
            values[y * settings.Stride + x * 4 + 3] = alpha[(x + y) % alpha.Length];
        return values;
    }

    // 기존 효과 그래프와 같은 영역 여백·필터·마스크·독립 알파 순서로 기준 입력을 구성합니다.
    private static string AppendEffectReference(StringBuilder graph, ProcessStartInfo start, string composed,
        EffectReference effect, NativeCompositionSettings canvas, ref int input)
    {
        // 소수 필터 값은 제품과 동일한 문자열 정밀도로 기록합니다.
        string N(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        var s = effect.Settings;
        int index = input++; string prefix = $"effect{index}";
        foreach (string a in new[] { "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{s.Width}x{s.Height}",
            "-framerate", $"{canvas.FrameRateNumerator}/{canvas.FrameRateDenominator}", "-i", effect.Path }) start.ArgumentList.Add(a);
        graph.Append($"[{index}:v]format=rgba[{prefix}png];");
        if (s.Kind != NativeCompositionEffectKind.Bitmap)
        {
            int px = s.Kind == NativeCompositionEffectKind.Blur ? (int)Math.Min(canvas.Width, Math.Ceiling(s.SigmaX * 3)) : 0;
            int py = s.Kind == NativeCompositionEffectKind.Blur ? (int)Math.Min(canvas.Height, Math.Ceiling(s.SigmaY * 3)) : 0;
            int x = Math.Max(0, (int)s.X - px), y = Math.Max(0, (int)s.Y - py);
            int w = Math.Min((int)canvas.Width, (int)(s.X + s.Width) + px) - x;
            int h = Math.Min((int)canvas.Height, (int)(s.Y + s.Height) + py) - y;
            graph.Append($"[{composed}]format=rgba,split=2[{prefix}base][{prefix}work];[{prefix}work]crop={w}:{h}:{x}:{y},");
            graph.Append(s.Kind == NativeCompositionEffectKind.Blur ? $"gblur=sigma={N(s.SigmaX)}:sigmaV={N(s.SigmaY)}" : $"pixelize=width={s.BlockWidth}:height={s.BlockHeight}");
            graph.Append($",crop={s.Width}:{s.Height}:{s.X - x}:{s.Y - y},format=rgb24[{prefix}filtered];[{prefix}png]alphaextract[{prefix}mask];");
            graph.Append($"[{prefix}filtered][{prefix}mask]alphamerge=shortest=1[{prefix}overlay];[{prefix}base][{prefix}overlay]");
        }
        else graph.Append($"[{composed}][{prefix}png]");
        graph.Append($"overlay=x={s.X}:y={s.Y}:format=rgb:alpha=straight:eof_action=pass:repeatlast=0[{prefix}out];");
        return prefix + "out";
    }
}
