namespace EzShot.Core.Windowing;

public static class AdaptiveWindowSizeCalculator
{
    private const double ReferenceWorkAreaWidth = 2560d;
    private const double ReferenceWorkAreaHeight = 1440d;
    private const int WorkAreaMargin = 80;

    public static WindowPixelSize CalculateMainWindowSize(WindowWorkArea workArea)
    {
        return Calculate(workArea, new WindowPixelSize(540, 435), new WindowPixelSize(540, 435));
    }

    public static WindowPixelSize CalculateImageEditorWindowSize(WindowWorkArea workArea)
    {
        return Calculate(workArea, new WindowPixelSize(1280, 760), new WindowPixelSize(1120, 680));
    }

    public static WindowPixelSize CalculateRecordingSaveWindowSize(WindowWorkArea workArea)
    {
        return Calculate(workArea, new WindowPixelSize(1360, 620), new WindowPixelSize(1160, 560));
    }

    public static WindowPixelSize CalculateRecordingSaveProgressWindowSize(WindowWorkArea workArea)
    {
        return Calculate(workArea, new WindowPixelSize(440, 180), new WindowPixelSize(440, 180));
    }

    private static WindowPixelSize Calculate(WindowWorkArea workArea, WindowPixelSize referenceSize, WindowPixelSize minimumSize)
    {
        var maximumWidth = Math.Max(1, workArea.Width - WorkAreaMargin);
        var maximumHeight = Math.Max(1, workArea.Height - WorkAreaMargin);

        var scale = Math.Min(workArea.Width / ReferenceWorkAreaWidth, workArea.Height / ReferenceWorkAreaHeight);
        var scaledWidth = Round(referenceSize.Width * scale);
        var scaledHeight = Round(referenceSize.Height * scale);

        return new WindowPixelSize(
            ClampDimension(scaledWidth, minimumSize.Width, maximumWidth),
            ClampDimension(scaledHeight, minimumSize.Height, maximumHeight));
    }

    private static int ClampDimension(int scaledValue, int minimumValue, int maximumValue)
    {
        if (maximumValue < minimumValue)
        {
            return maximumValue;
        }

        return Math.Min(Math.Max(minimumValue, scaledValue), maximumValue);
    }

    private static int Round(double value)
    {
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }
}
