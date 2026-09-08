namespace EzShot.App.Services;

/// <summary>취소된 COM 호출이 끝날 때까지 새 실행을 시작하지 않는 단일 MTA 작업자입니다.</summary>
internal sealed class ScrollCaptureResolverWorker
{
    private readonly object _gate = new();
    private PendingRequest? _pending;
    private bool _started;
    private long _generation;

    // 새 요청이 오면 대기 슬롯을 교체하며 호출 중인 작업은 같은 스레드에서 끝나게 둡니다.
    internal Task<ScrollCaptureTargetResolution> Enqueue(Func<long, ScrollCaptureTargetResolution> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PendingRequest request;
        lock (_gate)
        {
            request = new(operation, ++_generation, cancellationToken);
            _pending?.Completion.TrySetResult(new(null, "더 최근의 위치 확인 요청으로 대체되었습니다."));
            _pending = request;
            if (!_started)
            {
                var thread = new Thread(Run) { IsBackground = true, Name = "스크롤 본문 탐지" };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                _started = true;
            }
            Monitor.Pulse(_gate);
        }
        return request.Completion.Task.WaitAsync(cancellationToken);
    }

    // 하나의 실행이 실제로 종료된 뒤에만 최신 대기 요청을 가져와 지연 결과를 폐기합니다.
    private void Run()
    {
        while (true)
        {
            PendingRequest request;
            lock (_gate)
            {
                while (_pending is null)
                    Monitor.Wait(_gate);
                request = _pending;
                _pending = null;
            }

            try
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var result = request.Operation(request.Generation);
                lock (_gate)
                {
                    request.Completion.TrySetResult(request.Generation == _generation
                        ? result : new(null, "더 최근의 위치 확인 요청으로 대체되었습니다."));
                }
            }
            catch (OperationCanceledException)
            {
                request.Completion.TrySetCanceled(request.CancellationToken);
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
        }
    }

    /// <summary>관리형 값과 완료 신호만 가진 단일 대기 요청입니다.</summary>
    private sealed record PendingRequest(Func<long, ScrollCaptureTargetResolution> Operation,
        long Generation, CancellationToken CancellationToken)
    {
        internal TaskCompletionSource<ScrollCaptureTargetResolution> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
