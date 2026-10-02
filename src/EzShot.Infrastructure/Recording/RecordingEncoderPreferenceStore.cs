using System.Text.Json;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed class RecordingEncoderPreferenceStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    // 앱 세션 정리 대상과 분리된 저장 경로를 받습니다.
    public RecordingEncoderPreferenceStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    // 손상되었거나 허용되지 않은 저장값은 없는 것으로 취급합니다.
    public async Task<RealtimeRecordingEncoderKind?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length > 4096) return null;
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema) || !schema.TryGetInt32(out var version) || version != 1
                || !root.TryGetProperty("encoder", out var encoder) || encoder.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("savedAtUtc", out var saved) || saved.ValueKind != JsonValueKind.String
                || !saved.TryGetDateTimeOffset(out var date) || date.Offset != TimeSpan.Zero) return null;
            var name = encoder.GetString();
            return RecordingEncoderSelectionPolicy.GetCandidates()
                .Where(value => string.Equals(value.ToString(), name, StringComparison.Ordinal))
                .Cast<RealtimeRecordingEncoderKind?>().FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return null; }
    }

    // 쓰기를 직렬화하고 같은 폴더의 임시 파일을 원자적으로 교체합니다.
    public async Task SaveAsync(RealtimeRecordingEncoderKind encoder, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(encoder)) throw new ArgumentOutOfRangeException(nameof(encoder));
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = JsonSerializer.Serialize(new { schema = 1, encoder = encoder.ToString(), savedAtUtc = DateTimeOffset.UtcNow });
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _writeGate.Release();
        }
    }
}
