using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed class ScreenshotCaptureService
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public byte[] CaptureRegionPng(ScreenRect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            throw new ArgumentException("캡처 영역의 너비와 높이는 0보다 커야 합니다.", nameof(rect));
        }

        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public byte[] CaptureFullScreenPng()
    {
        return CaptureRegionPng(GetVirtualScreenBounds());
    }

    public byte[] CropRegionFromSnapshotPng(byte[] snapshotPng, ScreenRect snapshotBounds, ScreenRect rect)
    {
        if (snapshotPng.Length == 0)
        {
            throw new ArgumentException("스냅샷 이미지는 비어 있을 수 없습니다.", nameof(snapshotPng));
        }

        if (rect.Width <= 0 || rect.Height <= 0)
        {
            throw new ArgumentException("캡처 영역의 너비와 높이는 0보다 커야 합니다.", nameof(rect));
        }

        var cropX = rect.X - snapshotBounds.X;
        var cropY = rect.Y - snapshotBounds.Y;

        if (cropX < 0 ||
            cropY < 0 ||
            cropX + rect.Width > snapshotBounds.Width ||
            cropY + rect.Height > snapshotBounds.Height)
        {
            throw new ArgumentException("캡처 영역이 스냅샷 범위를 벗어났습니다.", nameof(rect));
        }

        using var inputStream = new MemoryStream(snapshotPng);
        using var sourceImage = Image.FromStream(inputStream);
        using var sourceBitmap = new Bitmap(sourceImage);

        if (sourceBitmap.Width != snapshotBounds.Width || sourceBitmap.Height != snapshotBounds.Height)
        {
            throw new ArgumentException("스냅샷 이미지 크기와 스냅샷 좌표 범위가 일치하지 않습니다.", nameof(snapshotBounds));
        }

        using var croppedBitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(croppedBitmap))
        {
            graphics.DrawImage(
                sourceBitmap,
                new Rectangle(0, 0, rect.Width, rect.Height),
                new Rectangle(cropX, cropY, rect.Width, rect.Height),
                GraphicsUnit.Pixel);
        }

        using var outputStream = new MemoryStream();
        croppedBitmap.Save(outputStream, ImageFormat.Png);
        return outputStream.ToArray();
    }

    public ScreenRect GetVirtualScreenBounds()
    {
        return new ScreenRect(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            GetSystemMetrics(SmCxVirtualScreen),
            GetSystemMetrics(SmCyVirtualScreen));
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
