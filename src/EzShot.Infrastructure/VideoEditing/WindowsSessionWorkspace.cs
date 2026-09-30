using System.Text.Json;
using System.Text.RegularExpressions;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.Infrastructure.VideoEditing;

public sealed class WindowsSessionWorkspace
{
    private readonly string _workspace;
    private readonly string _recordings;
    private readonly string _statePath;
    private readonly VideoLibraryStore _library;
    private static readonly Regex ProjectName = Pattern(@"^(current-project|[a-f0-9]{32})\.json(\.bak|\.[a-f0-9]{32}\.tmp)?$");
    private static readonly Regex CacheName = Pattern(@"^[a-f0-9]{64}(\.(mp4|wav|thumbnail\.png|waveform\.json)|\.[a-f0-9]{32}\.(mp4|wav|png|json))$");
    private static readonly Regex RecordingName = Pattern(@"^[a-f0-9]{32}\.(raw|capture\.mkv|preview\.mp4|system\.wav)$");
    private static readonly Regex PendingIndexName = Pattern(@"^library\.[a-f0-9]{32}\.tmp$");
    private static readonly Regex MixDirectoryName = Pattern(@"^\.ezshot-export-[a-f0-9]{32}$");
    private static readonly Regex MixFileName = Pattern(@"^(mix-[0-9]+\.w64|result\.wav)$");

    // 정리 범위를 영상 작업 폴더와 앱 임시 녹화 폴더로 고정한다.
    public WindowsSessionWorkspace(string workspaceDirectory, string recordingDirectory, VideoLibraryStore library)
    {
        _workspace = Path.GetFullPath(workspaceDirectory);
        _recordings = Path.GetFullPath(recordingDirectory);
        _statePath = Path.Combine(_workspace, "windows-session.json");
        _library = library;
    }

    // 첫 도입은 기존 작업을 유지하고, 확인된 부팅 변경 때만 정리 완료 후 새 세션을 기록한다.
    public async Task InitializeAsync(string bootIdentity, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bootIdentity);
        EnsureNoLinks(_statePath);
        Directory.CreateDirectory(_workspace);
        SessionState? previous = null;
        if (File.Exists(_statePath))
        {
            if (new FileInfo(_statePath).Length > 4096) throw new InvalidDataException("Windows 작업 세션 기록이 올바르지 않습니다.");
            previous = JsonSerializer.Deserialize<SessionState>(await File.ReadAllTextAsync(_statePath, cancellationToken))
                ?? throw new InvalidDataException("Windows 작업 세션 기록이 비어 있습니다.");
            if (previous.Version != 1 || string.IsNullOrWhiteSpace(previous.BootIdentity))
                throw new InvalidDataException("Windows 작업 세션 기록을 확인할 수 없습니다.");
        }
        if (previous?.BootIdentity == bootIdentity) return;
        if (previous is not null)
        {
            // 삭제 전 모든 후보의 경계와 연결 여부를 확인하며 실패 시 이전 세션 표식을 유지한다.
            var files = FindSessionFiles().ToArray();
            foreach (var file in files) EnsureNoLinks(file);
            await _library.ClearWindowsSessionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureNoLinks(file);
                File.Delete(file);
            }
        }
        await SaveStateAsync(new SessionState(1, bootIdentity), cancellationToken).ConfigureAwait(false);
    }

    // 앱이 생성하는 고정 이름과 식별자 형식만 열거하여 직접 저장한 파일을 보호한다.
    private IEnumerable<string> FindSessionFiles()
    {
        foreach (var path in MatchingFiles(_workspace, name => name.StartsWith("current-project.", StringComparison.OrdinalIgnoreCase) && ProjectName.IsMatch(name))) yield return path;
        foreach (var path in MatchingFiles(Path.Combine(_workspace, "Projects"), ProjectName.IsMatch)) yield return path;
        var cache = Path.Combine(_workspace, "Cache");
        foreach (var path in MatchingFiles(cache, CacheName.IsMatch)) yield return path;
        foreach (var path in MatchingFiles(_recordings, RecordingName.IsMatch)) yield return path;
        foreach (var path in MatchingFiles(Path.Combine(_workspace, "MediaLibrary"), PendingIndexName.IsMatch)) yield return path;
        if (!Directory.Exists(cache)) yield break;
        foreach (var directory in Directory.EnumerateDirectories(cache))
        {
            if (!MixDirectoryName.IsMatch(Path.GetFileName(directory))) continue;
            foreach (var path in MatchingFiles(directory, MixFileName.IsMatch)) yield return path;
        }
    }

    // 지정 폴더 바로 아래의 허용된 파일만 반환하고 하위 사용자 폴더를 순회하지 않는다.
    private static IEnumerable<string> MatchingFiles(string directory, Func<string, bool> accepts)
    {
        EnsureNoLinks(directory);
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in Directory.EnumerateFiles(directory))
            if (accepts(Path.GetFileName(path))) yield return path;
    }

    // 임시 기록을 디스크에 확정한 뒤 원자적으로 교체하여 중단 시 재정리가 가능하게 한다.
    private async Task SaveStateAsync(SessionState state, CancellationToken cancellationToken)
    {
        var pending = _statePath + ".tmp";
        EnsureNoLinks(pending);
        await using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(stream, state, cancellationToken: cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            stream.Flush(true);
        }
        cancellationToken.ThrowIfCancellationRequested();
        EnsureNoLinks(_statePath);
        File.Move(pending, _statePath, true);
    }

    // 경로의 모든 상위 항목을 확인하여 연결을 통한 외부 파일 삭제를 차단한다.
    private static void EnsureNoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("작업 정리 경로에는 파일 시스템 연결을 사용할 수 없습니다.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    // 파일 이름 검증식은 문화권과 무관하게 제한된 시간 안에 검사한다.
    private static Regex Pattern(string expression) => new(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));

    private sealed record SessionState(int Version, string BootIdentity);
}
