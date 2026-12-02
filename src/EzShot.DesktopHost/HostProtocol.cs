using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace EzShot.DesktopHost;

public sealed record HostResponse(object? Data, byte[]? Binary = null);

internal static class HostProtocol
{
    internal const int MaximumHeader = 4 * 1024 * 1024;
    internal const int MaximumBinary = 128 * 1024 * 1024;
    private const int MaximumActive = 32;
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    private sealed record Request(ulong Id, string Method, JsonElement Args);
    private sealed record Reply(ulong Id, object? Data, int BinaryLength, string? Error);

    private sealed class Operation : IDisposable
    {
        internal CancellationTokenSource Source { get; } = new();
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // 취소 요청과 작업 종료가 겹쳐도 이미 반환한 토큰은 무시합니다.
        internal void Cancel()
        {
            try { Source.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        // 요청마다 생성된 취소 자원만 반환합니다.
        public void Dispose() => Source.Dispose();
    }

    // 길이 프레임을 읽어 입력 루프와 실제 엔진 작업의 수명을 분리합니다.
    internal static async Task RunAsync(Stream input, Stream output, DesktopBackend backend)
    {
        var operations = new ConcurrentDictionary<ulong, Operation>();
        using var outputGate = new SemaphoreSlim(1, 1);
        var prefix = new byte[sizeof(int)];
        try
        {
            while (await input.ReadAsync(prefix.AsMemory(0, 1)).ConfigureAwait(false) != 0)
            {
                await input.ReadExactlyAsync(prefix.AsMemory(1)).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
                if (size is < 1 or > MaximumHeader) throw new InvalidDataException("요청 길이가 허용 범위를 벗어났습니다.");
                var payload = new byte[size];
                await input.ReadExactlyAsync(payload).ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<Request>(payload, Json) ?? throw new InvalidDataException("요청을 해석할 수 없습니다.");
                if (request.Method == "__cancel")
                {
                    if (operations.TryGetValue(request.Id, out var running)) running.Cancel();
                    continue;
                }

                if (request.Id == 0 || request.Method is not { Length: > 0 and <= 96 })
                    throw new InvalidDataException("요청 식별자 또는 명령 이름이 올바르지 않습니다.");

                if (operations.Count >= MaximumActive)
                {
                    await WriteAsync(output, outputGate, new(request.Id, null, 0, "동시에 처리하는 작업이 너무 많습니다."), null)
                        .ConfigureAwait(false);
                    continue;
                }
                var operation = new Operation();
                if (!operations.TryAdd(request.Id, operation))
                {
                    operation.Dispose();
                    throw new InvalidDataException("동일한 요청 식별자가 이미 처리 중입니다.");
                }
                _ = Task.Run(() => ExecuteAsync(backend, request, operation, operations, output, outputGate));
            }
        }
        finally
        {
            var pending = operations.Values.ToArray();
            foreach (var operation in pending) operation.Cancel();
            await Task.WhenAll(pending.Select(operation => operation.Completion.Task)).ConfigureAwait(false);
        }
    }

    // 실제 오류를 요청에만 돌려주고 공유 출력 또는 다른 작업으로 전파하지 않습니다.
    private static async Task ExecuteAsync(DesktopBackend backend, Request request, Operation operation,
        ConcurrentDictionary<ulong, Operation> operations, Stream output, SemaphoreSlim outputGate)
    {
        try
        {
            try
            {
                var result = await backend.HandleAsync(request.Method, request.Args, operation.Source.Token).ConfigureAwait(false);
                var length = result.Binary?.Length ?? 0;
                if (length > MaximumBinary) throw new InvalidDataException("결과 바이트가 허용 범위를 초과했습니다.");
                await WriteAsync(output, outputGate, new(request.Id, result.Data, length, null), result.Binary).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                var message = error is OperationCanceledException ? "작업이 취소되었습니다." : error.Message;
                await WriteAsync(output, outputGate, new(request.Id, null, 0, message[..Math.Min(message.Length, 1024)]), null)
                    .ConfigureAwait(false);
            }
        }
        catch (IOException) { operation.Cancel(); }
        finally
        {
            operations.TryRemove(request.Id, out _);
            operation.Dispose();
            operation.Completion.TrySetResult();
        }
    }

    // 완전한 응답 헤더와 바이트를 중간에 다른 응답이 끼지 않게 기록합니다.
    private static async Task WriteAsync(Stream output, SemaphoreSlim gate, Reply reply, byte[]? bytes)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(reply, Json);
        if (json.Length > MaximumHeader) throw new InvalidDataException("응답 헤더가 허용 범위를 초과했습니다.");
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, json.Length);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await output.WriteAsync(prefix).ConfigureAwait(false);
            await output.WriteAsync(json).ConfigureAwait(false);
            if (bytes is { Length: > 0 }) await output.WriteAsync(bytes).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
