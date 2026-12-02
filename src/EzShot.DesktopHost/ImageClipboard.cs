using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace EzShot.DesktopHost;

internal static class ImageClipboard
{
    private const uint Dib = 8, DibV5 = 17, FileDrop = 15;
    private const uint Moveable = 2;
    private const int FileDropHeader = 20;
    private const int BitmapFileHeader = 14;

    // 클립보드를 잠근 동안 이미지 바이트 또는 탐색기 파일 경로만 독립 복사합니다.
    internal static IReadOnlyList<byte[]> ReadImages(CancellationToken token)
    {
        string[] paths;
        byte[]? image = null;
        using (new ClipboardScope(0, token))
        {
            paths = ReadPaths();
            if (paths.Length == 0)
            {
                var png = RegisteredPng();
                image = ReadBlock(png);
                if (image is null && (ReadBlock(DibV5) ?? ReadBlock(Dib)) is { } dib) image = AsBitmapFile(dib);
            }
        }

        if (image is not null) return [ImageFiles.Normalize(image, allowFirstFrame: true)];
        var images = new List<byte[]>(paths.Length);
        int remaining = ImageFiles.MaximumInputBytes;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var bytes = ImageFiles.Read(path, token, remaining);
            remaining -= bytes.Length;
            images.Add(ImageFiles.Normalize(bytes, allowFirstFrame: true));
        }
        return images;
    }

    // PNG와 알파가 있는 표준 DIB 모두 게시해 다른 앱과의 호환성을 유지합니다.
    internal static void WriteImage(byte[] png, CancellationToken token)
    {
        using var stream = new SKMemoryStream(png);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("복사할 이미지를 해석할 수 없습니다.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        ImageFiles.ValidateSize(info.Width, info.Height);
        using var pixels = new SKBitmap(info);
        if (pixels.GetPixels() == 0) throw new OutOfMemoryException("복사할 픽셀을 할당할 수 없습니다.");
        if (codec.GetPixels(info, pixels.GetPixels()) != SKCodecResult.Success) throw new InvalidDataException("복사할 픽셀을 읽을 수 없습니다.");

        const int size = 124;
        var dib = new byte[checked(size + info.Width * info.Height * 4)];
        Header(dib, 0, size); Header(dib, 4, info.Width); Header(dib, 8, -info.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        Header(dib, 16, 3); Header(dib, 20, dib.Length - size);
        Header(dib, 40, 0x00ff0000); Header(dib, 44, 0x0000ff00);
        Header(dib, 48, 0x000000ff); Header(dib, 52, unchecked((int)0xff000000));
        Header(dib, 56, 0x73524742); Header(dib, 108, 4);
        int stride = checked(info.Width * 4);
        for (int row = 0; row < info.Height; row++)
        {
            token.ThrowIfCancellationRequested();
            pixels.GetPixelSpan().Slice(row * pixels.RowBytes, stride).CopyTo(dib.AsSpan(size + row * stride, stride));
        }
        using var owner = new ClipboardOwner();
        using var clipboard = new ClipboardScope(owner.Handle, token);
        using var first = new GlobalBlock(png);
        using var second = new GlobalBlock(dib);
        if (!EmptyClipboard()) throw Error("클립보드를 비울 수 없습니다.");
        first.Publish(RegisteredPng());
        second.Publish(DibV5);
    }

    // 여러 캡처 파일을 탐색기에서 붙여넣을 수 있는 유니코드 파일 목록으로 게시합니다.
    internal static void WriteFiles(IReadOnlyList<string> paths, CancellationToken token)
    {
        if (paths.Count == 0) return;
        var data = FileDropBytes(paths);
        using var owner = new ClipboardOwner();
        using var clipboard = new ClipboardScope(owner.Handle, token);
        using var block = new GlobalBlock(data);
        if (!EmptyClipboard()) throw Error("클립보드를 비울 수 없습니다.");
        block.Publish(FileDrop);
    }

    // 클립보드와 OLE가 같은 UTF-16 파일 드롭 구조를 사용합니다.
    internal static byte[] FileDropBytes(IReadOnlyList<string> paths)
    {
        byte[] names = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
        var data = new byte[checked(FileDropHeader + names.Length)];
        Header(data, 0, FileDropHeader);
        Header(data, 16, 1);
        names.CopyTo(data, FileDropHeader);
        return data;
    }

    // 등록된 PNG 형식 이름을 시스템에서 한 번 확인합니다.
    private static uint RegisteredPng() => RegisterClipboardFormat("PNG") is var format && format != 0
        ? format : throw Error("PNG 클립보드 형식을 등록할 수 없습니다.");

    // 열린 클립보드에서 지원되는 로컬 파일 경로만 복사합니다.
    private static string[] ReadPaths()
    {
        nint handle = GetClipboardData(FileDrop);
        if (handle == 0) return [];
        var count = DragQueryFile(handle, uint.MaxValue, null, 0);
        if (count > 1024) throw new InvalidDataException("클립보드 이미지 파일은 한 번에 최대 1024개입니다.");
        var paths = new List<string>((int)count);
        for (uint index = 0; index < count; index++)
        {
            var length = DragQueryFile(handle, index, null, 0);
            if (length is 0 or > 32767) continue;
            var buffer = new StringBuilder((int)length + 1);
            if (DragQueryFile(handle, index, buffer, length + 1) != length) continue;
            var path = buffer.ToString();
            if (Path.IsPathFullyQualified(path) && ImageFiles.IsImagePath(path)) paths.Add(path);
        }
        return paths.ToArray();
    }

    // 공유 블록의 크기를 확인하고 잠금 범위 안에서만 운영체제 픽셀을 읽습니다.
    private static byte[]? ReadBlock(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == 0) return null;
        var length = GlobalSize(handle);
        if (length is 0 or > ImageFiles.MaximumInputBytes) throw new InvalidDataException("클립보드 이미지 크기가 올바르지 않습니다.");
        var pointer = GlobalLock(handle);
        if (pointer == 0) throw Error("클립보드 이미지를 읽을 수 없습니다.");
        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { _ = GlobalUnlock(handle); }
    }

    // Windows DIB 헤더에서 픽셀 위치를 검사해 Skia가 읽을 BMP 파일 헤더를 붙입니다.
    private static byte[] AsBitmapFile(byte[] dib)
    {
        if (dib.Length < 40) throw new InvalidDataException("클립보드 비트맵 헤더가 잘렸습니다.");
        var size = BinaryPrimitives.ReadInt32LittleEndian(dib);
        int width = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4));
        int height = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8));
        ImageFiles.ValidateSize(width, checked(Math.Abs(height)));
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        int compression = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16));
        uint colors = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
        if (size is not (40 or 52 or 56 or 108 or 124) || bits is not (1 or 4 or 8 or 16 or 24 or 32) || colors > 256)
            throw new InvalidDataException("지원하지 않는 클립보드 비트맵 형식입니다.");
        int palette = colors != 0 ? (int)colors : bits <= 8 ? 1 << bits : 0;
        int masks = size == 40 ? compression switch { 3 => 12, 6 => 16, _ => 0 } : 0;
        int offset = checked(size + masks + palette * 4);
        if (offset >= dib.Length) throw new InvalidDataException("클립보드 비트맵의 픽셀 데이터가 없습니다.");
        var result = new byte[checked(BitmapFileHeader + dib.Length)];
        result[0] = (byte)'B'; result[1] = (byte)'M';
        Header(result, 2, result.Length);
        Header(result, 10, BitmapFileHeader + offset);
        dib.CopyTo(result, BitmapFileHeader);
        return result;
    }

    // 운영체제가 요구하는 리틀엔디언 필드를 기록합니다.
    private static void Header(Span<byte> bytes, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes[offset..], value);

    // 시스템 오류를 유지하면서 사용자에게 클립보드 작업 이름을 전달합니다.
    private static Win32Exception Error(string message) => new(Marshal.GetLastWin32Error(), message);

    private sealed class ClipboardScope : IDisposable
    {
        // 짧은 클립보드 경합은 취소 가능한 제한 횟수 안에서 재시도합니다.
        public ClipboardScope(nint owner, CancellationToken token)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (OpenClipboard(owner)) return;
                if (attempt < 4) token.WaitHandle.WaitOne(15);
            }
            throw Error("클립보드를 열 수 없습니다.");
        }

        // OS 클립보드 잠금을 반환합니다.
        public void Dispose() => _ = CloseClipboard();
    }

    private sealed class ClipboardOwner : IDisposable
    {
        public nint Handle { get; }

        // 화면에 표시되지 않는 메시지 전용 윈도에 클립보드 소유권을 부여합니다.
        public ClipboardOwner()
        {
            Handle = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
            if (Handle == 0) throw Error("클립보드 소유권을 준비할 수 없습니다.");
        }

        // 클립보드가 데이터를 인수한 뒤 메시지 전용 윈도를 해제합니다.
        public void Dispose() => _ = DestroyWindow(Handle);
    }

    private sealed class GlobalBlock : IDisposable
    {
        private nint _memory;

        // OS가 인수할 이동 가능 메모리를 만들고 실패 시 즉시 회수합니다.
        public GlobalBlock(byte[] bytes)
        {
            _memory = GlobalAlloc(Moveable, (nuint)bytes.Length);
            if (_memory == 0) throw Error("클립보드 메모리를 준비할 수 없습니다.");
            try
            {
                var address = GlobalLock(_memory);
                if (address == 0) throw Error("클립보드 메모리를 잠글 수 없습니다.");
                try { Marshal.Copy(bytes, 0, address, bytes.Length); }
                finally { _ = GlobalUnlock(_memory); }
            }
            catch { Dispose(); throw; }
        }

        // 성공한 게시의 메모리 소유권을 운영체제에 넘깁니다.
        public void Publish(uint format)
        {
            if (SetClipboardData(format, _memory) == 0) throw Error("클립보드에 데이터를 게시할 수 없습니다.");
            _memory = 0;
        }

        // 게시되지 않은 메모리만 어댑터가 해제합니다.
        public void Dispose() { if (_memory != 0) { _ = GlobalFree(_memory); _memory = 0; } }
    }

    // Windows의 원래 클립보드·메모리·파일 드롭 API를 호출합니다.
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint style, string type, string text, uint windowStyle, int x, int y, int width, int height, nint parent, nint menu, nint module, nint argument);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalFree(nint memory);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint size);
}
