namespace EzShot.Core.Capture;

/// <summary>
/// 같은 스크롤 위치의 연속 프레임에서 시간에 따라 변하는 화면 블록을 표시합니다.
/// </summary>
public sealed class ScrollCaptureDynamicMask
{
    public const int BlockWidth = 16;
    public const int BlockHeight = 8;

    private readonly bool[] _dynamicBlocks;

    private ScrollCaptureDynamicMask(int width, int height, bool[] ownedDynamicBlocks)
    {
        Width = width;
        Height = height;
        BlockColumns = DivideRoundUp(width, BlockWidth);
        BlockRows = DivideRoundUp(height, BlockHeight);

        if (ownedDynamicBlocks.Length != checked(BlockColumns * BlockRows))
        {
            throw new ArgumentException("동적 블록 마스크 크기가 프레임 크기와 일치하지 않습니다.", nameof(ownedDynamicBlocks));
        }

        _dynamicBlocks = ownedDynamicBlocks;
        DynamicBlockCount = ownedDynamicBlocks.Count(static value => value);
    }

    public int Width { get; }

    public int Height { get; }

    public int BlockColumns { get; }

    public int BlockRows { get; }

    public int DynamicBlockCount { get; }

    public double DynamicBlockRatio => _dynamicBlocks.Length == 0
        ? 0d
        : DynamicBlockCount / (double)_dynamicBlocks.Length;

    public static ScrollCaptureDynamicMask Empty(int width, int height)
    {
        ValidateDimensions(width, height);
        return new ScrollCaptureDynamicMask(
            width,
            height,
            new bool[checked(DivideRoundUp(width, BlockWidth) * DivideRoundUp(height, BlockHeight))]);
    }

    public bool IsDynamicAtPixel(int x, int y)
    {
        if ((uint)x >= (uint)Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x), x, "픽셀 X 좌표가 마스크 범위를 벗어났습니다.");
        }

        if ((uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y), y, "픽셀 Y 좌표가 마스크 범위를 벗어났습니다.");
        }

        return IsDynamicBlock(x / BlockWidth, y / BlockHeight);
    }

    public ScrollCaptureDynamicMask Merge(ScrollCaptureDynamicMask other)
    {
        ArgumentNullException.ThrowIfNull(other);
        ValidateSameDimensions(other);

        var mergedBlocks = _dynamicBlocks.ToArray();
        for (var index = 0; index < mergedBlocks.Length; index++)
        {
            mergedBlocks[index] |= other._dynamicBlocks[index];
        }

        return new ScrollCaptureDynamicMask(Width, Height, mergedBlocks);
    }

    internal static ScrollCaptureDynamicMask FromOwnedBlocks(int width, int height, bool[] dynamicBlocks)
    {
        ValidateDimensions(width, height);
        ArgumentNullException.ThrowIfNull(dynamicBlocks);
        return new ScrollCaptureDynamicMask(width, height, dynamicBlocks);
    }

    internal static ScrollCaptureDynamicMask FromDynamicRows(int width, int height, bool[] dynamicRows)
    {
        ValidateDimensions(width, height);
        ArgumentNullException.ThrowIfNull(dynamicRows);
        if (dynamicRows.Length != height)
        {
            throw new ArgumentException("동적 행 마스크의 길이는 프레임 높이와 같아야 합니다.", nameof(dynamicRows));
        }

        var blockColumns = DivideRoundUp(width, BlockWidth);
        var blockRows = DivideRoundUp(height, BlockHeight);
        var blocks = new bool[checked(blockColumns * blockRows)];

        for (var y = 0; y < height; y++)
        {
            if (!dynamicRows[y])
            {
                continue;
            }

            var blockRow = y / BlockHeight;
            Array.Fill(blocks, true, blockRow * blockColumns, blockColumns);
        }

        return new ScrollCaptureDynamicMask(width, height, blocks);
    }

    internal bool IsDynamicAt(int blockColumn, int pixelY)
    {
        return IsDynamicBlock(blockColumn, pixelY / BlockHeight);
    }

    internal bool[] ToDynamicRows()
    {
        var rows = new bool[Height];
        for (var y = 0; y < Height; y++)
        {
            var blockRowOffset = (y / BlockHeight) * BlockColumns;
            for (var blockColumn = 0; blockColumn < BlockColumns; blockColumn++)
            {
                if (_dynamicBlocks[blockRowOffset + blockColumn])
                {
                    rows[y] = true;
                    break;
                }
            }
        }

        return rows;
    }

    private bool IsDynamicBlock(int blockColumn, int blockRow)
    {
        return _dynamicBlocks[(blockRow * BlockColumns) + blockColumn];
    }

    private void ValidateSameDimensions(ScrollCaptureDynamicMask other)
    {
        if (Width != other.Width || Height != other.Height)
        {
            throw new ArgumentException("병합할 동적 블록 마스크의 크기가 같아야 합니다.", nameof(other));
        }
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "마스크 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "마스크 높이는 0보다 커야 합니다.");
        }
    }

    private static int DivideRoundUp(int value, int divisor)
    {
        return checked((value + divisor - 1) / divisor);
    }
}
