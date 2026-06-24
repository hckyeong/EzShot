using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed class CaptureSelectionResult
{
    public CaptureSelectionResult(ScreenRect selectedRect, ScreenRect snapshotBounds, byte[] snapshotPng)
    {
        if (snapshotPng.Length == 0)
        {
            throw new ArgumentException("스냅샷 이미지는 비어 있을 수 없습니다.", nameof(snapshotPng));
        }

        SelectedRect = selectedRect;
        SnapshotBounds = snapshotBounds;
        SnapshotPng = snapshotPng.ToArray();
    }

    public ScreenRect SelectedRect { get; }

    public ScreenRect SnapshotBounds { get; }

    public byte[] SnapshotPng { get; }
}
