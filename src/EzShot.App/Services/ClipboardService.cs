using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public sealed class ClipboardService
{
    // 시스템 클립보드의 현재 내용을 읽어 이미지 전송 경로로 전달합니다.
    public Task<byte[]?> ReadImageAsync() => ReadImageFromAsync(Clipboard.GetContent());

    // 이미지 스트림을 크기 제한 안에서 읽고 텍스트 등 이미지가 아닌 전송 내용은 무시합니다.
    private static async Task<byte[]?> ReadImageFromAsync(DataPackageView content)
    {
        if (!content.Contains(StandardDataFormats.Bitmap)) return null;
        var reference = await content.GetBitmapAsync();
        using var stream = await reference.OpenReadAsync();
        const ulong maximumBytes = 256UL * 1024 * 1024;
        if (stream.Size == 0 || stream.Size > maximumBytes)
            throw new InvalidOperationException("붙여넣을 이미지 데이터는 256MiB 이하여야 합니다.");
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
