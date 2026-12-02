using System.Text.Json;
using EzShot.Core.History;
using EzShot.App.Services;
using EzShot.Infrastructure.Settings;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend : IDisposable
{
    private readonly SettingsPathProvider _paths;
    private readonly Lazy<Task> _initialize;
    private readonly Func<string> _readBootIdentity;
    private string AppDirectory { get; }
    private string WorkspaceRoot { get; }
    private SessionHistoryStore History { get; } = new();

    // 실행 폴더에서 사용자 전용 설정·작업 위치를 계산하며 첫 실행까지 파일에 쓰지 않습니다.
    public DesktopBackend(string directory, uint? ownerProcessId = null, Func<string>? readBootIdentity = null)
    {
        AppDirectory = Path.GetFullPath(directory);
        _paths = new SettingsPathProvider(AppDirectory);
        _readBootIdentity = readBootIdentity ?? WindowsBootSession.ReadIdentity;
        _regions = ownerProcessId is { } owner ? new UnitRegionDetectionService(owner) : new UnitRegionDetectionService();
        WorkspaceRoot = Path.Combine(_paths.Root, "Workspace");
        _initialize = new Lazy<Task>(InitializeSettingsAsync);
    }

    // 허용한 화면 접두사만 전달하고 앱 상태의 첫 읽기는 한 번만 수행합니다.
    internal async Task<HostResponse> HandleAsync(string method, JsonElement args, CancellationToken token)
    {
        if (method == "host.ping") return new(new { protocol = 1, product = "EzShot" });
        await _initialize.Value.WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return method switch
        {
            _ when method.StartsWith("image.", StringComparison.Ordinal) => await HandleImageAsync(method, args, token).ConfigureAwait(false),
            _ when method.StartsWith("video.", StringComparison.Ordinal) => await HandleVideoAsync(method, args, token).ConfigureAwait(false),
            _ when method.StartsWith("recording.", StringComparison.Ordinal) => await HandleRecordingAsync(method, args, token).ConfigureAwait(false),
            _ when method.StartsWith("settings.", StringComparison.Ordinal) || method.StartsWith("window.", StringComparison.Ordinal) =>
                await HandleSettingsAsync(method, args, token).ConfigureAwait(false),
            _ when method.StartsWith("platform.", StringComparison.Ordinal) || method.StartsWith("capture.", StringComparison.Ordinal) =>
                await HandlePlatformAsync(method, args, token).ConfigureAwait(false),
            _ => throw new ArgumentException("지원하지 않는 앱 요청입니다.")
        };
    }

    // 화면별 자원이 호스트보다 오래 유지되지 않게 정리합니다.
    public void Dispose()
    {
        try { DisposeRecording(); }
        finally
        {
            try { DisposeImage(); }
            finally { DisposeVideo(); }
        }
    }

    // JSON 요청 객체에 값이 있을 때만 기존 도메인 DTO로 읽습니다.
    private static T? ReadOptional<T>(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
            return default;
        return element.Deserialize<T>(HostProtocol.Json);
    }

    // 필수 문자열을 공백 없는 값으로 읽습니다.
    private static string ReadRequiredText(JsonElement value, string name) =>
        ReadOptional<string>(value, name) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)
            ? text : throw new ArgumentException("요청에 필요한 문자열이 없습니다.");
}
