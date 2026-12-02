using System.Text.Json;
using System.Text.Json.Serialization;

namespace EzShot.Core.Activation;

public sealed record ExternalEditRequest(int Version, Guid RequestId, string Command, string Path)
{
    public const int CurrentVersion = 1;
    public const string EditCommand = "edit-file";

    // 실행 인수를 단일 외부 파일 편집 요청으로 검증합니다.
    public static bool TryParseArguments(string[] args, out ExternalEditRequest? request, out string? error)
    {
        request = null;
        error = null;
        if (args.Length == 0) return true;
        if (args.Length != 2 || args[0] != "--edit-file")
        {
            error = "편집할 파일 한 개를 --edit-file 뒤에 지정해야 합니다.";
            return false;
        }
        var candidate = new ExternalEditRequest(CurrentVersion, Guid.NewGuid(), EditCommand, args[1]);
        var validation = candidate.Validate();
        if (!validation.IsAccepted) { error = validation.Message; return false; }
        request = candidate with { Path = System.IO.Path.GetFullPath(candidate.Path) };
        return true;
    }

    // 요청 형식과 경로를 확인하며 실제 미디어 해독은 편집 단계에 맡깁니다.
    public ExternalEditAcknowledgement Validate()
    {
        if (Version != CurrentVersion || Command != EditCommand)
            return new("unsupported", "지원하지 않는 편집 요청 버전 또는 명령입니다.");
        if (RequestId == Guid.Empty || string.IsNullOrWhiteSpace(Path) || Path.Length > 4096 ||
            Path.Any(char.IsControl) || !System.IO.Path.IsPathFullyQualified(Path) ||
            Path.StartsWith(@"\\?\", StringComparison.Ordinal) || Path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return new("invalid", "올바른 절대 파일 경로가 필요합니다.");
        var extension = System.IO.Path.GetExtension(Path);
        if (!new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".mp4" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return new("unsupported", "PNG, JPG, JPEG, BMP, 정지 WebP 또는 MP4 파일만 편집할 수 있습니다.");
        if (!File.Exists(Path)) return new("invalid", "파일이 없거나 접근할 수 없습니다.");
        return new("accepted", null);
    }
}

public sealed record ExternalEditAcknowledgement(string Status, string? Message)
{
    [JsonIgnore]
    public bool IsAccepted => Status == "accepted";
}

public static class ExternalEditProtocol
{
    public const int MaximumMessageCharacters = 16384;

    // 크기 제한 안에서 한 줄만 읽어 잘못된 클라이언트의 무제한 입력을 방지합니다.
    public static async Task<string> ReadLineAsync(TextReader reader, CancellationToken cancellationToken)
    {
        var result = new System.Text.StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken) != 0)
        {
            if (buffer[0] == '\n') return result.ToString().TrimEnd('\r');
            if (result.Length >= MaximumMessageCharacters) throw new InvalidDataException("편집 요청 크기 제한을 초과했습니다.");
            result.Append(buffer[0]);
        }
        throw new EndOfStreamException("편집 요청이 완전히 수신되지 않았습니다.");
    }

    // JSON 구문 오류를 접수 실패로 변환하여 수신 루프가 계속 동작하도록 합니다.
    public static ExternalEditAcknowledgement Parse(string json, out ExternalEditRequest? request)
    {
        request = null;
        if (json.Length > MaximumMessageCharacters) return new("invalid", "편집 요청 크기 제한을 초과했습니다.");
        try
        {
            request = JsonSerializer.Deserialize<ExternalEditRequest>(json);
            return request?.Validate() ?? new("invalid", "빈 편집 요청입니다.");
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return new("invalid", "편집 요청 형식이 올바르지 않습니다.");
        }
    }
}
