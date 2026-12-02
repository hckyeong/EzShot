using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed partial class VideoLibraryStore
{
    // Rust에서 사용권·소유 루트를 검사한 뒤 이전 세션의 관리 원본과 목록만 정리합니다.
    public async Task ClearWindowsSessionAsync(CancellationToken cancellationToken = default)
    {
        EnsureNoReparsePoints(_index);
        EnsureNoReparsePoints(_index + ".bak");
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        var reserved = false;
        try
        {
            _catalog.ReserveAll();
            reserved = true;
            var retained = ApplyPlan(_catalog.Plan(NativeLibraryPlanKind.LiveManaged));
            foreach (var asset in retained)
            {
                ValidateManagedPaths(asset);
                EnsureManagedRootOwnership(Path.GetDirectoryName(Path.GetDirectoryName(asset.VideoPath))!, requireExists: true);
            }
            // 외부 파일은 등록만 해제하며, 앱 소유 경로와 같은 외부 참조도 먼저 제거한다.
            await CommitAsync(retained, cancellationToken);
            foreach (var asset in Assets.ToArray())
            {
                if (_catalog.Query(NativeLibraryQueryKind.SharesOther, asset.Id, asset.VideoPath, asset.AudioPath))
                    throw new InvalidDataException("관리 원본의 파일 경로가 중복되어 정리할 수 없습니다.");
                await DeleteManagedAsync(asset, cancellationToken);
                if (AssetPaths(asset).Any(path => _storage.FileExists(DeletionPath(path))))
                    throw new IOException("이전 녹화 파일이 사용 중입니다. 사용을 마친 뒤 EzShot을 다시 실행해 주세요.");
            }
            foreach (var root in _storage.GetPaths().Where(_storage.DirectoryExists))
            {
                foreach (var directory in _storage.GetDirectories(root, cancellationToken))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                    EnsureNoReparsePoints(directory);
                    if (_storage.FileExists(Path.Combine(directory, ".delete.json")) || _storage.FileExists(Path.Combine(directory, ".import.json")))
                        throw new IOException("이전 녹화 정리가 끝나지 않았습니다. EzShot을 다시 실행해 주세요.");
                }
            }
            // 기본 목록과 복구용 백업을 모두 비워 이전 항목이 복원되지 않게 한다.
            await CommitAsync([], cancellationToken);
            await CommitAsync([], cancellationToken);
        }
        finally
        {
            if (reserved) _catalog.ReleaseAll();
            _writer.Release();
        }
    }
}
