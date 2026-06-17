namespace EzShot.Core.Recording;

public enum RecordingPreset
{
    SmallSize,
    Balanced,
    HighQuality
}

public enum GifPaletteQuality
{
    SmallSize,
    Balanced,
    HighQuality
}

public readonly record struct Mp4Quality(
    int Width,
    int Height,
    int Fps,
    int VideoBitrateBitsPerSecond,
    int AudioBitrateBitsPerSecond,
    bool IncludeSystemAudio);

public readonly record struct GifQuality(
    int Width,
    int Height,
    int Fps,
    GifPaletteQuality PaletteQuality);

public readonly record struct EstimatedByteRange(long MinBytes, long MaxBytes);
