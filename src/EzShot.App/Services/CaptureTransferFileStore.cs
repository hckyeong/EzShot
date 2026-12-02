using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EzShot.Core.History;

namespace EzShot.App.Services;

public sealed class CaptureTransferFileStore
{
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _directory;
    private static readonly Regex SessionName = new("^[A-F0-9]{32}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex FileName = new("^EzShot_[0-9]{8}_[0-9]{6}_[A-F0-9]{64}\\.png(\\.[a-f0-9]{32}\\.tmp)?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // 외부 전달용 파일을 사용자 저장 파일과 분리된 전용 폴더에 보관합니다.
    public CaptureTransferFileStore(string root) => _root = Path.GetFullPath(root);

    // 같은 부팅의 전달 파일은 유지하고 이전 부팅에서 생성한 앱 소유 파일만 정리합니다.
    public async Task InitializeAsync(string bootIdentity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bootIdentity);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureNoLinks(_root);
            Directory.CreateDirectory(_root);
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bootIdentity)))[..32];
            foreach (var directory in Directory.EnumerateDirectories(_root))
            {
                if (!SessionName.IsMatch(Path.GetFileName(directory)) || Path.GetFileName(directory) == name) continue;
                EnsureNoLinks(directory);
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    if (!FileName.IsMatch(Path.GetFileName(file))) continue;
                    EnsureNoLinks(file);
                    File.Delete(file);
                }
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
            }
            var current = Path.Combine(_root, name);
            EnsureNoLinks(current);
            Directory.CreateDirectory(current);
            _directory = current;
        }
        finally { _gate.Release(); }
    }

    // 선택한 PNG를 재인코딩 없이 기록하고 같은 내용은 재사용하여 전달 순서를 유지합니다.
    public async Task<string[]> PrepareAsync(IReadOnlyList<ScreenshotHistoryItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var directory = _directory ?? throw new InvalidOperationException("캡처 전달 저장소가 준비되지 않았습니다.");
            var paths = new List<string>();
            foreach (var item in items.DistinctBy(item => item.Id))
            {
                var bytes = item.DisplayPngBytes;
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                // 기록과 내용 해시를 하나의 키로 묶어 Windows 파일 전달 경로를 짧게 유지합니다.
                var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{item.Id:N}:{hash}")));
                var path = Path.Combine(directory, $"EzShot_{item.CapturedAt:yyyyMMdd_HHmmss}_{key}.png");
                if (path.Length >= 260) throw new IOException("캡처 전달 경로가 Windows 파일 전달에서 지원하는 길이를 초과했습니다.");
                EnsureNoLinks(path);
                if (File.Exists(path))
                {
                    await using var stream = File.OpenRead(path);
                    if (stream.Length != bytes.Length || Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false)) != hash)
                        throw new IOException("전달용 이미지가 외부에서 변경되었습니다. 캡처를 다시 저장해 주세요.");
                }
                else
                {
                    var pending = path + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                            await stream.WriteAsync(bytes).ConfigureAwait(false);
                        EnsureNoLinks(path);
                        File.Move(pending, path);
                    }
                    finally
                    {
                        EnsureNoLinks(pending);
                        File.Delete(pending);
                    }
                }
                paths.Add(path);
            }
            return paths.ToArray();
        }
        finally { _gate.Release(); }
    }

    // 연결 지점이나 심볼릭 링크를 통해 전용 폴더 밖에 쓰거나 삭제하지 않도록 확인합니다.
    private static void EnsureNoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("캡처 전달 경로에는 파일 시스템 연결을 사용할 수 없습니다.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
