using EzShot.Core.Capture;

namespace EzShot.Core.Display;

public sealed record DisplayMonitor(string Name, ScreenRect Bounds, bool IsPrimary)
{
    public static string CreateDisplayName(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(zeroBasedIndex),
                "모니터 인덱스는 0 이상이어야 합니다.");
        }

        return $"모니터 {zeroBasedIndex + 1}";
    }
}
