using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public sealed class ClipboardService
{
    // 시스템 클립보드의 현재 내용을 읽어 이미지 전송 경로로 전달합니다.
    public Task<byte[]?> ReadImageAsync() => ReadImageFromAsync(Clipboard.GetContent());

    // 복사된 이미지 또는 이미지 파일 묶음을 같은 붙여넣기 경로로 전달합니다.
    public Task<IReadOnlyList<byte[]>> ReadImagesAsync() => ReadImagesFromAsync(Clipboard.GetContent());

    // 단일 이미지 호출자는 기존 계약대로 첫 번째 이미지만 받습니다.
    private static async Task<byte[]?> ReadImageFromAsync(DataPackageView content)
    {
        var images = await ReadImagesFromAsync(content);
        return images.FirstOrDefault();
    }

    // 탐색기 파일 복사와 앱의 비트맵 복사를 읽되 중복 형식·폴더·비이미지 파일은 제외합니다.
    private static async Task<IReadOnlyList<byte[]>> ReadImagesFromAsync(DataPackageView content)
    {
        const ulong maximumBytes = 256UL * 1024 * 1024;
        var images = new List<byte[]>();
        ulong remaining = maximumBytes;
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            foreach (var file in (await content.GetStorageItemsAsync()).OfType<StorageFile>())
            {
                if (file.FileType.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".ico")) continue;
                using var fileStream = await file.OpenReadAsync();
                var bytes = await ReadImageStreamAsync(fileStream, remaining);
                images.Add(bytes);
                remaining -= (ulong)bytes.Length;
            }
            if (images.Count > 0) return images;
        }
        if (!content.Contains(StandardDataFormats.Bitmap)) return images;
        var reference = await content.GetBitmapAsync();
        using var stream = await reference.OpenReadAsync();
        images.Add(await ReadImageStreamAsync(stream, remaining));
        return images;
    }

    // 이미지 스트림을 합계 용량 제한 안에서 끝까지 읽고 잘린 데이터는 거부합니다.
    private static async Task<byte[]> ReadImageStreamAsync(IRandomAccessStreamWithContentType stream, ulong remaining)
    {
        if (stream.Size == 0 || stream.Size > remaining)
            throw new InvalidOperationException("붙여넣을 이미지 데이터는 비어 있지 않고 합계 256MiB 이하여야 합니다.");
        var bytes = new byte[checked((int)stream.Size)];
        using var reader = new DataReader(stream);
        for (int offset = 0; offset < bytes.Length;)
        {
            uint count = (uint)Math.Min(64 * 1024, bytes.Length - offset);
            if (await reader.LoadAsync(count) != count) throw new EndOfStreamException("클립보드 이미지 읽기가 중단되었습니다.");
            var chunk = new byte[count];
            reader.ReadBytes(chunk);
            System.Buffer.BlockCopy(chunk, 0, bytes, offset, (int)count);
            offset += (int)count;
        }
        return bytes;
    }

    // PNG를 표준 이미지 형식으로 복사해 다른 앱에서도 붙여넣을 수 있게 합니다.
    public async Task<bool> CopyPngAsync(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("클립보드에 복사할 이미지 데이터가 비어 있습니다.", nameof(pngBytes));
        }

        InMemoryRandomAccessStream? stream = null;

        try
        {
            stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter(stream);
            writer.WriteBytes(pngBytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
            stream.Seek(0);

            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush();

            return true;
        }
        catch
        {
            stream?.Dispose();
            return false;
        }
    }
}
