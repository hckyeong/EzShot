using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed partial class VideoLibraryStore
{
    // 창과 녹화가 시작되기 전에 이전 Windows 세션의 목록과 소유가 확인된 녹화 파일만 정리한다.
    public async Task ClearWindowsSessionAsync(CancellationToken cancellationToken = default)
    {
        EnsureNoReparsePoints(_index);
        EnsureNoReparsePoints(_index + ".bak");
        await LoadAsync(cancellationToken).ConfigureAwait(false);
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        Guid[] reserved = [];
        try
        {
            lock (_leaseLock)
            {
                if (_leases.Count != 0) throw new InvalidOperationException("사용 중인 영상 보관소는 초기화할 수 없습니다.");
                reserved = Assets.Select(asset => asset.Id).ToArray();
                foreach (var id in reserved) _leases[id] = -1;
            }
            foreach (var asset in Assets.Where(asset => asset.Ownership == VideoAssetOwnership.Managed))
            {
                ValidateManagedPaths(asset);
                EnsureManagedRootOwnership(Path.GetDirectoryName(Path.GetDirectoryName(asset.VideoPath))!, requireExists: true);
            }
            // 외부 파일은 등록만 해제하며, 앱 소유 경로와 같은 외부 참조도 먼저 제거한다.
            await CommitAsync(Assets.Where(asset => asset.Ownership == VideoAssetOwnership.Managed).ToArray(), cancellationToken);
            foreach (var asset in Assets.ToArray())
            {
                if (Assets.Any(other => other.Id != asset.Id && SharesPaths(asset, other)))
                    throw new InvalidDataException("관리 원본의 파일 경로가 중복되어 정리할 수 없습니다.");
                await DeleteManagedAsync(asset, cancellationToken);
                if (AssetPaths(asset).Any(path => File.Exists(DeletionPath(path))))
                    throw new IOException("이전 녹화 파일이 사용 중입니다. 사용을 마친 뒤 EzShot을 다시 실행해 주세요.");
            }
            foreach (var root in _managedRoots.Where(Directory.Exists))
            {
                foreach (var directory in Directory.EnumerateDirectories(root))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                    EnsureNoReparsePoints(directory);
                    if (File.Exists(Path.Combine(directory, ".delete.json")) || File.Exists(Path.Combine(directory, ".import.json")))
                        throw new IOException("이전 녹화 정리가 끝나지 않았습니다. EzShot을 다시 실행해 주세요.");
                }
            }
            // 기본 목록과 복구용 백업을 모두 비워 이전 항목이 복원되지 않게 한다.
            await CommitAsync([], cancellationToken);
            await CommitAsync([], cancellationToken);
        }
        finally
        {
            lock (_leaseLock) foreach (var id in reserved) _leases.Remove(id);
            _writer.Release();
        }
    }
}
