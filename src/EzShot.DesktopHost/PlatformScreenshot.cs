using System.ComponentModel;
using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using SkiaSharp;

namespace EzShot.App.Services;

// 스크롤 수집·합성은 기존 서비스를 사용하고 Windows 픽셀 읽기와 Skia PNG 변환만 연결합니다.
public sealed class ScreenshotCaptureService
{
    // 스크롤 엔진이 소유할 픽셀을 실제 화면의 BGRA 순서로 읽습니다.
    public ScrollCaptureFrame CaptureScrollRegionFrame(ScreenRect rectangle, CancellationToken token,
        ScrollCaptureDiagnosticSession? diagnostics = null)
    {
        token.ThrowIfCancellationRequested();
        ScrollCaptureLimits.ValidateFrameSize(rectangle.Width, rectangle.Height);
        return ReadFrame(rectangle, token);
    }

    // 일반 캡처 이미지를 화면 픽셀로부터 손실 없이 기록합니다.
    internal static byte[] CapturePng(ScreenRect rectangle, CancellationToken token) =>
        EncodeFramePng(ReadFrame(rectangle, token), token);

    // 같은 동결 픽셀을 모니터 배경과 확정 PNG로 변환합니다.
    internal static byte[] EncodeFramePng(ScrollCaptureFrame frame, CancellationToken token) => Encode(frame, HostMaximumPng, token);

    // 스크롤 엔진이 반환한 긴 화면에도 기존 출력 바이트 상한을 적용합니다.
    public byte[] EncodeScrollCaptureOutput(ScrollCaptureFrame frame, CancellationToken token) =>
        Encode(frame, ScrollCaptureLimits.MaximumEncodedOutputBytes, token);

    private const int HostMaximumPng = 128 * 1024 * 1024;
    private const int MaximumPixels = 64 * 1024 * 1024;
    private const uint CaptureRaster = 0x40CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int HorizontalResolution, VerticalResolution;
        public uint UsedColors, ImportantColors, Color;
    }

    // 화면 DC와 임시 DIB를 생성해 수명이 끝나기 전에 독립 픽셀로 복사합니다.
    internal static ScrollCaptureFrame ReadFrame(ScreenRect rectangle, CancellationToken token)
    {
        if (rectangle.Width is < 1 or > 16384 || rectangle.Height is < 1 or > 16384 ||
            (long)rectangle.Width * rectangle.Height > MaximumPixels)
            throw new ArgumentOutOfRangeException(nameof(rectangle), "캡처 영역이 너무 작거나 큽니다.");
        token.ThrowIfCancellationRequested();
        var screen = GetDC(0);
        if (screen == 0) throw GdiError();
        nint memory = 0, bitmap = 0, previous = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == 0) throw GdiError();
            var info = new BitmapInfo { Size = 40, Width = rectangle.Width, Height = -rectangle.Height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(screen, in info, 0, out var pixels, 0, 0);
            if (bitmap == 0 || pixels == 0) throw GdiError();
            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) throw GdiError();
            if (!BitBlt(memory, 0, 0, rectangle.Width, rectangle.Height, screen, rectangle.X, rectangle.Y, CaptureRaster) || !GdiFlush())
                throw GdiError();
            var bytes = new byte[checked(rectangle.Width * rectangle.Height * 4)];
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            token.ThrowIfCancellationRequested();
            return ScrollCaptureFrame.FromOwnedBgra32Pixels(rectangle.Width, rectangle.Height, bytes);
        }
        finally
        {
            if (previous != 0 && previous != -1) _ = SelectObject(memory, previous);
            if (bitmap != 0) _ = DeleteObject(bitmap);
            if (memory != 0) _ = DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    // 스크롤 및 단일 화면의 BGRA 픽셀을 불투명 PNG로 기록합니다.
    private static unsafe byte[] Encode(ScrollCaptureFrame frame, long maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        fixed (byte* pixels = frame.Bgra32Pixels.Span)
        {
            using var map = new SKPixmap(info, (nint)pixels, checked(frame.Width * 4));
            using var encoded = map.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidOperationException("캡처 PNG를 만들 수 없습니다.");
            if (encoded.Size > maximum) throw new InvalidDataException("캡처 PNG가 허용 크기를 초과했습니다.");
            token.ThrowIfCancellationRequested();
            return encoded.ToArray();
        }
    }

    // 운영체제의 화면 캡처 오류를 현재 마지막 오류와 함께 전달합니다.
    private static Exception GdiError() => new Win32Exception(Marshal.GetLastWin32Error(), "Windows 화면 픽셀을 읽을 수 없습니다.");

    // 물리 화면의 장치 컨텍스트를 빌립니다.
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetDC(nint window);
    // 빌린 화면 장치 컨텍스트를 반환합니다.
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint device);
    // 호환 메모리 장치를 한 개 생성합니다.
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint device);
    // 메모리 장치의 수명을 끝냅니다.
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint device);
    // 읽기 가능한 DIB 픽셀 핸들을 만듭니다.
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateDIBSection(nint device, in BitmapInfo bitmap, uint usage, out nint bits, nint section, uint offset);
    // 메모리 장치에 사용하거나 복원할 비트맵을 연결합니다.
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint device, nint image);
    // 임시 비트맵을 삭제합니다.
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint image);
    // 실제 화면 사각형을 메모리 픽셀로 복사합니다.
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    // 배치된 화면 복사가 끝난 뒤 픽셀을 읽도록 합니다.
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
}
