using EzShot.NativeBridge;
using SkiaSharp;

namespace EzShot.DesktopHost;

internal static class ImageFiles
{
    internal const int MaximumInputBytes = 256 * 1024 * 1024;
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico"];

    // 파일 선택기와 클립보드가 같은 정지 이미지 확장자를 사용합니다.
    internal static bool IsImagePath(string path) => ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // 크기 제한과 코덱 검증을 거쳐 원본 방향을 반영한 투명 PNG를 만듭니다.
    internal static byte[] Read(string path, CancellationToken token, int byteLimit = MaximumInputBytes)
    {
        if (!Path.IsPathFullyQualified(path) || !IsImagePath(path)) throw new ArgumentException("지원되는 이미지 파일을 선택하세요.");
        return NativeFileReader.Read(path, stream =>
        {
            if (stream.Length < 1 || stream.Length > byteLimit) throw new InvalidDataException("이미지 파일은 비어 있지 않고 합계 256MiB 이하여야 합니다.");
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            return bytes;
        }, token);
    }

    // 디코딩 전에 크기·프레임 수를 확인하고 EXIF 방향을 원본 픽셀 좌표에 적용합니다.
    internal static byte[] Normalize(byte[] bytes, bool allowFirstFrame = false)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("이미지를 해석할 수 없습니다.");
        ValidateSize(codec.Info.Width, codec.Info.Height);
        if (!allowFirstFrame && codec.FrameCount > 1) throw new InvalidDataException("여러 프레임이 있는 사진은 지원하지 않습니다. 정지 이미지로 저장해 주세요.");
        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul, srgb);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("이미지를 표시할 메모리를 할당할 수 없습니다.");
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("사진 디코딩을 완료할 수 없습니다.");
        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return Encode(bitmap, SKEncodedImageFormat.Png);

        var orientation = (int)codec.EncodedOrigin;
        var width = bitmap.Width;
        var height = bitmap.Height;
        using var output = new SKBitmap(orientation < 5 ? width : height, orientation < 5 ? height : width, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (output.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("사진 방향을 바꿀 메모리를 할당할 수 없습니다.");
        using var canvas = new SKCanvas(output);
        var transform = orientation switch
        {
            2 => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
            3 => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
            4 => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
            5 => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            6 => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
            7 => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
            8 => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        canvas.SetMatrix(transform);
        canvas.DrawBitmap(bitmap, 0, 0);
        canvas.Flush();
        return Encode(output, SKEncodedImageFormat.Png);
    }

    // 이미지 헤더의 원본 치수를 읽고 과도한 캔버스 할당을 차단합니다.
    internal static SKSizeI Size(byte[] bytes)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("이미지를 해석할 수 없습니다.");
        ValidateSize(codec.Info.Width, codec.Info.Height);
        return new(codec.Info.Width, codec.Info.Height);
    }

    // 엔진에서 허용하는 최대 한 변과 전체 픽셀 수를 확인합니다.
    internal static void ValidateSize(int width, int height)
    {
        if (width is < 1 or > 32768 || height is < 1 or > 32768 || (long)width * height > 64_000_000)
            throw new ArgumentOutOfRangeException(nameof(width), "이미지는 한 변 32768px, 전체 6400만 픽셀 이하여야 합니다.");
    }

    // 원본 픽셀을 투명 PNG 또는 사용자가 선택한 출력 형식으로 인코딩합니다.
    internal static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality = 100)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality) ?? throw new InvalidOperationException("이미지를 인코딩할 수 없습니다.");
        return data.ToArray();
    }

    // 선택 대상의 형식을 확인하고 쓰기가 성공한 경우에만 같은 폴더에서 원자 교체합니다.
    internal static async Task SaveAsync(string path, byte[] png, CancellationToken token, bool overwrite = true)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("이미지 저장 위치가 올바르지 않습니다.");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var bytes = png;
        if (extension is ".jpg" or ".jpeg" or ".webp")
        {
            using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("저장할 이미지를 해석할 수 없습니다.");
            bytes = Encode(bitmap, extension == ".webp" ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg, 95);
        }
        else if (extension != ".png") throw new NotSupportedException("저장 형식은 PNG, JPEG, WebP입니다.");
        using var target = await NativeAtomicFile.PrepareAsync(path, (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(), token: token);
        await target.CommitAsync(overwrite ? NativeFileCommitMode.MoveOverwrite : NativeFileCommitMode.MoveNew, token);
    }
}
