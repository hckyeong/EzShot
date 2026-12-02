namespace EzShot.Core.History;

public sealed record ScreenshotHistoryItem(
    Guid Id,
    string CaptureMode,
    byte[] PngBytes,
    bool ClipboardCopied,
    DateTimeOffset CapturedAt)
{
    // 원본과 별도로 보관한 마지막 확정 편집 결과이며 기록 삭제 시 함께 해제됩니다.
    public byte[]? EditedPngBytes { get; init; }

    // 빈 캔버스의 투명 원본은 편집 전 첫 이미지에 한해 크기를 자동으로 맞출 수 있습니다.
    public bool OriginalIsEmptyCanvas { get; init; }

    // 목록 표시와 출력에는 확정 편집 결과를 우선 사용합니다.
    public byte[] DisplayPngBytes => EditedPngBytes ?? PngBytes;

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
