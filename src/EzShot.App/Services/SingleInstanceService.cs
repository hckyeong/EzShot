using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using EzShot.Core.Activation;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;

namespace EzShot.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\EzShot.SingleInstance";
    private const string ShowCommand = "SHOW";
    private static readonly string PipeName = $"EzShot.SingleInstance.Activation.{WindowsIdentity.GetCurrent().User?.Value}.{Process.GetCurrentProcess().SessionId}";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _disposed;
    private bool _started;

    // 설치 제거 검사와 공유하는 기존 뮤텍스의 소유권을 보관합니다.
    private SingleInstanceService(Mutex mutex) => _mutex = mutex;

    // 현재 세션에서 기본 인스턴스 소유권을 획득합니다.
    public static SingleInstanceService? TryStartPrimaryInstance()
    {
        var mutex = new Mutex(false, MutexName);
        try { if (mutex.WaitOne(0)) return new SingleInstanceService(mutex); }
        catch (AbandonedMutexException) { return new SingleInstanceService(mutex); }
        mutex.Dispose();
        return null;
    }

    // 기존 공개 API를 유지하며 전달 실패를 호출자에게 알립니다.
    public static async Task RequestExistingInstanceActivationAsync()
    {
        var response = await SendAsync(ShowCommand);
        if (!response.IsAccepted) throw new IOException(response.Message);
    }

    // 동일 요청 식별자를 유지하여 응답 유실 시 안전하게 재전송합니다.
    public static Task<ExternalEditAcknowledgement> RequestExistingInstanceEditAsync(ExternalEditRequest request)
    {
        var validation = request.Validate();
        return validation.IsAccepted ? SendAsync(JsonSerializer.Serialize(request)) : Task.FromResult(validation);
    }

    // 사용자와 세션을 제한한 파이프에서 제한 시간 내 접수 확인을 받습니다.
    private static async Task<ExternalEditAcknowledgement> SendAsync(string message)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                using var timeout = new CancellationTokenSource(RequestTimeout);
                await pipe.ConnectAsync(timeout.Token);
                if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var serverSession) || serverSession != (uint)Process.GetCurrentProcess().SessionId)
                    throw new UnauthorizedAccessException("다른 세션의 서버에는 요청을 보내지 않습니다.");
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                await writer.WriteLineAsync(message.AsMemory(), timeout.Token);
                var response = await ExternalEditProtocol.ReadLineAsync(reader, timeout.Token);
                var acknowledgement = JsonSerializer.Deserialize<ExternalEditAcknowledgement>(response);
                if (acknowledgement is null) throw new InvalidDataException("접수 확인 응답이 비어 있습니다.");
                return acknowledgement;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or JsonException)
            {
                lastError = ex;
                if (attempt < 9) await Task.Delay(80);
            }
        }
        return await TryLegacyAsync(message) ?? new("unavailable", $"실행 중인 EzShot에 요청을 전달하지 못했습니다. {lastError?.Message}");
    }

    // 이전 설치본에는 창 활성화만 전달하고 외부 편집 지원 여부를 명시합니다.
    private static async Task<ExternalEditAcknowledgement?> TryLegacyAsync(string message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "EzShot.SingleInstance.Activation", PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await pipe.ConnectAsync(timeout.Token);
            if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var session) || session != (uint)Process.GetCurrentProcess().SessionId)
                return new("unavailable", "다른 세션의 EzShot에는 요청을 전달할 수 없습니다.");
            if (message != ShowCommand) return new("unsupported", "실행 중인 이전 버전의 EzShot을 종료한 뒤 다시 편집해 주세요.");
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(ShowCommand.AsMemory(), timeout.Token);
            return new("accepted", null);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 클라이언트에서도 연결한 서버의 실제 세션을 확인합니다.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint serverSessionId);
    // 기존 창 활성화 전용 호출의 호환성을 유지합니다.
    public void StartActivationServer(DispatcherQueue dispatcherQueue, Action activateExistingWindow) =>
        StartActivationServer(dispatcherQueue, activateExistingWindow,
            _ => Task.FromResult(new ExternalEditAcknowledgement("unsupported", "외부 편집이 초기화되지 않았습니다.")),
            ex => Trace.TraceError("인스턴스 요청 처리 실패: {0}", ex));

    // 접수 처리와 실제 편집 실행을 분리한 수신 서버를 한 번 시작합니다.
    public void StartActivationServer(DispatcherQueue dispatcherQueue, Action activateExistingWindow,
        Func<ExternalEditRequest, Task<ExternalEditAcknowledgement>> acceptRequest, Action<Exception> reportError)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(activateExistingWindow);
        ArgumentNullException.ThrowIfNull(acceptRequest);
        ArgumentNullException.ThrowIfNull(reportError);
        if (_started) throw new InvalidOperationException("인스턴스 수신 서버가 이미 시작되었습니다.");
        ObjectDisposedException.ThrowIf(_disposed, this);
        _started = true;
        _ = Task.Run(() => ListenAsync(dispatcherQueue, activateExistingWindow, acceptRequest, reportError));
    }

    // 잘못된 메시지는 거부하고 다음 연결을 받을 수 있도록 수신 루프를 유지합니다.
    private async Task ListenAsync(DispatcherQueue dispatcher, Action show,
        Func<ExternalEditRequest, Task<ExternalEditAcknowledgement>> accept, Action<Exception> reportError)
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_cancellation.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
                timeout.CancelAfter(RequestTimeout);
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var sessionId) ||
                    sessionId != (uint)Process.GetCurrentProcess().SessionId)
                    throw new UnauthorizedAccessException("다른 세션의 요청은 허용하지 않습니다.");
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var message = await ExternalEditProtocol.ReadLineAsync(reader, timeout.Token);
                ExternalEditAcknowledgement response;
                if (message == ShowCommand)
                {
                    response = dispatcher.TryEnqueue(() =>
                    {
                        try { show(); }
                        catch (Exception ex) { reportError(ex); }
                    }) ? new("accepted", null) : new("unavailable", "창을 활성화할 수 없습니다.");
                }
                else
                {
                    response = ExternalEditProtocol.Parse(message, out var request);
                    if (response.IsAccepted) response = await accept(request!).WaitAsync(timeout.Token);
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response).AsMemory(), timeout.Token);
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                reportError(ex);
                if (!_cancellation.IsCancellationRequested) await Task.Delay(80);
            }
            catch (Exception ex)
            {
                reportError(ex);
                return;
            }
        }
    }

    // 파이프 연결의 실제 클라이언트 세션을 확인합니다.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint clientSessionId);

    // 수신을 취소하고 기존 뮤텍스 소유권을 해제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancellation.Cancel();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
