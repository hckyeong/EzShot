using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed partial class VideoLibraryStore
{
    // Rust 등록 상태를 기준으로 외부 열기를 직렬화하고 후속 저장 실패 시 이전 목록으로 복원합니다.
    public async Task CommitExternalOpenAsync(VideoAsset asset, Func<CancellationToken, Task> saveProject, CancellationToken token = default)
    {
        asset.Validate();
        await LoadAsync(token).ConfigureAwait(false);
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NativeLibraryValidation.EnsureUnchanged(asset.VideoPath, asset.ImportedFileLength, asset.ImportedLastWriteUtc,
                "분석 이후 원본 파일이 변경되었습니다. 다시 시도해 주세요.");
            var previous = Assets.ToArray();
            var registered = _catalog.Query(NativeLibraryQueryKind.Registered, asset.Id);
            if (!registered)
            {
                EnsureNewId(asset.Id);
                await CommitAsync(previous.Append(asset with { Ownership = VideoAssetOwnership.External }).ToArray(), token).ConfigureAwait(false);
            }
            try { await saveProject(token).ConfigureAwait(false); }
            catch
            {
                if (!registered) await CommitAsync(previous, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally { _writer.Release(); }
    }
}
