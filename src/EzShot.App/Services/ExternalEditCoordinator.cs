using EzShot.Core.Activation;
using Microsoft.UI.Dispatching;

namespace EzShot.App.Services;

public sealed class ExternalEditCoordinator : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<ExternalEditRequest, Task> _handler;
    private readonly Action<Exception> _reportError;
    private readonly ExternalEditQueue _queue;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _running;

    // 요청 처리를 UI 스레드에 고정하고 초기화 전에는 대기하도록 준비합니다.
    public ExternalEditCoordinator(DispatcherQueue dispatcher, Func<ExternalEditRequest, Task> handler,
        Action<Exception> reportError, int capacity = 16)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
        _queue = new ExternalEditQueue(capacity);
    }

    // UI 대기열의 접수 결과를 돌려주며 실제 파일 열기 완료와 구분합니다.
    public async Task<ExternalEditAcknowledgement> EnqueueAsync(ExternalEditRequest request)
    {
        var completion = new TaskCompletionSource<ExternalEditAcknowledgement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_cancellation.IsCancellationRequested) return new("unavailable", "앱이 종료 중입니다.");
        if (!_dispatcher.TryEnqueue(() =>
        {
            completion.TrySetResult(_queue.Enqueue(request));
            _ = DrainAsync();
        })) return new("unavailable", "편집 창이 요청을 받을 수 없습니다.");
        try { return await completion.Task.WaitAsync(_cancellation.Token); }
        catch (OperationCanceledException) { return new("unavailable", "앱이 종료 중입니다."); }
    }

    // 앱 초기화가 끝나면 먼저 도착한 요청부터 처리를 시작합니다.
    public void SetReady()
    {
        if (!_dispatcher.HasThreadAccess) throw new InvalidOperationException("UI 스레드에서 초기화해야 합니다.");
        _queue.IsReady = true;
        _ = DrainAsync();
    }

    // 파일 열기 실패를 보고하면서 다른 접수 요청을 순서대로 계속 처리합니다.
    private async Task DrainAsync()
    {
        if (_running) return;
        _running = true;
        try
        {
            while (!_cancellation.IsCancellationRequested && _queue.TryDequeue(out var request))
            {
                try { await _handler(request!); }
                catch (Exception ex) { _reportError(ex); }
                finally { _queue.Complete(request!); }
            }
        }
        finally { _running = false; }
    }

    // 종료 시 대기 요청을 취소하고 이후 실행을 차단합니다.
    public void Dispose()
    {
        if (_cancellation.IsCancellationRequested) return;
        _cancellation.Cancel();
        if (_dispatcher.HasThreadAccess) _queue.Close();
        else _dispatcher.TryEnqueue(_queue.Close);
    }
}
