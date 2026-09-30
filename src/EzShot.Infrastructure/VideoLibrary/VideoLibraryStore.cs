using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.VideoLibrary;

public sealed partial class VideoLibraryStore
{
    private readonly string _root;
    private readonly string _managed;
    private readonly string _index;
    private readonly string _configurationPath;
    private readonly HashSet<string> _managedRoots = new(StringComparer.OrdinalIgnoreCase);
    private string _recordingDirectory;
    private Guid _libraryId;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly object _leaseLock = new();
    private readonly Dictionary<Guid, int> _leases = new();
    private IReadOnlyList<VideoAsset> _assets = Array.AsReadOnly(Array.Empty<VideoAsset>());
    private bool _loaded;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public IReadOnlyList<VideoAsset> Assets => Volatile.Read(ref _assets);
    public string CurrentRecordingDirectory => Volatile.Read(ref _recordingDirectory);

    // 등록된 관리 영상과 별도 오디오의 실제 파일 길이를 중복 없이 합산한다.
    public long ManagedStorageBytes
    {
        get
        {
            long total = 0;
            foreach (var path in Assets.Where(asset => asset.Ownership == VideoAssetOwnership.Managed)
                .SelectMany(AssetPaths).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists) total = checked(total + info.Length);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return total;
        }
    }

    // 보관소 루트와 전용 메타데이터 경로를 지정한다.
    public VideoLibraryStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _managed = Path.Combine(_root, "assets");
        _index = Path.Combine(_root, "library.json");
        _configurationPath = Path.Combine(_root, "library-storage.json");
        _recordingDirectory = _managed;
        _managedRoots.Add(_managed);
    }

    // 변경되지 않는 현재 원본 목록 스냅샷을 반환한다.
    public IReadOnlyList<VideoAsset> ListAssets() => Assets;

    // 기본 메타데이터가 손상되면 백업을 읽되 원본 파일은 변경하지 않는다.
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _writer.WaitAsync(cancellationToken);
        try
        {
            if (_loaded) return;
            Directory.CreateDirectory(_root);
            await LoadStorageConfigurationAsync(cancellationToken);
            foreach (var root in _managedRoots) EnsureManagedRootOwnership(root, requireExists: false);
            VideoAsset[] assets;
            try { assets = await ReadIndexAsync(_index, cancellationToken); }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                if (!File.Exists(_index + ".bak")) throw;
                assets = await ReadIndexAsync(_index + ".bak", cancellationToken);
                // 손상된 기본 파일을 교체하기 전에 유효한 백업으로 복구한다.
                File.Copy(_index + ".bak", _index, true);
            }
            Publish(assets);
            await RecoverManagedTransactionsAsync(cancellationToken);
            _loaded = true;
        }
        finally { _writer.Release(); }
    }

    // 기존 원본은 이동하지 않고 이후 녹화만 선택한 폴더의 카탈로그 전용 하위영역에 저장한다.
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
            var target = _managedRoots.Contains(selected) ? selected : Path.Combine(selected, "EzShotRecordings", _libraryId.ToString("N"));
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNoReparsePoints(target);
            var marker = Path.Combine(target, ".ezshot-owner.json");
            if (Directory.Exists(target))
            {
                if (File.Exists(marker)) ValidateOwnerFile(marker, target);
                else if (!string.Equals(target, _managed, StringComparison.OrdinalIgnoreCase) && Directory.EnumerateFileSystemEntries(target).Any())
                    throw new IOException("선택한 앱 전용 하위폴더에 소유를 확인할 수 없는 파일이 있습니다.");
            }
            Directory.CreateDirectory(target);
            var owner = new ManagedRootOwner(_libraryId, target);
            if (!File.Exists(marker)) await WriteAtomicMetadataAsync(marker, owner, false, cancellationToken);
            ValidateOwnerFile(marker, target);
            // 루트 등록은 누적 기록으로 남겨 현재 위치 설정의 이전 백업만 있어도 관리 원본을 복구한다.
            var registry = Path.Combine(_root, "managed-roots");
            Directory.CreateDirectory(registry);
            var rootKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant())));
            await WriteAtomicMetadataAsync(Path.Combine(registry, rootKey + ".json"), owner, false, cancellationToken);
            var roots = _managedRoots.Append(target).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            await WriteAtomicMetadataAsync(_configurationPath, new StorageConfiguration(_libraryId, target, roots), true, cancellationToken);
            _managedRoots.Add(target);
            Volatile.Write(ref _recordingDirectory, target);
        }
        finally { _writer.Release(); }
    }

    // 녹화 파일을 스트리밍 복사하고 등록 성공 뒤에도 입력 파일을 보존한다.
    public async Task<VideoAsset> ImportRecordingAsync(VideoAsset descriptor, CancellationToken cancellationToken = default)
    {
        descriptor.Validate();
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        string? directory = null;
        var createdFiles = new List<string>();
        bool committed = false;
        try
        {
            EnsureNewId(descriptor.Id);
            EnsureAvailable(descriptor);
            var managedRoot = _recordingDirectory;
            if (string.Equals(managedRoot, _managed, StringComparison.OrdinalIgnoreCase)) Directory.CreateDirectory(managedRoot);
            EnsureManagedRootOwnership(managedRoot, requireExists: true);
            var destination = Path.Combine(managedRoot, descriptor.Id.ToString("N"));
            if (Directory.Exists(destination)) throw new IOException("동일한 원본의 보관 폴더가 이미 존재합니다.");
            Directory.CreateDirectory(destination);
            directory = destination;
            var asset = descriptor with
            {
                Ownership = VideoAssetOwnership.Managed,
                VideoPath = Path.Combine(directory, "video" + Path.GetExtension(descriptor.VideoPath)),
                AudioPath = descriptor.AudioKind == VideoAudioKind.Sidecar ? Path.Combine(directory, "audio" + Path.GetExtension(descriptor.AudioPath)) : null
            };
            var journalPath = Path.Combine(directory, ".import.json");
            var journal = new ManagedJournal(asset, new FileInfo(descriptor.VideoPath).Length,
                descriptor.AudioPath is null ? null : new FileInfo(descriptor.AudioPath).Length, false);
            createdFiles.Add(journalPath);
            await WriteJournalAsync(journalPath, journal, cancellationToken);
            createdFiles.Add(asset.VideoPath);
            await CopyAsync(descriptor.VideoPath, asset.VideoPath, cancellationToken);
            if (asset.AudioPath is not null)
            {
                createdFiles.Add(asset.AudioPath);
                await CopyAsync(descriptor.AudioPath!, asset.AudioPath, cancellationToken);
            }
            EnsureAvailable(asset);
            if (!HasExpectedFiles(journal)) throw new IOException("가져오는 동안 원본 파일의 크기가 변경되었습니다.");
            await WriteJournalAsync(journalPath, journal with { Ready = true }, cancellationToken);
            await CommitAsync(Assets.Append(asset).ToArray(), cancellationToken);
            committed = true;
            TryDeleteJournal(journalPath);
            return asset;
        }
        finally
        {
            if (!committed && directory is not null) DeleteIncompleteFiles(directory, createdFiles);
            _writer.Release();
        }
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

    // 프로젝트 참조와 활성 사용권이 없는 원본만 목록에서 삭제한다.
    public async Task<bool> DeleteAsync(Guid id, IReadOnlySet<Guid> referencedAssetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(referencedAssetIds);
        await LoadAsync(cancellationToken);
        await _writer.WaitAsync(cancellationToken);
        try
        {
            VideoAsset? asset;
            lock (_leaseLock)
            {
                asset = Assets.FirstOrDefault(item => item.Id == id);
                if (asset is null) return false;
                if (referencedAssetIds.Contains(id) || _leases.ContainsKey(id))
                    throw new InvalidOperationException("사용 중인 영상 원본은 삭제할 수 없습니다.");
                // 비동기 저장 동안 새로운 사용권 발급을 차단한다.
                _leases[id] = -1;
            }
            try
            {
                if (asset.Ownership == VideoAssetOwnership.Managed)
                {
                    ValidateManagedPaths(asset);
                    if (Assets.Any(other => other.Id != id && SharesPaths(asset, other)))
                        throw new InvalidOperationException("다른 영상 항목도 같은 파일을 사용하므로 삭제할 수 없습니다.");
                    await DeleteManagedAsync(asset, cancellationToken);
                }
                else await CommitAsync(Assets.Where(item => item.Id != id).ToArray(), cancellationToken);
                return true;
            }
            finally { lock (_leaseLock) _leases.Remove(id); }
        }
        finally { _writer.Release(); }
    }

    // 재생 또는 내보내기가 끝날 때까지 원본 삭제를 막는 사용권을 발급한다.
    public IDisposable AcquireLease(Guid id)
    {
        lock (_leaseLock)
        {
            if (!Assets.Any(item => item.Id == id) || (_leases.TryGetValue(id, out var count) && count < 0))
                throw new InvalidOperationException("사용할 영상 원본이 없습니다.");
            _leases[id] = _leases.GetValueOrDefault(id) + 1;
            return new AssetLease(this, id);
        }
    }

    // 파일이 사라진 메타데이터도 유지하여 사용자가 원본 누락을 확인할 수 있게 한다.
    public static bool IsAvailable(VideoAsset asset) => File.Exists(asset.VideoPath) &&
        (asset.AudioKind != VideoAudioKind.Sidecar || File.Exists(asset.AudioPath));

    // 파일 이동을 먼저 검증하고 목록 확정 전 실패하면 원래 경로로 복원한다.
    private async Task DeleteManagedAsync(VideoAsset asset, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(asset.VideoPath)!;
        EnsureManagedRootOwnership(Path.GetDirectoryName(directory)!, requireExists: true);
        Directory.CreateDirectory(directory);
        var journalPath = Path.Combine(directory, ".delete.json");
        if (File.Exists(journalPath)) throw new IOException("이전 삭제 작업을 복구하려면 영상 보관소를 다시 여세요.");
        // 이전 가져오기 기록이 남으면 삭제 완료 뒤 잘못 재등록하려 할 수 있어 먼저 제거한다.
        File.Delete(Path.Combine(directory, ".import.json"));
        foreach (var path in AssetPaths(asset))
            if (File.Exists(DeletionPath(path))) throw new IOException("복구 대기 중인 영상 파일이 있습니다.");
        await WriteJournalAsync(journalPath, new ManagedJournal(asset, 0, null, true), token);
        var committed = false;
        try
        {
            foreach (var path in AssetPaths(asset))
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Move(path, DeletionPath(path));
            }
            await CommitAsync(Assets.Where(item => item.Id != asset.Id).ToArray(), token);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                RestoreDeletedFiles(asset);
                TryDeleteJournal(journalPath);
            }
        }
        FinalizeDeletedFiles(asset, journalPath);
    }

    // 정상 저널로 소유가 확인된 중단 작업만 복구하고 알 수 없는 폴더는 그대로 둔다.
    private async Task RecoverManagedTransactionsAsync(CancellationToken token)
    {
        foreach (var root in _managedRoots) EnsureManagedRootOwnership(root, requireExists: false);
        foreach (var directory in _managedRoots.Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            EnsureNoReparsePoints(directory);
            var deletion = Path.Combine(directory, ".delete.json");
            var import = Path.Combine(directory, ".import.json");
            if (File.Exists(deletion))
            {
                var journal = await ReadJournalAsync(deletion, id, token);
                if (Assets.Any(asset => asset.Id == id || SharesPaths(journal.Asset, asset)))
                {
                    RestoreDeletedFiles(journal.Asset);
                    TryDeleteJournal(deletion);
                }
                else FinalizeDeletedFiles(journal.Asset, deletion);
            }
            if (!File.Exists(import)) continue;
            var pending = await ReadJournalAsync(import, id, token);
            if (Assets.Any(asset => asset.Id == id))
            {
                TryDeleteJournal(import);
                continue;
            }
            if (pending.Ready && HasExpectedFiles(pending))
            {
                await CommitAsync(Assets.Append(pending.Asset).ToArray(), token);
                TryDeleteJournal(import);
            }
            else if (!pending.Ready)
            {
                if (Assets.Any(asset => SharesPaths(pending.Asset, asset))) continue;
                // 등록 확정 전의 불완전한 앱 소유 복사본만 정리한다. 입력 원본은 저널에 저장하지 않는다.
                DeleteIncompleteFiles(directory, AssetPaths(pending.Asset).Append(import).ToArray());
            }
            else throw new InvalidDataException("중단된 영상 가져오기의 복사본이 손상되었습니다. 보관 파일은 유지했습니다.");
        }
    }

    // 복구 저널의 원본 정보와 폴더 식별자를 검증하여 임의 파일 조작을 차단한다.
    private async Task<ManagedJournal> ReadJournalAsync(string path, Guid id, CancellationToken token)
    {
        EnsureNoReparsePoints(path);
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("영상 복구 기록의 크기가 올바르지 않습니다.");
        await using var stream = File.OpenRead(path);
        var journal = await JsonSerializer.DeserializeAsync<ManagedJournal>(stream, JsonOptions, token)
            ?? throw new InvalidDataException("영상 복구 기록이 올바르지 않습니다.");
        if (journal.Asset is null || journal.Asset.Id != id || journal.Asset.Ownership != VideoAssetOwnership.Managed ||
            !string.Equals(Path.GetDirectoryName(Path.GetFullPath(journal.Asset.VideoPath)), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("영상 복구 기록의 소유 정보가 올바르지 않습니다.");
        journal.Asset.Validate();
        ValidateManagedPaths(journal.Asset);
        return journal;
    }

    // 복구 기록을 디스크에 동기화한 뒤 원자적으로 게시한다.
    private static async Task WriteJournalAsync(string path, ManagedJournal journal, CancellationToken token)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, journal, JsonOptions, token);
                await stream.FlushAsync(token);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(pending, path, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    // 복사 완료 저널과 실제 영상·오디오 크기가 일치하는지 확인한다.
    private static bool HasExpectedFiles(ManagedJournal journal) => journal.VideoLength > 0 &&
        File.Exists(journal.Asset.VideoPath) && new FileInfo(journal.Asset.VideoPath).Length == journal.VideoLength &&
        (journal.Asset.AudioPath is null || (journal.AudioLength > 0 && File.Exists(journal.Asset.AudioPath) &&
            new FileInfo(journal.Asset.AudioPath).Length == journal.AudioLength));

    // 두 원본 항목이 영상 또는 오디오의 같은 실제 경로를 참조하는지 검사한다.
    private static bool SharesPaths(VideoAsset first, VideoAsset second) => AssetPaths(first)
        .Select(Path.GetFullPath).Intersect(AssetPaths(second).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase).Any();

    // 한 원본 항목이 소유하는 영상과 선택적 오디오 경로를 열거한다.
    private static IEnumerable<string> AssetPaths(VideoAsset asset) => new[] { asset.VideoPath, asset.AudioPath }.OfType<string>();

    // 삭제 대기 파일은 같은 원본 전용 폴더 안의 고정 이름으로 이동한다.
    private static string DeletionPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, ".delete-" + Path.GetFileName(path));

    // 삭제 확정 이전에 중단된 파일 이동을 원래 경로로 되돌린다.
    private static void RestoreDeletedFiles(VideoAsset asset)
    {
        foreach (var path in AssetPaths(asset))
        {
            var staged = DeletionPath(path);
            EnsureNoReparsePoints(staged);
            if (File.Exists(staged)) File.Move(staged, path, false);
        }
    }

    // 목록에서 제거된 원본의 삭제 대기 파일만 지우고 잠긴 파일은 다음 복구에 맡긴다.
    private static void FinalizeDeletedFiles(VideoAsset asset, string journalPath)
    {
        try
        {
            foreach (var path in AssetPaths(asset))
            {
                var staged = DeletionPath(path);
                EnsureNoReparsePoints(staged);
                File.Delete(staged);
            }
            File.Delete(journalPath);
            Directory.Delete(Path.GetDirectoryName(journalPath)!, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // 이미 확정된 작업의 기록 삭제 실패는 다음 시작에서 다시 정리한다.
    private static void TryDeleteJournal(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record ManagedJournal(VideoAsset Asset, long VideoLength, long? AudioLength, bool Ready);

    // 현재 위치 설정과 누적 소유 루트 기록을 읽어 이전 백업에서도 모든 관리 경로를 복원한다.
    private async Task LoadStorageConfigurationAsync(CancellationToken token)
    {
        StorageConfiguration configuration;
        if (!File.Exists(_configurationPath) && !File.Exists(_configurationPath + ".bak"))
        {
            configuration = new StorageConfiguration(Guid.NewGuid(), _managed, [_managed]);
            await WriteAtomicMetadataAsync(_configurationPath, configuration, true, token);
        }
        else
        {
            try
            {
                configuration = await ReadStorageConfigurationAsync(File.Exists(_configurationPath) ? _configurationPath : _configurationPath + ".bak", token);
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                if (!File.Exists(_configurationPath + ".bak")) throw;
                configuration = await ReadStorageConfigurationAsync(_configurationPath + ".bak", token);
                File.Copy(_configurationPath + ".bak", _configurationPath, true);
            }
        }
        _libraryId = configuration.LibraryId;
        _managedRoots.Clear();
        _managedRoots.Add(_managed);
        foreach (var root in configuration.ManagedDirectories)
        {
            ValidateRegisteredRoot(root);
            _managedRoots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        }
        var registry = Path.Combine(_root, "managed-roots");
        if (Directory.Exists(registry))
        {
            EnsureNoReparsePoints(registry);
            foreach (var record in Directory.EnumerateFiles(registry, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                EnsureNoReparsePoints(record);
                var owner = ReadOwnerFile(record);
                if (owner.LibraryId != _libraryId) throw new InvalidDataException("저장 폴더 등록 기록의 카탈로그가 일치하지 않습니다.");
                ValidateRegisteredRoot(owner.RootDirectory);
                _managedRoots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(owner.RootDirectory)));
            }
        }
        ValidateRegisteredRoot(configuration.CurrentRecordingDirectory);
        if (!_managedRoots.Contains(configuration.CurrentRecordingDirectory))
            throw new InvalidDataException("현재 저장 위치가 등록된 관리 폴더에 없습니다.");
        Volatile.Write(ref _recordingDirectory, configuration.CurrentRecordingDirectory);
    }

    // 저장 위치 설정의 필수 필드를 검사한다.
    private static async Task<StorageConfiguration> ReadStorageConfigurationAsync(string path, CancellationToken token)
    {
        EnsureNoReparsePoints(path);
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("저장 위치 설정 파일이 너무 큽니다.");
        await using var stream = File.OpenRead(path);
        var value = await JsonSerializer.DeserializeAsync<StorageConfiguration>(stream, JsonOptions, token)
            ?? throw new InvalidDataException("저장 위치 설정이 올바르지 않습니다.");
        if (value.LibraryId == Guid.Empty || value.ManagedDirectories is null || string.IsNullOrWhiteSpace(value.CurrentRecordingDirectory) ||
            !Path.IsPathFullyQualified(value.CurrentRecordingDirectory) || value.ManagedDirectories.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("저장 위치 설정의 필수 값이 없습니다.");
        return value;
    }

    // 사용자 폴더 전체가 아닌 카탈로그 식별자 전용 하위영역만 관리 루트로 허용한다.
    private void ValidateRegisteredRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException("영상 저장 폴더 경로가 올바르지 않습니다.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(full, _managed, StringComparison.OrdinalIgnoreCase)) return;
        if (!string.Equals(Path.GetFileName(full), _libraryId.ToString("N"), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(Path.GetDirectoryName(full)), "EzShotRecordings", StringComparison.Ordinal))
            throw new InvalidDataException("사용자 폴더 전체를 앱 소유 저장소로 지정할 수 없습니다.");
    }

    // 연결된 저장 폴더는 소유 표시를 확인하고 분리된 디스크의 기존 메타데이터는 유지한다.
    private void EnsureManagedRootOwnership(string root, bool requireExists)
    {
        ValidateRegisteredRoot(root);
        EnsureNoReparsePoints(root);
        if (!Directory.Exists(root))
        {
            if (requireExists) throw new DirectoryNotFoundException("영상 저장 디스크 또는 폴더에 접근할 수 없습니다. 원본은 보존됩니다.");
            return;
        }
        if (!string.Equals(root, _managed, StringComparison.OrdinalIgnoreCase))
            ValidateOwnerFile(Path.Combine(root, ".ezshot-owner.json"), root);
    }

    // 디스크 폴더의 소유 표시가 현재 카탈로그와 정확한 루트 경로를 가리키는지 검사한다.
    private void ValidateOwnerFile(string path, string root)
    {
        EnsureNoReparsePoints(path);
        if (!File.Exists(path)) throw new InvalidDataException("영상 저장 폴더의 앱 소유 표시가 없습니다. 파일은 변경하지 않았습니다.");
        var owner = ReadOwnerFile(path);
        if (owner.LibraryId != _libraryId || !string.Equals(owner.RootDirectory, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("영상 저장 폴더의 앱 소유 정보가 일치하지 않습니다.");
    }

    // 작은 소유 표시 파일만 읽으며 영상 데이터에는 접근하지 않는다.
    private static ManagedRootOwner ReadOwnerFile(string path)
    {
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("저장 폴더 소유 정보가 너무 큽니다.");
        var owner = JsonSerializer.Deserialize<ManagedRootOwner>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("저장 폴더 소유 정보가 올바르지 않습니다.");
        if (owner.LibraryId == Guid.Empty || string.IsNullOrWhiteSpace(owner.RootDirectory))
            throw new InvalidDataException("저장 폴더 소유 정보의 필수 값이 없습니다.");
        return owner;
    }

    // 설정과 소유 기록을 임시 파일에서 동기화한 뒤 원자적으로 확정한다.
    private static async Task WriteAtomicMetadataAsync<T>(string path, T value, bool backup, CancellationToken token)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, token);
                await stream.FlushAsync(token);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(pending, path, backup ? path + ".bak" : null);
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private sealed record StorageConfiguration(Guid LibraryId, string CurrentRecordingDirectory, string[] ManagedDirectories);
    private sealed record ManagedRootOwner(Guid LibraryId, string RootDirectory);

    // 메타데이터 전체를 검증하고 누락된 기본 파일은 백업에서 복구한다.
    private async Task<VideoAsset[]> ReadIndexAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path))
        {
            if (path == _index && File.Exists(path + ".bak")) return await ReadIndexAsync(path + ".bak", token);
            return Array.Empty<VideoAsset>();
        }
        await using var stream = File.OpenRead(path);
        var assets = await JsonSerializer.DeserializeAsync<VideoAsset[]>(stream, JsonOptions, token)
            ?? throw new InvalidDataException("원본 목록이 비어 있습니다.");
        var ids = new HashSet<Guid>();
        foreach (var asset in assets)
        {
            if (asset is null) throw new InvalidDataException("원본 목록에 잘못된 항목이 있습니다.");
            asset.Validate();
            if (!ids.Add(asset.Id)) throw new InvalidDataException("중복 원본 식별자입니다.");
            if (asset.Ownership == VideoAssetOwnership.Managed) ValidateManagedPaths(asset);
        }
        return assets;
    }

    // 새 메타데이터를 디스크에 동기화한 뒤 원자적으로 교체한다.
    private async Task CommitAsync(VideoAsset[] assets, CancellationToken token)
    {
        var pending = Path.Combine(_root, "library." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, assets, JsonOptions, token);
                await stream.FlushAsync(token);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(_index)) File.Replace(pending, _index, _index + ".bak");
            else File.Move(pending, _index);
            Publish(assets);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    // 파일 전체를 메모리에 올리지 않고 복사한 결과를 디스크에 동기화한다.
    private static async Task CopyAsync(string source, string target, CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        await input.CopyToAsync(output, token);
        await output.FlushAsync(token);
        output.Flush(true);
        if (input.Length != output.Length || output.Length == 0) throw new InvalidDataException("영상 원본 복사 검증에 실패했습니다.");
    }

    // 등록된 식별자의 중복 사용을 차단한다.
    private void EnsureNewId(Guid id)
    {
        if (Assets.Any(item => item.Id == id)) throw new InvalidOperationException("이미 등록된 원본 식별자입니다.");
    }

    // 등록 전 영상과 별도 오디오가 실제로 존재하고 비어 있지 않은지 확인한다.
    private static void EnsureAvailable(VideoAsset asset)
    {
        if (!IsAvailable(asset) || new FileInfo(asset.VideoPath).Length == 0 ||
            (asset.AudioPath is not null && new FileInfo(asset.AudioPath).Length == 0))
            throw new FileNotFoundException("영상 또는 오디오 원본이 없거나 비어 있습니다.");
    }

    // 앱 소유 원본의 경로가 해당 식별자 전용 폴더의 직접 자식인지 확인한다.
    private void ValidateManagedPaths(VideoAsset asset)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(asset.VideoPath));
        var managedRoot = parent is null ? null : Path.GetDirectoryName(parent);
        if (managedRoot is null || !_managedRoots.Contains(managedRoot))
            throw new InvalidDataException("등록되지 않은 저장 폴더의 파일은 관리 원본으로 사용할 수 없습니다.");
        var directory = Path.Combine(managedRoot, asset.Id.ToString("N"));
        foreach (var path in new[] { asset.VideoPath, asset.AudioPath }.OfType<string>())
        {
            var full = Path.GetFullPath(path);
            var stem = path == asset.VideoPath ? "video" : "audio";
            if (!string.Equals(Path.GetDirectoryName(full), directory, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileNameWithoutExtension(full), stem, StringComparison.Ordinal))
                throw new InvalidDataException("보관소 외부 파일은 관리 원본으로 사용할 수 없습니다.");
            EnsureNoReparsePoints(full);
        }
    }

    // 경로의 링크와 연결 지점을 통한 보관소 외부 접근을 차단한다.
    private static void EnsureNoReparsePoints(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("원본 보관소에는 파일 시스템 연결 경로를 사용할 수 없습니다.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    // 실패한 현재 가져오기에서 생성한 파일만 정리하고 입력 원본은 유지한다.
    private static void DeleteIncompleteFiles(string directory, IReadOnlyList<string> createdFiles)
    {
        try
        {
            EnsureNoReparsePoints(directory);
            foreach (var file in createdFiles.OrderBy(path => Path.GetFileName(path) == ".import.json" ? 1 : 0))
            {
                EnsureNoReparsePoints(file);
                File.Delete(file);
            }
            Directory.Delete(directory, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // 목록 배열을 읽기 전용 스냅샷으로 게시한다.
    private void Publish(VideoAsset[] assets) => Volatile.Write(ref _assets, Array.AsReadOnly(assets));

    private sealed class AssetLease : IDisposable
    {
        private VideoLibraryStore? _owner;
        private readonly Guid _id;
        // 사용권이 보호할 원본을 기록한다.
        public AssetLease(VideoLibraryStore owner, Guid id) { _owner = owner; _id = id; }
        // 중복 해제를 방지하면서 원본 사용 횟수를 줄인다.
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null) return;
            lock (owner._leaseLock)
            {
                if (--owner._leases[_id] == 0) owner._leases.Remove(_id);
            }
        }
    }
}
