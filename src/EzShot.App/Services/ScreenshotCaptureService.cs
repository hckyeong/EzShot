using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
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

    // 기존 스크롤 PNG 촬영 API를 호환 경로로 유지합니다.
    public byte[] CaptureScrollRegionPng(
        ScreenRect rect,
        CancellationToken cancellationToken = default)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            throw new ArgumentException("캡처 영역의 너비와 높이는 0보다 커야 합니다.", nameof(rect));
        }

        ScrollCaptureLimits.ValidateFrameSize(rect.Width, rect.Height);
        cancellationToken.ThrowIfCancellationRequested();

        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var temporaryStream = CreateTemporaryPngStream();
        SavePngWithCancellation(bitmap, temporaryStream, cancellationToken);
        return ReadPngBytes(
            temporaryStream,
            ScrollCaptureLimits.MaximumSingleFrameEncodedBytes,
            "스크롤 캡처 단일 프레임 이미지가 메모리 안전 상한을 초과했습니다.",
            cancellationToken);
    }

    // 비교 표본은 PNG 왕복 변환 없이 선택 영역의 BGRA32를 직접 촬영합니다.
    public ScrollCaptureFrame CaptureScrollRegionFrame(ScreenRect rect, CancellationToken cancellationToken = default,
        ScrollCaptureDiagnosticSession? diagnostics = null)
    {
        ScrollCaptureLimits.ValidateRawWorkingSet(rect.Width, rect.Height, 4);
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        var started = Stopwatch.GetTimestamp();
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
        }
        diagnostics?.RecordMeasurement("화면 복사 시간", $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
        cancellationToken.ThrowIfCancellationRequested();
        return ReadScrollCaptureBitmap(bitmap, cancellationToken, diagnostics);
    }

    // 촬영 비트맵을 행 순서대로 읽으며 동일한 변환을 화면 없는 픽셀 검사에서도 사용합니다.
    internal static ScrollCaptureFrame ReadScrollCaptureBitmap(Bitmap bitmap, CancellationToken cancellationToken = default,
        ScrollCaptureDiagnosticSession? diagnostics = null)
    {
        ScrollCaptureLimits.ValidateRawWorkingSet(bitmap.Width, bitmap.Height, 4);
        cancellationToken.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        var stride = checked(bitmap.Width * ScrollCaptureFrame.BytesPerPixel);
        var pixels = new byte[checked(stride * bitmap.Height)];
        var bitmapData = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var row = 0; row < bitmap.Height; row++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.Copy(IntPtr.Add(bitmapData.Scan0, checked(row * bitmapData.Stride)), pixels, checked(row * stride), stride);
            }
        }
        finally { bitmap.UnlockBits(bitmapData); }
        diagnostics?.RecordMeasurement("원시 픽셀 준비 시간", $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
        cancellationToken.ThrowIfCancellationRequested();
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(bitmap.Width, bitmap.Height, pixels);
    }

    // 기존 단일 원시 프레임 API의 크기와 PNG 상한을 유지합니다.
    public byte[] EncodeScrollCaptureFrame(ScrollCaptureFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ScrollCaptureLimits.ValidateRawWorkingSet(frame.Width, frame.Height, 4);
        return EncodeScrollCapturePixels(frame, ScrollCaptureLimits.MaximumSingleFrameEncodedBytes, cancellationToken);
    }

    // 누적 결과에는 단일 화면 대신 최종 출력 크기와 PNG 상한을 적용합니다.
    public byte[] EncodeScrollCaptureOutput(ScrollCaptureFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ScrollCaptureLimits.ValidateOutputSize(frame.Width, frame.Height, 1);
        return EncodeScrollCapturePixels(frame, ScrollCaptureLimits.MaximumEncodedOutputBytes, cancellationToken);
    }

    // 원시 행을 비트맵 하나로 옮겨 취소 가능한 임시 파일에 PNG를 기록합니다.
    private static byte[] EncodeScrollCapturePixels(ScrollCaptureFrame frame, long maximumEncodedBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MemoryMarshal.TryGetArray(frame.Bgra32Pixels, out ArraySegment<byte> pixels))
            throw new InvalidOperationException("스크롤 프레임의 원시 픽셀 배열에 접근할 수 없습니다.");
        using var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
        var bitmapData = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var stride = checked(frame.Width * ScrollCaptureFrame.BytesPerPixel);
            for (var row = 0; row < frame.Height; row++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.Copy(pixels.Array!, checked(pixels.Offset + row * stride),
                    IntPtr.Add(bitmapData.Scan0, checked(row * bitmapData.Stride)), stride);
            }
        }
        finally { bitmap.UnlockBits(bitmapData); }
        using var stream = CreateTemporaryPngStream();
        SavePngWithCancellation(bitmap, stream, cancellationToken);
        return ReadPngBytes(stream, maximumEncodedBytes,
            "스크롤 캡처 PNG가 메모리 안전 상한을 초과했습니다.", cancellationToken);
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

    public ScrollCaptureFrame DecodeScrollCaptureFrame(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("스크롤 캡처 프레임은 비어 있을 수 없습니다.", nameof(pngBytes));
        }

        using var inputStream = new MemoryStream(pngBytes, writable: false);
        using var sourceImage = Image.FromStream(inputStream);
        using var bitmap = new Bitmap(sourceImage.Width, sourceImage.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.DrawImageUnscaled(sourceImage, 0, 0);
        }

        var pixels = new byte[checked(bitmap.Width * bitmap.Height * 4)];
        var bitmapData = bitmap.LockBits(
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            var sourceStride = Math.Abs(bitmapData.Stride);
            var destinationStride = checked(bitmap.Width * 4);
            var rowBuffer = new byte[sourceStride];

            for (var row = 0; row < bitmap.Height; row++)
            {
                var sourceRow = bitmapData.Stride >= 0
                    ? IntPtr.Add(bitmapData.Scan0, checked(row * bitmapData.Stride))
                    : IntPtr.Add(bitmapData.Scan0, checked((bitmap.Height - 1 - row) * sourceStride));

                Marshal.Copy(sourceRow, rowBuffer, 0, sourceStride);
                Buffer.BlockCopy(rowBuffer, 0, pixels, checked(row * destinationStride), destinationStride);
            }
        }
        finally
        {
            bitmap.UnlockBits(bitmapData);
        }

        return ScrollCaptureFrame.FromOwnedBgra32Pixels(bitmap.Width, bitmap.Height, pixels);
    }

    // 기존 단일 하단 높이 호출을 화면별 하단 합성 경로로 연결합니다.
    public byte[] StitchScrollCapturePngs(
        IReadOnlyList<byte[]> framePngs,
        IReadOnlyList<int> overlapHeights,
        int fixedFooterHeight = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(framePngs);
        return StitchScrollCapturePngs(framePngs, overlapHeights,
            Enumerable.Repeat(fixedFooterHeight, framePngs.Count).ToArray(), cancellationToken);
    }

    // 화면마다 다른 하단을 다음 본문으로 복원하고 마지막 화면의 하단을 한 번만 합성합니다.
    public byte[] StitchScrollCapturePngs(
        IReadOnlyList<byte[]> framePngs,
        IReadOnlyList<int> overlapHeights,
        IReadOnlyList<int> bottomReservations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(framePngs);
        ArgumentNullException.ThrowIfNull(overlapHeights);
        ArgumentNullException.ThrowIfNull(bottomReservations);
        cancellationToken.ThrowIfCancellationRequested();

        if (framePngs.Count == 0)
        {
            throw new ArgumentException("합성할 스크롤 캡처 프레임이 없습니다.", nameof(framePngs));
        }

        if (overlapHeights.Count != framePngs.Count - 1 || bottomReservations.Count != framePngs.Count)
        {
            throw new ArgumentException("프레임 수와 겹침 정보 수가 일치하지 않습니다.", nameof(overlapHeights));
        }

        int frameWidth;
        int frameHeight;
        using (var firstFrameStream = new MemoryStream(framePngs[0], writable: false))
        using (var firstSourceImage = Image.FromStream(firstFrameStream))
        {
            frameWidth = firstSourceImage.Width;
            frameHeight = firstSourceImage.Height;
        }
        var outputHeight = ScrollCaptureLimits.CalculateOutputHeight(
            frameWidth,
            frameHeight,
            overlapHeights);
        var segments = ScrollCaptureFixedRegionPolicy.CreateStitchSegments(frameHeight, overlapHeights, bottomReservations);

        using var temporaryStream = CreateTemporaryPngStream();

        using (var outputBitmap = new Bitmap(frameWidth, outputHeight, PixelFormat.Format32bppArgb))
        {
            using (var graphics = Graphics.FromImage(outputBitmap))
            {
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                var destinationY = 0;
                var segmentIndex = 0;

                for (var index = 0; index < framePngs.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var framePng = framePngs[index];
                    ArgumentNullException.ThrowIfNull(framePng);

                    using var inputStream = new MemoryStream(framePng, writable: false);
                    using var sourceImage = Image.FromStream(inputStream);
                    if (sourceImage.Width != frameWidth || sourceImage.Height != frameHeight)
                    {
                        throw new ArgumentException("스크롤 캡처 프레임 크기가 서로 다릅니다.", nameof(framePngs));
                    }

                    while (segmentIndex < segments.Count && segments[segmentIndex].FrameIndex == index)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var segment = segments[segmentIndex++];
                        graphics.DrawImage(
                            sourceImage,
                            new Rectangle(0, segment.DestinationY, frameWidth, segment.Height),
                            new Rectangle(0, segment.SourceY, frameWidth, segment.Height),
                            GraphicsUnit.Pixel);
                        destinationY = Math.Max(destinationY, checked(segment.DestinationY + segment.Height));
                    }
                }

                if (destinationY != outputHeight)
                {
                    throw new InvalidOperationException("스크롤 캡처 합성 높이가 계산 결과와 일치하지 않습니다.");
                }

            }

            cancellationToken.ThrowIfCancellationRequested();
            SavePngWithCancellation(outputBitmap, temporaryStream, cancellationToken);
        }

        return ReadPngBytes(
            temporaryStream,
            ScrollCaptureLimits.MaximumEncodedOutputBytes,
            "스크롤 캡처 결과 이미지가 메모리 안전 상한을 초과했습니다.",
            cancellationToken);
    }

    private static FileStream CreateTemporaryPngStream()
    {
        var temporaryPath = Path.Combine(
            Path.GetTempPath(),
            $"EzShot-scroll-capture-{Guid.NewGuid():N}.png");
        return new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    private static void SavePngWithCancellation(
        Image image,
        FileStream destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellationStream = new CancellationCheckingWriteStream(destination, cancellationToken);

        try
        {
            image.Save(cancellationStream, ImageFormat.Png);
            cancellationStream.Flush();
        }
        catch (ExternalException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("스크롤 캡처 PNG 인코딩이 취소되었습니다.", cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    // 스크롤 PNG를 상한 안에서 읽고 바이트 제한 초과는 자원 제한으로 구분합니다.
    private static byte[] ReadPngBytes(
        FileStream source,
        long maximumBytes,
        string limitMessage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > maximumBytes)
        {
            throw new ScrollCaptureOperationException("SC-LIMIT", limitMessage);
        }

        var outputBytes = new byte[checked((int)source.Length)];
        source.Position = 0;
        var offset = 0;

        while (offset < outputBytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(outputBytes, offset, Math.Min(64 * 1024, outputBytes.Length - offset));
            if (read == 0)
            {
                throw new EndOfStreamException("스크롤 캡처 PNG 임시 파일을 끝까지 읽지 못했습니다.");
            }

            offset += read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return outputBytes;
    }

    private sealed class CancellationCheckingWriteStream : Stream
    {
        private readonly Stream _inner;
        private readonly CancellationToken _cancellationToken;

        public CancellationCheckingWriteStream(Stream inner, CancellationToken cancellationToken)
        {
            _inner = inner;
            _cancellationToken = cancellationToken;
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => _inner.CanSeek;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            return _inner.Read(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            return _inner.Seek(offset, origin);
        }

        public override void SetLength(long value)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _inner.SetLength(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _inner.Write(buffer);
        }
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
