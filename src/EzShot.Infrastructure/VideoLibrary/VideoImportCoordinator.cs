using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed record VideoImportResult(IReadOnlyList<VideoAsset> Assets, IReadOnlyList<string> Failures);

public sealed class VideoImportCoordinator
{
    private readonly VideoLibraryStore _library;
    private readonly Func<string, Task<VideoAsset>> _probe;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // 파일 선택과 외부 드롭이 같은 검증·중복 판정을 사용하도록 구성한다.
    public VideoImportCoordinator(VideoLibraryStore library, Func<string, Task<VideoAsset>> probe) { _library = library; _probe = probe; }

    // MP4를 순서대로 검사하고 변하지 않은 원본만 재사용하며 부분 실패는 한 번에 반환한다.
    public async Task<VideoImportResult> ImportAsync(IEnumerable<string> paths, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _library.LoadAsync(token).ConfigureAwait(false);
            var assets = new List<VideoAsset>();
            var failures = new List<string>();
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var asset = await PrepareAsync(path, token).ConfigureAwait(false);
                    if (!_library.Assets.Any(item => item.Id == asset.Id))
                        await _library.AddExternalAsync(asset, token).ConfigureAwait(false);
                    assets.Add(asset);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
                { failures.Add($"{Path.GetFileName(path)}: {error.Message}"); }
            }
            return new(assets, failures);
        }
        finally { _gate.Release(); }
    }
    // 목록을 변경하지 않고 Rust에서 파일 형식·메타데이터·변경 여부를 검사합니다.
    public async Task<VideoAsset> PrepareAsync(string path, CancellationToken token = default)
    {
        await _library.LoadAsync(token).ConfigureAwait(false);
        var (length, modified) = NativeLibraryValidation.ReadImportFingerprint(path);
        var fullPath = Path.GetFullPath(path);
        var existing = _library.Assets.FirstOrDefault(a => !a.RemovedFromLibrary &&
            string.Equals(a.VideoPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
            a.ImportedFileLength == length && a.ImportedLastWriteUtc == modified && VideoLibraryStore.IsAvailable(a));
        if (existing is not null) return existing;
        var asset = await _probe(fullPath).WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        NativeLibraryValidation.EnsureUnchanged(fullPath, length, modified,
            "가져오는 동안 파일이 변경되었습니다. 다시 시도해 주세요.");
        asset = asset with { Ownership = VideoAssetOwnership.External, ImportedFileLength = length, ImportedLastWriteUtc = modified };
        asset.Validate();
        return asset;
    }

}
