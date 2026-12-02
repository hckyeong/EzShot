using System.Text.Json;
using EzShot.Core.Recording;
using EzShot.Infrastructure.Settings;

namespace EzShot.Infrastructure.Recording;

public sealed class RecordingEncoderPreferenceStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly AtomicJsonStore<Dictionary<string, JsonElement>> _store;

    // 앱 세션 정리 대상과 분리된 저장 경로를 받습니다.
    public RecordingEncoderPreferenceStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _store = new(_path);
    }

    // 손상되었거나 허용되지 않은 저장값은 없는 것으로 취급합니다.
    public async Task<RealtimeRecordingEncoderKind?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length > 4096) return null;
            var root = await _store.LoadExistingAsync(cancellationToken).ConfigureAwait(false);
            if (root is null
                || !root.TryGetValue("schema", out var schema) || !schema.TryGetInt32(out var version) || version != 1
                || !root.TryGetValue("encoder", out var encoder) || encoder.ValueKind != JsonValueKind.String
                || !root.TryGetValue("savedAtUtc", out var saved) || saved.ValueKind != JsonValueKind.String
                || !saved.TryGetDateTimeOffset(out var date) || date.Offset != TimeSpan.Zero) return null;
            var name = encoder.GetString();
            return RecordingEncoderSelectionPolicy.GetCandidates()
                .Where(value => string.Equals(value.ToString(), name, StringComparison.Ordinal))
                .Cast<RealtimeRecordingEncoderKind?>().FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NotSupportedException)
        { return null; }
    }

    // 쓰기를 직렬화하고 같은 폴더의 임시 파일을 원자적으로 교체합니다.
    public async Task SaveAsync(RealtimeRecordingEncoderKind encoder, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(encoder)) throw new ArgumentOutOfRangeException(nameof(encoder));
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var value = JsonSerializer.SerializeToElement(new { schema = 1, encoder = encoder.ToString(), savedAtUtc = DateTimeOffset.UtcNow });
            await _store.SaveAsync(value.Deserialize<Dictionary<string, JsonElement>>()!, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException error) { throw new IOException("더 최신 버전의 인코더 설정을 보존했습니다.", error); }
        finally
        {
            _writeGate.Release();
        }
    }
}
