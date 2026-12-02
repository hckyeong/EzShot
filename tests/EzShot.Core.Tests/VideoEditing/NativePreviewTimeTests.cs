using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativePreviewTimeTests
{
    // 기존 십진수 식과 음수·큰 시각·프레임 경계의 결과 및 오버플로 범주를 비교합니다.
    [Theory]
    [InlineData(30, 1)]
    [InlineData(24, 1)]
    [InlineData(30000, 1001)]
    [InlineData(60000, 1001)]
    [InlineData(1, int.MaxValue)]
    [InlineData(int.MaxValue, 1)]
    [InlineData(int.MaxValue, int.MaxValue - 1)]
    public void NativeTimingMatchesExistingDecimalRules(int numerator, int denominator)
    {
        var values = new List<long> { long.MinValue, long.MinValue + 1, long.MaxValue, long.MaxValue - 1,
            -10_000_001, -5_000_000, -333333, -1, 0, 1, 333333, 5_000_000, 10_000_001 };
        var random = new Random(1729);
        for (var index = 0; index < 1000; index++) values.Add(random.NextInt64(long.MinValue, long.MaxValue));
        for (var frame = 0; frame < 100; frame++)
        {
            var ticks = (long)decimal.Floor((decimal)frame * denominator * TimeSpan.TicksPerSecond / numerator);
            for (var offset = -2; offset <= 2; offset++) values.Add(ticks + offset);
        }
        foreach (var value in values)
        foreach (var kind in Enum.GetValues<NativePreviewTimeKind>())
        {
            long expected;
            try { expected = Reference(kind, value, numerator, denominator); }
            catch (OverflowException)
            {
                Assert.Throws<OverflowException>(() => NativePreviewTime.Calculate(kind, value, numerator, denominator));
                continue;
            }
            var actual = NativePreviewTime.Calculate(kind, value, numerator, denominator);
            Assert.True(expected == actual, $"시각 변환 차이: {kind}, {value}, {numerator}/{denominator}, {expected} != {actual}");
        }
    }

    // 이전 제품 식을 검사 기준으로만 보존하고 제품의 대체 실행 경로로 사용하지 않습니다.
    private static long Reference(NativePreviewTimeKind kind, long value, int numerator, int denominator)
    {
        checked
        {
            if (kind == NativePreviewTimeKind.PresentationTicks)
                return (long)decimal.Floor((decimal)value * denominator * TimeSpan.TicksPerSecond / numerator);
            var frame = (decimal)value * numerator / denominator / TimeSpan.TicksPerSecond;
            var nearest = decimal.Round(frame, 0, MidpointRounding.AwayFromZero);
            if (kind == NativePreviewTimeKind.SampleFrame) return (long)nearest;
            if (kind == NativePreviewTimeKind.QuantizedTicks)
                return (long)decimal.Round((decimal)(long)nearest * denominator * TimeSpan.TicksPerSecond / numerator,
                    0, MidpointRounding.AwayFromZero);
            var nearestTicks = nearest * denominator * TimeSpan.TicksPerSecond / numerator;
            return (long)(Math.Abs(value - nearestTicks) <= 1 ? nearest : decimal.Ceiling(frame));
        }
    }
}
