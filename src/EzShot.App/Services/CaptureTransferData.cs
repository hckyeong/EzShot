using EzShot.Core.History;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public static class CaptureTransferData
{
    // 탐색기와 파일 첨부 대상이 읽는 복사 전용 파일 묶음에 단일 이미지 형식도 함께 제공합니다.
    public static async Task PopulateAsync(DataPackage package, IReadOnlyList<ScreenshotHistoryItem> items, CaptureTransferFileStore store)
    {
        var paths = await Task.Run(() => store.PrepareAsync(items));
        if (paths.Length == 0) throw new InvalidOperationException("선택한 캡처가 없습니다.");
        var files = new List<StorageFile>();
        foreach (var path in paths) files.Add(await StorageFile.GetFileFromPathAsync(path));
        package.RequestedOperation = DataPackageOperation.Copy;
        package.SetStorageItems(files, readOnly: true);
        if (files.Count == 1) package.SetBitmap(RandomAccessStreamReference.CreateFromFile(files[0]));
    }

    // 준비가 끝난 파일 묶음만 클립보드에 확정하며 창을 닫은 뒤에도 붙여넣을 수 있게 합니다.
    public static async Task<bool> CopyAsync(ScreenshotHistoryItem[] items)
    {
        var package = new DataPackage();
        await PopulateAsync(package, items, AppServices.CaptureTransfers);
        Clipboard.SetContent(package);
        Clipboard.Flush();
        return true;
    }
}
