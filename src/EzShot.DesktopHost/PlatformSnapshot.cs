using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.Capture;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly object _snapshotLock = new();
    private ScreenSnapshot? _snapshot;
    private sealed record ScreenSnapshot(ScreenRect Bounds, ScrollCaptureFrame Frame);

    // 오버레이가 열리기 전에 가상 화면을 한 번 촬영해 영역 선택의 원본을 고정합니다.
    private void PrepareSnapshot(CancellationToken token)
    {
        var (bounds, _) = CaptureBounds(JsonSerializer.SerializeToElement(new { mode = "screen" }));
        var frame = ScreenshotCaptureService.ReadFrame(bounds, token);
        lock (_snapshotLock) _snapshot = new(bounds, frame);
    }

    // 확정된 캡처나 취소가 끝났을 때 이 선택에서 사용한 원본 참조를 반환합니다.
    private void ClearSnapshot()
    {
        lock (_snapshotLock) _snapshot = null;
    }

    // 모니터 배경과 최종 캡처 영역을 같은 동결 프레임에서 손실 없이 자릅니다.
    private byte[] SnapshotPng(ScreenRect selection, CancellationToken token)
    {
        ScreenSnapshot snapshot;
        lock (_snapshotLock) snapshot = _snapshot ?? throw new InvalidOperationException("선택용 화면 스냅샷이 없습니다.");
        var bounds = snapshot.Bounds;
        if (selection.Width <= 0 || selection.Height <= 0 || selection.X < bounds.X || selection.Y < bounds.Y ||
            (long)selection.X + selection.Width > (long)bounds.X + bounds.Width ||
            (long)selection.Y + selection.Height > (long)bounds.Y + bounds.Height)
            throw new ArgumentException("선택한 영역이 동결 화면을 벗어났습니다.");

        var pitch = checked(selection.Width * 4);
        var pixels = new byte[checked(pitch * selection.Height)];
        var source = snapshot.Frame.Bgra32Pixels.Span;
        var sourcePitch = checked(bounds.Width * 4);
        var x = checked((selection.X - bounds.X) * 4);
        var y = selection.Y - bounds.Y;
        for (var row = 0; row < selection.Height; row++)
        {
            if (row % 64 == 0) token.ThrowIfCancellationRequested();
            source.Slice(checked((y + row) * sourcePitch + x), pitch).CopyTo(pixels.AsSpan(row * pitch, pitch));
        }
        return ScreenshotCaptureService.EncodeFramePng(
            ScrollCaptureFrame.FromOwnedBgra32Pixels(selection.Width, selection.Height, pixels), token);
    }
}
