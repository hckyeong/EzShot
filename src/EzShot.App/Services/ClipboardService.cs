using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public sealed class ClipboardService
{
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
