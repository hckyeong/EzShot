namespace EzShot.Core.Capture;

/// <summary>
/// 스크롤 캡처에서 비교할 BGRA32 픽셀 프레임입니다.
/// </summary>
public sealed class ScrollCaptureFrame
{
    public const int BytesPerPixel = 4;

    private readonly byte[] _bgra32Pixels;

    public ScrollCaptureFrame(int width, int height, ReadOnlySpan<byte> bgra32Pixels)
        : this(width, height, ValidateAndCopy(width, height, bgra32Pixels))
    {
    }

    private ScrollCaptureFrame(int width, int height, byte[] ownedBgra32Pixels)
    {
        Width = width;
        Height = height;
        _bgra32Pixels = ownedBgra32Pixels;
    }

    /// <summary>
    /// 호출자가 더 이상 변경하지 않는 BGRA32 배열의 소유권을 프레임으로 이전합니다.
    /// </summary>
    public static ScrollCaptureFrame FromOwnedBgra32Pixels(int width, int height, byte[] bgra32Pixels)
    {
        ArgumentNullException.ThrowIfNull(bgra32Pixels);
        ValidateDimensionsAndLength(width, height, bgra32Pixels.Length);
        return new ScrollCaptureFrame(width, height, bgra32Pixels);
    }

    private static byte[] ValidateAndCopy(int width, int height, ReadOnlySpan<byte> bgra32Pixels)
    {
        ValidateDimensionsAndLength(width, height, bgra32Pixels.Length);
        return bgra32Pixels.ToArray();
    }

    private static void ValidateDimensionsAndLength(int width, int height, int pixelLength)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "프레임 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "프레임 높이는 0보다 커야 합니다.");
        }

        long expectedLength;
        try
        {
            expectedLength = checked((long)width * height * BytesPerPixel);
        }
        catch (OverflowException)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                "프레임 크기가 BGRA32 버퍼로 표현할 수 있는 범위를 벗어났습니다.");
        }

        if (expectedLength > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                "프레임 크기가 BGRA32 버퍼로 표현할 수 있는 범위를 벗어났습니다.");
        }

        if (pixelLength != expectedLength)
        {
            throw new ArgumentException(
                $"BGRA32 픽셀 버퍼 길이는 {expectedLength}바이트여야 합니다.",
                "bgra32Pixels");
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// 프레임이 소유한 읽기 전용 BGRA32 픽셀입니다.
    /// </summary>
    public ReadOnlyMemory<byte> Bgra32Pixels => _bgra32Pixels;
}
