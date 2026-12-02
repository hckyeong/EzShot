using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed partial class VideoLibraryStore
{
    private readonly string _root;
    private readonly string _managed;
    private readonly string _index;
    private readonly string _configurationPath;
    private readonly NativeLibraryRoots _storage;
    private string _recordingDirectory;
    private Guid _libraryId;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly NativeLibraryCatalog _catalog;
    private IReadOnlyList<VideoAsset> _assets = Array.AsReadOnly(Array.Empty<VideoAsset>());
    private bool _loaded;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public IReadOnlyList<VideoAsset> Assets => Volatile.Read(ref _assets);
    // Rust 목록에서 확정된 삭제 식별자를 독립 결과로 읽습니다.
    public IReadOnlySet<Guid> DeletedSourceIds => _catalog.Plan(NativeLibraryPlanKind.Deleted).Choices.Select(item => item.Id).ToHashSet();
    // 원본 삭제 여부와 별개로 편집에서 제거할 캡처·외부 영상 식별자를 반환합니다.
    public IReadOnlySet<Guid> RemovedTimelineSourceIds => _catalog.Plan(NativeLibraryPlanKind.TimelineRemoved).Choices.Select(item => item.Id).ToHashSet();
    public string CurrentRecordingDirectory => Volatile.Read(ref _recordingDirectory);

    // Rust에서 경로 중복을 제거하고 실제 관리 원본의 용량을 합산합니다.
    public long ManagedStorageBytes => _catalog.StorageBytes();

    // 보관소 경로와 목록·사용권·관리 루트를 소유할 Rust 상태를 준비합니다.
    public VideoLibraryStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _managed = Path.Combine(_root, "assets");
        _index = Path.Combine(_root, "library.json");
        _configurationPath = Path.Combine(_root, "library-storage.json");
        _recordingDirectory = _managed;
        _storage = new NativeLibraryRoots(_managed);
        _catalog = new NativeLibraryCatalog();
    }

    // 변경되지 않는 현재 원본 목록 스냅샷을 반환한다.
    public IReadOnlyList<VideoAsset> ListAssets() => Assets;

    // Rust가 결정한 외부 원본의 목록 제외 상태를 원본 파일 변경 없이 저장합니다.
    public async Task<bool> RemoveExternalFromLibraryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            var plan = _catalog.Plan(NativeLibraryPlanKind.RemoveExternal, id);
            if (plan.Target < 0) return false;
            await CommitAsync(ApplyPlan(plan), cancellationToken);
            return true;
        }
        finally { _writer.Release(); }
    }

    // Rust가 파일 누락과 제외 가능 여부를 검사한 결과만 원자 저장합니다.
    public async Task<bool> RemoveMissingFromLibraryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            var plan = _catalog.Plan(NativeLibraryPlanKind.RemoveMissing, id);
            if (plan.Target < 0) return false;
            await CommitAsync(ApplyPlan(plan), cancellationToken);
            return true;
        }
        finally { _writer.Release(); }
    }

    // Rust가 검증한 루트를 사용하고 목록 손상 시 원본 변경 없이 백업에서 복원합니다.
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _writer.WaitAsync(cancellationToken);
        try
        {
            if (_loaded) return;
            _storage.CreateDirectory(_root);
            await LoadStorageConfigurationAsync(cancellationToken);
            foreach (var root in _storage.GetPaths()) EnsureManagedRootOwnership(root, requireExists: false);
            VideoAsset[] assets;
            try { assets = await ReadIndexAsync(_index, cancellationToken); }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                if (!_storage.FileExists(_index + ".bak")) throw;
                assets = await ReadIndexAsync(_index + ".bak", cancellationToken);
                // 손상된 기본 파일을 교체하기 전에 유효한 백업으로 복구한다.
                _storage.RestoreBackup(_index + ".bak", _index);
            }
            Publish(assets);
            await RecoverManagedTransactionsAsync(cancellationToken);
            _loaded = true;
        }
        finally { _writer.Release(); }
    }

    // Rust가 계산한 전용 루트를 설정 저장 성공 후 등록하며 기존 원본은 이동하지 않습니다.
    public async Task ChangeRecordingDirectoryAsync(string selectedDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedDirectory);
        if (!Path.IsPathFullyQualified(selectedDirectory)) throw new ArgumentException("저장 폴더는 절대 경로여야 합니다.", nameof(selectedDirectory));
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            var selected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedDirectory));
            if (string.Equals(selected, _recordingDirectory, StringComparison.OrdinalIgnoreCase)) return;
            var target = _storage.ResolveTarget(selected);
            cancellationToken.ThrowIfCancellationRequested();
            _storage.ValidateTarget(target);
            var marker = Path.Combine(target, ".ezshot-owner.json");
            if (_storage.DirectoryExists(target))
            {
                if (_storage.FileExists(marker)) ValidateOwnerFile(marker, target);

            }
            _storage.CreateDirectory(target);
            var owner = new ManagedRootOwner(_libraryId, target);
            if (!_storage.FileExists(marker)) await WriteAtomicMetadataAsync(marker, owner, false, cancellationToken);
            ValidateOwnerFile(marker, target);
            // 루트 등록은 누적 기록으로 남겨 현재 위치 설정의 이전 백업만 있어도 관리 원본을 복구한다.
            var registry = Path.Combine(_root, "managed-roots");
            _storage.CreateDirectory(registry);
            var rootKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
            await WriteAtomicMetadataAsync(Path.Combine(registry, rootKey + ".json"), owner, false, cancellationToken);
            var roots = _storage.WithRoot(target);
            await WriteAtomicMetadataAsync(_configurationPath, new StorageConfiguration(_libraryId, target, roots), true, cancellationToken);
            _storage.Register(target);
            Volatile.Write(ref _recordingDirectory, target);
        }
        finally { _writer.Release(); }
    }

    // Rust가 복사본·저널 수명을 관리하고 목록 저장 성공 후에만 가져오기를 확정합니다.
    public async Task<VideoAsset> ImportRecordingAsync(VideoAsset descriptor, CancellationToken cancellationToken = default)
    {
        descriptor.Validate();
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            EnsureNewId(descriptor.Id);
            EnsureAvailable(descriptor);
            var managedRoot = _recordingDirectory;
            if (string.Equals(managedRoot, _managed, StringComparison.OrdinalIgnoreCase)) _storage.CreateDirectory(managedRoot);
            EnsureManagedRootOwnership(managedRoot, requireExists: true);
            var directory = Path.Combine(managedRoot, descriptor.Id.ToString("N"));
            var asset = descriptor with
            {
                Ownership = VideoAssetOwnership.Managed,
                VideoPath = Path.Combine(directory, "video" + Path.GetExtension(descriptor.VideoPath)),
                AudioPath = descriptor.AudioKind == VideoAudioKind.Sidecar ? Path.Combine(directory, "audio" + Path.GetExtension(descriptor.AudioPath)) : null
            };
            var journal = new ManagedJournal(asset, NativeLibraryValidation.Length(descriptor.VideoPath),
                descriptor.AudioPath is null ? null : NativeLibraryValidation.Length(descriptor.AudioPath), false);
            using var pending = await NativeLibraryFileTransaction.PrepareImportAsync(asset.VideoPath, asset.AudioPath,
                descriptor.VideoPath, descriptor.AudioPath, journal.VideoLength, journal.AudioLength,
                JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions),
                JsonSerializer.SerializeToUtf8Bytes(journal with { Ready = true }, JsonOptions), cancellationToken);
            await CommitAsync(Assets.Append(asset).ToArray(), cancellationToken);
            await pending.CommitAsync();
            return asset;
        }
        finally { _writer.Release(); }
    }

    // 외부 영상은 파일 복사 없이 메타데이터만 등록한다.
    public async Task<VideoAsset> AddExternalAsync(VideoAsset descriptor, CancellationToken cancellationToken = default)
    {
        descriptor.Validate();
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            EnsureNewId(descriptor.Id);
            EnsureAvailable(descriptor);
            var asset = descriptor with { Ownership = VideoAssetOwnership.External };
            await CommitAsync(Assets.Append(asset).ToArray(), cancellationToken);
            return asset;
        }
        finally { _writer.Release(); }
    }

    // 기존 호출은 프로젝트 참조와 활성 사용권 보호 규칙을 유지합니다.
    public Task<bool> DeleteAsync(Guid id, IReadOnlySet<Guid> referencedAssetIds, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(id, referencedAssetIds, false, cancellationToken);

    // 사용자 확인을 받은 캡처를 삭제하고 재시작·실행 취소에서 참조를 제거할 기록을 남깁니다.
    public Task<bool> DeleteCapturedSourceAsync(Guid id, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(id, new HashSet<Guid>(), true, cancellationToken);

    // Rust의 삭제 예약으로 새 사용권을 차단한 뒤 파일 작업과 목록 갱신을 확정합니다.
    private async Task<bool> DeleteCoreAsync(Guid id, IReadOnlySet<Guid> referencedAssetIds, bool retainDeletionRecord, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(referencedAssetIds);
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            var index = _catalog.ReserveDeletion(id, retainDeletionRecord, referencedAssetIds.Contains(id));
            if (index < 0) return false;
            var asset = Assets[index];
            try
            {
                if (asset.Ownership == VideoAssetOwnership.Managed)
                {
                    ValidateManagedPaths(asset);
                    if (_catalog.Query(NativeLibraryQueryKind.SharesOtherLive, id, asset.VideoPath, asset.AudioPath))
                        throw new InvalidOperationException("다른 영상 항목도 같은 파일을 사용하므로 삭제할 수 없습니다.");
                    if (retainDeletionRecord && !AssetPaths(asset).Any(_storage.FileExists))
                        await CommitAsync(ApplyPlan(_catalog.Plan(NativeLibraryPlanKind.Tombstone, id)), cancellationToken);
                    else await DeleteManagedAsync(asset, cancellationToken, retainDeletionRecord);
                }
                else await CommitAsync(ApplyPlan(_catalog.Plan(NativeLibraryPlanKind.Erase, id)), cancellationToken);
                return true;
            }
            finally { _catalog.ReleaseDeletion(id); }
        }
        finally { _writer.Release(); }
    }

    // 원본 사용권의 발급·삭제 충돌·중복 해제를 Rust 상태에 연결합니다.
    public IDisposable AcquireLease(Guid id) => _catalog.Acquire(id);

    // 영구 삭제 여부와 영상·연결 오디오의 실제 존재를 함께 판정합니다.
    public static bool IsAvailable(VideoAsset asset) => NativeLibraryValidation.IsAvailable(
        asset.VideoPath, asset.AudioPath, asset.AudioKind == VideoAudioKind.Sidecar, asset.SourceDeleted);

    // Rust의 삭제 준비를 목록 저장과 연결하고 실패하면 네이티브 소유자가 원본을 복원합니다.
    private async Task DeleteManagedAsync(VideoAsset asset, CancellationToken token, bool retainDeletionRecord = false)
    {
        var directory = Path.GetDirectoryName(asset.VideoPath)!;
        EnsureManagedRootOwnership(Path.GetDirectoryName(directory)!, requireExists: true);
        var journal = JsonSerializer.SerializeToUtf8Bytes(new ManagedJournal(asset, 0, null, true), JsonOptions);
        using var pending = await NativeLibraryFileTransaction.PrepareDeleteAsync(asset.VideoPath, asset.AudioPath, journal, token);
        await CommitAsync(ApplyPlan(_catalog.Plan(retainDeletionRecord ? NativeLibraryPlanKind.Tombstone : NativeLibraryPlanKind.Erase, asset.Id)), token);
        await pending.CommitAsync();
    }

    // Rust의 등록 루트·목록 복구 판단을 같은 네이티브 파일 트랜잭션에 연결합니다.
    private async Task RecoverManagedTransactionsAsync(CancellationToken token)
    {
        var roots = _storage.GetPaths();
        foreach (var root in roots) EnsureManagedRootOwnership(root, requireExists: false);
        foreach (var directory in roots.Where(_storage.DirectoryExists).SelectMany(root => _storage.GetDirectories(root, token)))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            EnsureNoReparsePoints(directory);
            var deletion = Path.Combine(directory, ".delete.json");
            var import = Path.Combine(directory, ".import.json");
            if (_storage.FileExists(deletion))
            {
                var journal = await ReadJournalAsync(deletion, id, token);
                if (_catalog.Query(NativeLibraryQueryKind.RestoreDeletion, id, journal.Asset.VideoPath, journal.Asset.AudioPath))
                {
                    NativeLibraryFileTransaction.Recover(journal.Asset.VideoPath, journal.Asset.AudioPath, NativeLibraryRecovery.RestoreDeletion);
                }
                else NativeLibraryFileTransaction.Recover(journal.Asset.VideoPath, journal.Asset.AudioPath, NativeLibraryRecovery.FinalizeDeletion);
            }
            if (!_storage.FileExists(import)) continue;
            var pending = await ReadJournalAsync(import, id, token);
            if (_catalog.Query(NativeLibraryQueryKind.Exists, id))
            {
                NativeLibraryFileTransaction.Recover(pending.Asset.VideoPath, pending.Asset.AudioPath, NativeLibraryRecovery.ForgetImport);
                continue;
            }
            if (pending.Ready && HasExpectedFiles(pending))
            {
                await CommitAsync(Assets.Append(pending.Asset).ToArray(), token);
                NativeLibraryFileTransaction.Recover(pending.Asset.VideoPath, pending.Asset.AudioPath, NativeLibraryRecovery.ForgetImport);
            }
            else if (!pending.Ready)
            {
                if (_catalog.Query(NativeLibraryQueryKind.SharesAny, pending.Asset.Id, pending.Asset.VideoPath, pending.Asset.AudioPath)) continue;
                // 등록 확정 전의 불완전한 앱 소유 복사본만 정리한다. 입력 원본은 저널에 저장하지 않는다.
                NativeLibraryFileTransaction.Recover(pending.Asset.VideoPath, pending.Asset.AudioPath, NativeLibraryRecovery.CleanupImport);
            }
            else throw new InvalidDataException("중단된 영상 가져오기의 복사본이 손상되었습니다. 보관 파일은 유지했습니다.");
        }
    }

    // Rust에서 읽은 복구 저널의 원본·폴더 식별자를 검증하여 임의 파일 조작을 차단합니다.
    private async Task<ManagedJournal> ReadJournalAsync(string path, Guid id, CancellationToken token)
    {
        EnsureNoReparsePoints(path);
        NativeLibraryValidation.Length(path, 65536, "영상 복구 기록의 크기가 올바르지 않습니다.");
        var journal = await NativeFileReader.ReadAsync(path,
            (stream, cancellation) => JsonSerializer.DeserializeAsync<ManagedJournal>(stream, JsonOptions, cancellation), token)
            ?? throw new InvalidDataException("영상 복구 기록이 올바르지 않습니다.");
        NativeLibraryValidation.ValidateJournal(journal.Asset?.VideoPath, path,
            journal.Asset?.Id ?? Guid.Empty, id, journal.Asset is null ? -1 : (int)journal.Asset.Ownership);
        journal.Asset!.Validate();
        ValidateManagedPaths(journal.Asset);
        return journal;
    }

    // 복사 완료 기록과 실제 파일 길이 비교는 Rust에서 수행합니다.
    private static bool HasExpectedFiles(ManagedJournal journal) => NativeLibraryFileTransaction.HasExpectedFiles(
        journal.Asset.VideoPath, journal.Asset.AudioPath, journal.VideoLength, journal.AudioLength);

    // 한 원본 항목이 소유하는 영상과 선택적 오디오 경로를 열거한다.
    private static IEnumerable<string> AssetPaths(VideoAsset asset) => new[] { asset.VideoPath, asset.AudioPath }.OfType<string>();

    // 삭제 대기 파일은 같은 원본 전용 폴더 안의 고정 이름으로 이동한다.
    private static string DeletionPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, ".delete-" + Path.GetFileName(path));

    private sealed record ManagedJournal(VideoAsset Asset, long VideoLength, long? AudioLength, bool Ready);

    // 설정·누적 기록을 DTO로 읽고 루트 유효성·중복·현재 위치 확인은 Rust에 맡깁니다.
    private async Task LoadStorageConfigurationAsync(CancellationToken token)
    {
        StorageConfiguration configuration;
        if (!_storage.FileExists(_configurationPath) && !_storage.FileExists(_configurationPath + ".bak"))
        {
            configuration = new StorageConfiguration(Guid.NewGuid(), _managed, [_managed]);
            await WriteAtomicMetadataAsync(_configurationPath, configuration, true, token);
        }
        else
        {
            try
            {
                configuration = await ReadStorageConfigurationAsync(_storage.FileExists(_configurationPath) ? _configurationPath : _configurationPath + ".bak", token);
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                if (!_storage.FileExists(_configurationPath + ".bak")) throw;
                configuration = await ReadStorageConfigurationAsync(_configurationPath + ".bak", token);
                _storage.RestoreBackup(_configurationPath + ".bak", _configurationPath);
            }
        }
        _libraryId = configuration.LibraryId;
        _storage.Reset(_libraryId);
        foreach (var root in configuration.ManagedDirectories)
        {
            _storage.Register(root);
        }
        var registry = Path.Combine(_root, "managed-roots");
        if (_storage.DirectoryExists(registry))
        {
            EnsureNoReparsePoints(registry);
            foreach (var record in _storage.GetRegistryFiles(registry, token))
            {
                token.ThrowIfCancellationRequested();
                EnsureNoReparsePoints(record);
                var owner = ReadOwnerFile(record);
                _storage.ValidateRegistryOwner(owner.LibraryId, owner.RootDirectory);
                _storage.Register(owner.RootDirectory);
            }
        }
        _storage.ValidateCurrent(configuration.CurrentRecordingDirectory);
        Volatile.Write(ref _recordingDirectory, configuration.CurrentRecordingDirectory);
    }

    // Rust 읽기 스트림에서 저장 위치 설정을 복원하고 기존 필수 필드를 검사합니다.
    private static async Task<StorageConfiguration> ReadStorageConfigurationAsync(string path, CancellationToken token)
    {
        EnsureNoReparsePoints(path);
        NativeLibraryValidation.Length(path, 1024 * 1024, "저장 위치 설정 파일이 너무 큽니다.");
        var value = await NativeFileReader.ReadAsync(path,
            (stream, cancellation) => JsonSerializer.DeserializeAsync<StorageConfiguration>(stream, JsonOptions, cancellation), token)
            ?? throw new InvalidDataException("저장 위치 설정이 올바르지 않습니다.");
        NativeLibraryValidation.ValidateConfiguration(value.LibraryId, value.CurrentRecordingDirectory, value.ManagedDirectories);
        return value;
    }

    // Rust가 경로·연결 지점·존재를 검사한 뒤 필요한 외부 루트의 소유 표시를 읽습니다.
    private void EnsureManagedRootOwnership(string root, bool requireExists)
    {
        if (_storage.RequiresOwner(root, requireExists))
            ValidateOwnerFile(Path.Combine(root, ".ezshot-owner.json"), root);
    }

    // 소유 표시를 읽고 카탈로그·정확한 루트 일치 여부는 Rust에서 검사합니다.
    private void ValidateOwnerFile(string path, string root)
    {
        EnsureNoReparsePoints(path);
        if (!_storage.FileExists(path)) throw new InvalidDataException("영상 저장 폴더의 앱 소유 표시가 없습니다. 파일은 변경하지 않았습니다.");
        var owner = ReadOwnerFile(path);
        _storage.ValidateOwner(owner.LibraryId, owner.RootDirectory, root);
    }

    // Rust 읽기 핸들의 길이를 확인하고 기존 BOM 처리와 소유 JSON 형식을 유지합니다.
    private static ManagedRootOwner ReadOwnerFile(string path)
    {
        NativeLibraryValidation.Length(path, 65536, "저장 폴더 소유 정보가 너무 큽니다.");
        var owner = NativeFileReader.Read(path, stream =>
        {
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<ManagedRootOwner>(reader.ReadToEnd(), JsonOptions);
        })
            ?? throw new InvalidDataException("저장 폴더 소유 정보가 올바르지 않습니다.");
        NativeLibraryValidation.ValidateOwner(owner.LibraryId, owner.RootDirectory);
        return owner;
    }

    // 설정·소유 기록의 JSON 형식을 유지하고 Rust의 동기화·교체로 확정합니다.
    private async Task WriteAtomicMetadataAsync<T>(string path, T value, bool backup, CancellationToken token)
    {
        using var pending = await EzShot.NativeBridge.NativeAtomicFile.PrepareAsync(path,
            (stream, cancellation) => JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellation), token: token);
        await pending.CommitAsync(_storage.FileExists(path)
            ? (backup ? EzShot.NativeBridge.NativeFileCommitMode.ReplaceWithBackup : EzShot.NativeBridge.NativeFileCommitMode.Replace)
            : EzShot.NativeBridge.NativeFileCommitMode.MoveNew, token);
    }

    private sealed record StorageConfiguration(Guid LibraryId, string CurrentRecordingDirectory, string[] ManagedDirectories);
    private sealed record ManagedRootOwner(Guid LibraryId, string RootDirectory);

    // Rust 읽기 스트림의 목록을 기존 규칙으로 검증하고 누락된 주 파일은 백업에서 복구합니다.
    private async Task<VideoAsset[]> ReadIndexAsync(string path, CancellationToken token)
    {
        if (!_storage.FileExists(path))
        {
            if (path == _index && _storage.FileExists(path + ".bak")) return await ReadIndexAsync(path + ".bak", token);
            return Array.Empty<VideoAsset>();
        }
        var assets = await EzShot.NativeBridge.NativeFileReader.ReadAsync(path,
            (stream, cancellation) => JsonSerializer.DeserializeAsync<VideoAsset[]>(stream, JsonOptions, cancellation), token)
            ?? throw new InvalidDataException("원본 목록이 비어 있습니다.");
        foreach (var asset in assets)
        {
            if (asset is null) throw new InvalidDataException("원본 목록에 잘못된 항목이 있습니다.");
            asset.Validate();
            if (asset.Ownership == VideoAssetOwnership.Managed) ValidateManagedPaths(asset);
        }
        using var validated = PrepareAssets(assets);
        return assets;
    }

    // 목록 메모리와 색인을 먼저 준비하고 디스크 저장 성공 뒤에만 두 공개 스냅샷을 교체합니다.
    private async Task CommitAsync(VideoAsset[] assets, CancellationToken token)
    {
        var snapshot = Array.AsReadOnly(assets);
        using var prepared = PrepareAssets(snapshot);
        await WriteAtomicMetadataAsync(_index, assets, backup: true, token);
        _catalog.Publish(prepared);
        Volatile.Write(ref _assets, snapshot);
    }

    // 원본 식별자 중복 검사는 Rust 목록 색인에서 수행합니다.
    private void EnsureNewId(Guid id) => _catalog.Query(NativeLibraryQueryKind.EnsureNew, id);

    // 등록 전 영상과 별도 오디오가 실제로 존재하고 비어 있지 않은지 확인한다.
    private static void EnsureAvailable(VideoAsset asset) => NativeLibraryValidation.EnsureAvailable(
        asset.VideoPath, asset.AudioPath, asset.AudioKind == VideoAudioKind.Sidecar, asset.SourceDeleted);

    // 등록 루트·식별자·파일 이름·연결 경로의 검증은 Rust가 수행합니다.
    private void ValidateManagedPaths(VideoAsset asset) => _storage.ValidateAsset(asset.Id, asset.VideoPath, asset.AudioPath);

    // Rust에서 같은 연결 지점 차단 규칙을 파일과 모든 부모 폴더에 적용합니다.
    private static void EnsureNoReparsePoints(string path) => NativeLibraryFileTransaction.EnsureNoReparsePoints(path);

    // 관리 DTO의 정책 필드와 경로만 Rust 준비 목록으로 변환합니다.
    private NativeLibraryCatalog.PreparedSnapshot PrepareAssets(IReadOnlyList<VideoAsset> assets) =>
        _catalog.Prepare(assets.Select(asset => new NativeLibraryItem(asset.Id, (int)asset.Ownership,
            asset.RemovedFromLibrary, asset.SourceDeleted, (int)asset.AudioKind, asset.VideoPath, asset.AudioPath)).ToArray());

    // 저장된 목록을 읽기 전용 DTO와 Rust 목록 상태에 함께 공개합니다.
    private void Publish(VideoAsset[] assets)
    {
        var snapshot = Array.AsReadOnly(assets);
        using var prepared = PrepareAssets(snapshot);
        _catalog.Publish(prepared);
        Volatile.Write(ref _assets, snapshot);
    }

    // Rust의 인덱스·상태 변경 계획을 기존 JSON DTO로만 변환합니다.
    private VideoAsset[] ApplyPlan(NativeLibraryPlan plan)
    {
        var source = Assets;
        return plan.Choices.Select(choice =>
        {
            var asset = source[choice.Index];
            var removed = (choice.Flags & 1) != 0;
            var deleted = (choice.Flags & 2) != 0;
            return asset.RemovedFromLibrary == removed && asset.SourceDeleted == deleted ? asset :
                asset with { RemovedFromLibrary = removed, SourceDeleted = deleted };
        }).ToArray();
    }
}
