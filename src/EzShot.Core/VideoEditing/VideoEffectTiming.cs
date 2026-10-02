namespace EzShot.Core.VideoEditing;

// 효과 경계와 실제 프레임 표시 시각의 한 틱 반올림 차이를 공통으로 처리한다.
public static class VideoEffectTiming
{
    // 프레임 격자의 한 틱 오차는 보존하고 그 외 경계는 다음 표시 프레임으로 올린다.
    public static long GetBoundaryFrame(TimeSpan time, int numerator, int denominator)
    {
        ValidateRate(numerator, denominator);
        var frame = (decimal)time.Ticks * numerator / denominator / TimeSpan.TicksPerSecond;
        var nearest = decimal.Round(frame, 0, MidpointRounding.AwayFromZero);
        var nearestTicks = nearest * denominator * TimeSpan.TicksPerSecond / numerator;
        return checked((long)(Math.Abs(time.Ticks - nearestTicks) <= 1 ? nearest : decimal.Ceiling(frame)));
    }

    // 미리보기 공급자와 같은 규칙으로 요청 시각을 가장 가까운 프레임에 대응시킨다.
    public static long GetSampleFrame(TimeSpan time, int numerator, int denominator)
    {
        ValidateRate(numerator, denominator);
        return checked((long)decimal.Round((decimal)time.Ticks * numerator / denominator / TimeSpan.TicksPerSecond,
            0, MidpointRounding.AwayFromZero));
    }

    // 일반 효과 편집 시각을 출력 프레임 격자에 맞추고 정확한 시간 입력은 호출자가 보존한다.
    public static TimeSpan Quantize(TimeSpan time, int numerator, int denominator)
    {
        var frame = GetSampleFrame(time, numerator, denominator);
        return TimeSpan.FromTicks(checked((long)decimal.Round((decimal)frame * denominator * TimeSpan.TicksPerSecond / numerator,
            0, MidpointRounding.AwayFromZero)));
    }

    // 나눗셈 전에 프레임률의 양수 조건을 확인한다.
    private static void ValidateRate(int numerator, int denominator)
    {
        if (numerator <= 0 || denominator <= 0) throw new ArgumentOutOfRangeException(nameof(numerator), "프레임률은 양수여야 합니다.");
    }
}
