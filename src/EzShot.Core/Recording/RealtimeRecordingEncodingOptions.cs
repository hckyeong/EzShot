namespace EzShot.Core.Recording;

public sealed record RealtimeRecordingEncodingOptions(
    int FrameRate,
    int VideoBitrateBitsPerSecond,
    bool UseHardwareEncoding,
    int KeyFrameInterval);
