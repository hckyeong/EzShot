namespace EzShot.Core.VideoEditing;

public readonly record struct VideoExportFrameRate(int Numerator, int Denominator)
{
    // 원래 유리수 FPS를 보존하고 새 숫자는 최대 소수점 세 자리의 정확한 분수로 변환합니다.
    public static VideoExportFrameRate FromInput(double value, int originalNumerator, int originalDenominator)
    {
        if (!double.IsFinite(value) || value < 1 || value > 240)
            throw new ArgumentException("저장 FPS는 1~240 사이의 숫자를 입력하세요.");
        if (originalDenominator > 0 && Math.Abs(value - (double)originalNumerator / originalDenominator) < .0000001)
            return new(originalNumerator, originalDenominator);
        var numerator = checked((int)Math.Round(value * 1000, MidpointRounding.AwayFromZero));
        if (Math.Abs(value - numerator / 1000d) > .0000001)
            throw new ArgumentException("저장 FPS는 소수점 세 자리까지 입력할 수 있습니다.");
        var divisor = 1000;
        var gcd = numerator;
        while (divisor != 0) (gcd, divisor) = (divisor, gcd % divisor);
        return new(numerator / gcd, 1000 / gcd);
    }
}
