// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
// WindowsCursorBitmapRenderer의 Windows 표준 커서 로딩·DIB 렌더링 방식을 이식했습니다.
using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static class ShareXStickerRenderer
{
    /// <summary>한글 선택 이름 또는 유니코드 이모지를 컬러 시스템 글꼴로 렌더링합니다.</summary>
    public static SKBitmap CreateEmojiBitmap(string emoji, int size)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        if (size is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(size));
        string text = emoji switch { "미소" => "🙂", "확인" => "✅", "주의" => "⚠️", "별" => "⭐", _ => emoji };
        using var typeface = SKTypeface.FromFamilyName("Segoe UI Emoji");
        using var font = new SKFont(typeface, size * 0.75f) { Edging = SKFontEdging.Antialias };
        using var shaper = new SKShaper(typeface);
        var bitmap = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            float baseline = (size - font.Metrics.Descent - font.Metrics.Ascent) / 2;
            canvas.DrawShapedText(shaper, text, size / 2f, baseline, SKTextAlign.Center, font, paint);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    /// <summary>Windows 표준 커서를 화면을 조작하지 않고 투명 스티커 비트맵으로 만듭니다.</summary>
    public static SKBitmap CreateCursorBitmap(string cursor, int size)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows 커서 렌더링은 Windows에서만 지원됩니다.");
        if (size is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(size));
        int id = cursor switch
        {
            "화살표" or "Arrow" or "Default" => 32512,
            "손 모양" or "Hand" => 32649,
            "텍스트 커서" or "IBeam" => 32513,
            _ => throw new ArgumentException("지원되지 않는 커서 종류입니다.", nameof(cursor))
        };
        IntPtr handle = LoadCursor(IntPtr.Zero, (IntPtr)id);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        byte[] black = DrawCursor(handle, size, 0);
        byte[] white = DrawCursor(handle, size, 255);
        var bitmap = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int i = 0; i < black.Length; i += 4)
        {
            // 흑백 배경 결과 차이로 단색 커서 마스크에도 올바른 투명도를 복원합니다.
            int difference = Math.Max(0, Math.Max(white[i] - black[i], Math.Max(white[i + 1] - black[i + 1], white[i + 2] - black[i + 2])));
            byte alpha = (byte)(255 - difference);
            black[i] = Math.Min(black[i], alpha);
            black[i + 1] = Math.Min(black[i + 1], alpha);
            black[i + 2] = Math.Min(black[i + 2], alpha);
            black[i + 3] = alpha;
        }
        Marshal.Copy(black, 0, bitmap.GetPixels(), black.Length);
        return bitmap;
    }

    /// <summary>지정한 배경색의 메모리 DIB에 커서를 그린 후 픽셀을 복사합니다.</summary>
    private static byte[] DrawCursor(IntPtr cursor, int size, byte background)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr dib = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        try
        {
            var info = new BitmapInfo { Header = new BitmapInfoHeader { Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = size, Height = -size, Planes = 1, BitCount = 32, SizeImage = checked((uint)(size * size * 4)) } };
            dib = CreateDIBSection(dc, ref info, 0, out var pixels, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || pixels == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            previous = SelectObject(dc, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var bytes = new byte[checked(size * size * 4)];
            Array.Fill(bytes, background);
            Marshal.Copy(bytes, 0, pixels, bytes.Length);
            if (!DrawIconEx(dc, 0, 0, cursor, size, size, 0, IntPtr.Zero, 3)) throw new Win32Exception(Marshal.GetLastWin32Error());
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public BitmapInfoHeader Header; public uint Colors; }

    // 공유 시스템 커서 핸들을 조회하며 소유권을 가져오지 않습니다.
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    // 커서를 지정한 메모리 장치 문맥에 그립니다.
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, int flags);
    // 화면과 독립된 메모리 장치 문맥을 만듭니다.
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    // 직접 픽셀에 접근할 수 있는 DIB를 만듭니다.
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    // 장치 문맥에서 선택한 GDI 객체를 교체합니다.
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    // 소유한 GDI 비트맵을 해제합니다.
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr item);
    // 소유한 메모리 장치 문맥을 해제합니다.
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr dc);
}
