namespace EzShot.Core.VideoEditing;

internal static class ManagedPlacementResizeReference
{
    public const int HandleCount = 8;

    // 기존 모서리 번호 0~3을 유지하고 왼쪽·오른쪽·위·아래 중앙을 4~7로 구분합니다.
    public static (int X, int Y) GetDirection(int handle) => handle switch
    {
        0 => (-1, -1), 1 => (1, -1), 2 => (-1, 1), 3 => (1, 1),
        4 => (-1, 0), 5 => (1, 0), 6 => (0, -1), 7 => (0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(handle))
    };

    // 표시와 선택 판정이 같은 모서리·변 중앙 좌표를 사용하도록 합니다.
    public static (double X, double Y) GetHandlePosition(VideoPlacement placement, int handle)
    {
        var (x, y) = GetDirection(handle);
        return (placement.X + (x + 1) * placement.Width / 2, placement.Y + (y + 1) * placement.Height / 2);
    }

    // 변 중앙은 해당 축만 바꾸고 모서리는 기존 비율·중심 조절과 최소 크기를 유지합니다.
    public static VideoPlacement Transform(VideoPlacement original, int handle, double dx, double dy, bool shift, bool centered)
    {
        var (sx, sy) = GetDirection(handle);
        var factor = centered ? 2 : 1;
        var width = Math.Max(1, original.Width + dx * sx * factor);
        var height = Math.Max(1, original.Height + dy * sy * factor);
        if (sx != 0 && sy != 0 && (original.PreserveAspect || shift))
        {
            var scale = Math.Abs(width / original.Width - 1) >= Math.Abs(height / original.Height - 1)
                ? width / original.Width : height / original.Height;
            scale = Math.Max(scale, Math.Max(1 / original.Width, 1 / original.Height));
            width = original.Width * scale;
            height = original.Height * scale;
        }
        return WithSize(original, handle, width, height, centered);
    }

    // 반대 변 또는 중심을 고정한 채 계산된 크기를 배치 좌표에 반영합니다.
    internal static VideoPlacement WithSize(VideoPlacement original, int handle, double width, double height, bool centered)
    {
        var (sx, sy) = GetDirection(handle);
        return original with
        {
            X = original.X + (centered ? (original.Width - width) / 2 : sx < 0 ? original.Width - width : 0),
            Y = original.Y + (centered ? (original.Height - height) / 2 : sy < 0 ? original.Height - height : 0),
            Width = width, Height = height, Stretch = true
        };
    }
}
