using EzShot.Core.VideoEditing;
using EzShot.Core.Windowing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.Windowing;

public sealed class NativeSettingsPolicyTests
{
    // 저장 설정의 경계와 알 수 없는 값을 이전 기본값 규칙과 비교합니다.
    [Fact]
    public void NumericSettingsKeepExistingDefaults()
    {
        foreach (var value in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 8, 20, 100, 120, 121, int.MaxValue })
        {
            var actual = NativeSettingsPolicy.Normalize(new() { RecordingFps = value, Quality = value, Ram = value, Divisor = value, PreviewFps = value });
            Assert.Equal(value > 0 ? value : 30, actual.RecordingFps);
            Assert.Equal(value is >= 0 and <= 3 ? value : 0, actual.Quality);
            Assert.Equal(value is >= 1 and <= 100 ? value : 20, actual.Ram);
            Assert.Equal(value is 1 or 2 or 4 or 8 ? value : 2, actual.Divisor);
            Assert.Equal(value is >= 0 and <= 120 ? value : 0, actual.PreviewFps);
            Assert.Equal(actual.Divisor, VideoPreviewQuality.Normalize(value));
            Assert.Equal(actual.PreviewFps, VideoPreviewFrameRate.Normalize(value));
        }
    }

    // 프레임 크기의 최소·짝수·메모리 경계와 오류 우선순서를 기존 식과 비교합니다.
    [Fact]
    public void PreviewBuffersMatchReference()
    {
        foreach (var (width, height) in new[] { (1d, 1d), (1.9, 17.3), (3841d, 2161d), (8192d, 8192d),
                     (8194d, 8192d), (double.MaxValue, 2d), (2d, double.NaN), (double.PositiveInfinity, 0d), (-1d, 100d) })
        foreach (var divisor in new[] { 0, 1, 2, 4, 8 })
            Same(() => ReferencePreview(width, height, divisor), () => VideoPreviewQuality.GetDimensions(width, height, divisor));
    }

    // 이전 프레임 크기 계산을 독립 기준으로 보존합니다.
    private static (int, int) ReferencePreview(double width, double height, int divisor)
    {
        if (divisor is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(divisor));
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new ArgumentException("미리보기의 원본 크기가 유효하지 않습니다.");
        var w = Math.Max(2, Math.Floor(width / divisor / 2) * 2);
        var h = Math.Max(2, Math.Floor(height / divisor / 2) * 2);
        if (w > int.MaxValue || h > int.MaxValue || w * h > VideoPreviewQuality.MaximumFrameBytes / 4d)
            throw new ArgumentException("선택한 미리보기 화질의 프레임이 메모리 한도를 넘습니다. 더 낮은 화질을 선택하세요.");
        return ((int)w, (int)h);
    }

    // 분수 FPS와 잘못된 설정의 검사 순서를 이전 정수식과 비교합니다.
    [Fact]
    public void PreviewRatePolicyPreservesFractionalRatesAndErrors()
    {
        foreach (var (n, d) in new[] { (60000, 1001), (30, 1), (int.MaxValue, int.MaxValue), (0, 1), (30, 0) })
        foreach (var limit in new[] { -1, 0, 15, 30, 60, 120, 121 })
            Same(() => ReferenceLimit(n, d, limit), () => NativeSettingsPolicy.LimitPreview(n, d, limit));
    }

    // 원본 FPS 제한 여부를 기존 곱셈 순서로 계산합니다.
    private static bool ReferenceLimit(int numerator, int denominator, int limit)
    {
        if (limit is < 0 or > 120) throw new ArgumentOutOfRangeException(nameof(limit));
        if (numerator <= 0 || denominator <= 0) throw new ArgumentException("원본 프레임률이 유효하지 않습니다.", "project");
        return limit != 0 && (long)limit * denominator < numerator;
    }

    // 저장 창의 허용 범위와 DPI 변환에서 소수 반올림·작은 작업 영역을 비교합니다.
    [Fact]
    public void SavedWindowSizeMatchesReference()
    {
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, -1, 99.9, 100, 100.5, 101.5, 32768, 32769, double.MaxValue })
        foreach (var dpi in new uint[] { 0, 47, 48, 96, 144, 960, 961, uint.MaxValue })
        {
            var state = new WindowState(value, value + 1, dpi);
            Assert.Equal(double.IsFinite(value) && double.IsFinite(value + 1) && value is >= 100 and <= 32768
                && value + 1 is >= 100 and <= 32768 && dpi is >= 48 and <= 960, state.IsValid);
            foreach (var work in new WindowWorkArea[] { default, new(50, 80), new(3840, 2160) })
                Same(() => new WindowPixelSize(
                    Math.Clamp((int)Math.Round(value * dpi / 96d), Math.Min(100, work.Width), work.Width),
                    Math.Clamp((int)Math.Round((value + 1) * dpi / 96d), Math.Min(100, work.Height), work.Height)),
                    () => state.ToPixels(dpi, work));
        }
    }

    // 네 종류의 기본 창 크기를 이전 반올림·최소 크기·여백 규칙과 비교합니다.
    [Fact]
    public void InitialWindowSizeMatchesReference()
    {
        Func<WindowWorkArea, WindowPixelSize>[] factories = [AdaptiveWindowSizeCalculator.CalculateMainWindowSize,
            AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize, AdaptiveWindowSizeCalculator.CalculateRecordingSaveWindowSize,
            AdaptiveWindowSizeCalculator.CalculateRecordingSaveProgressWindowSize];
        (int W, int H, int MinW, int MinH)[] sizes = [(540, 435, 540, 435), (1280, 760, 1120, 680), (1360, 620, 1160, 560), (440, 180, 440, 180)];
        foreach (var work in new WindowWorkArea[] { default, new(50, 50), new(1366, 768), new(2560, 1440), new(3840, 2160), new(2563, 1443), new(int.MaxValue, int.MaxValue) })
        for (var i = 0; i < sizes.Length; i++)
        {
            var scale = Math.Min(work.Width / 2560d, work.Height / 1440d);
            var width = Math.Min(Math.Max(sizes[i].MinW, (int)Math.Round(sizes[i].W * scale, MidpointRounding.AwayFromZero)), Math.Max(1, work.Width - 80));
            var height = Math.Min(Math.Max(sizes[i].MinH, (int)Math.Round(sizes[i].H * scale, MidpointRounding.AwayFromZero)), Math.Max(1, work.Height - 80));
            Assert.Equal(new WindowPixelSize(width, height), factories[i](work));
        }
    }

    // 값 또는 예외 형식·문구가 동일한지 확인합니다.
    private static void Same<T>(Func<T> reference, Func<T> actual)
    {
        T? before = default, after = default;
        var expectedError = Record.Exception(() => { before = reference(); });
        var actualError = Record.Exception(() => { after = actual(); });
        Assert.Equal(expectedError?.GetType(), actualError?.GetType());
        Assert.Equal(expectedError?.Message, actualError?.Message);
        if (expectedError is null) Assert.Equal(before, after);
    }
}
