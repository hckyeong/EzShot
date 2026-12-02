using System.Text.Json;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Settings;

public sealed class AtomicJsonStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Func<T, T> _normalize;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // 설정 종류마다 검증 함수를 지정하고 저장 경로를 고정한다.
    public AtomicJsonStore(string path, Func<T, T>? normalize = null)
    {
        _path = Path.GetFullPath(path);
        _normalize = normalize ?? (value => value);
    }

    // 손상된 주 파일은 정상 백업으로 복원하되 미래 스키마와 접근 오류는 숨기지 않는다.
    public async Task<T> LoadAsync(CancellationToken token = default) => await LoadExistingAsync(token).ConfigureAwait(false) ?? _normalize(new T());

    // 일회 이관에서는 손상 파일을 기본 설정으로 오인하지 않도록 정상 값의 존재를 구분한다.
    public async Task<T?> LoadExistingAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { return await ReadValidAsync(_path, token).ConfigureAwait(false) ??
            await ReadValidAsync(_path + ".bak", token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    // 기존 스키마·백업 검증 뒤 Rust가 완성된 UTF-8 파일만 교체합니다.
    public async Task SaveAsync(T value, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var previous = await ReadValidAsync(_path, token).ConfigureAwait(false);
            _ = await ReadValidAsync(_path + ".bak", token).ConfigureAwait(false);
            using var pending = await NativeAtomicFile.PrepareAsync(_path,
                (stream, cancellation) => JsonSerializer.SerializeAsync(stream, _normalize(value), Options, cancellation), createDirectory: true, token: token).ConfigureAwait(false);
            await pending.CommitAsync(previous is not null ? NativeFileCommitMode.ReplaceWithBackup : NativeFileCommitMode.MoveOverwrite, token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Rust 읽기 스트림에서 기존 크기·스키마 규칙으로 유효한 설정만 복원합니다.
    private async Task<T?> ReadValidAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return await NativeFileReader.ReadAsync<T?>(path, async (stream, cancellation) =>
            {
                if (stream.Length > 1024 * 1024) return null;
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
                if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
                if (document.RootElement.TryGetProperty("SchemaVersion", out var version) || document.RootElement.TryGetProperty("schema", out version))
                {
                    if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number < 0) return null;
                    if (number > 1) throw new NotSupportedException($"더 최신 EzShot에서 저장한 설정입니다: {path}");
                }
                var value = document.RootElement.Deserialize<T>(Options);
                return value is null ? null : _normalize(value);
            }, token).ConfigureAwait(false);
        }
        catch (JsonException) { return null; }
    }
}
