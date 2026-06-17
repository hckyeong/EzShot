namespace EzShot.Core.History;

public sealed record ScreenshotHistoryItem(
    Guid Id,
    string CaptureMode,
    byte[] PngBytes,
    bool ClipboardCopied,
    DateTimeOffset CapturedAt)
{
    public static ScreenshotHistoryItem Create(
        string captureMode,
        byte[] pngBytes,
        bool clipboardCopied,
        DateTimeOffset capturedAt)
    {
        if (string.IsNullOrWhiteSpace(captureMode))
        {
            throw new ArgumentException("캡처 방식은 비어 있을 수 없습니다.", nameof(captureMode));
        }

        ArgumentNullException.ThrowIfNull(pngBytes);

        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("이미지 데이터는 비어 있을 수 없습니다.", nameof(pngBytes));
        }

        return new ScreenshotHistoryItem(Guid.NewGuid(), captureMode, pngBytes.ToArray(), clipboardCopied, capturedAt);
    }
}
