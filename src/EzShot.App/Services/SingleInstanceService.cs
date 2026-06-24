using System.IO.Pipes;
using Microsoft.UI.Dispatching;

namespace EzShot.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\EzShot.SingleInstance";
    private const string PipeName = "EzShot.SingleInstance.Activation";
    private const string ShowCommand = "SHOW";
    private static readonly TimeSpan ServerReadTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ClientRetryDelay = TimeSpan.FromMilliseconds(80);

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _disposed;
    private bool _ownsMutex = true;

    private SingleInstanceService(Mutex mutex)
    {
        _mutex = mutex;
    }

    public static SingleInstanceService? TryStartPrimaryInstance()
    {
        var mutex = new Mutex(false, MutexName);
        try
        {
            if (mutex.WaitOne(0))
            {
                return new SingleInstanceService(mutex);
            }
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstanceService(mutex);
        }

        mutex.Dispose();
        return null;
    }

    public static async Task RequestExistingInstanceActivationAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                await pipe.ConnectAsync(timeout.Token);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };
                await writer.WriteLineAsync(ShowCommand);
                return;
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(ClientRetryDelay);
            }
            catch (IOException)
            {
                await Task.Delay(ClientRetryDelay);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(ClientRetryDelay);
            }
        }
    }

    public void StartActivationServer(DispatcherQueue dispatcherQueue, Action activateExistingWindow)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(activateExistingWindow);

        _ = Task.Run(() => ListenForActivationRequestsAsync(dispatcherQueue, activateExistingWindow));
    }

    private async Task ListenForActivationRequestsAsync(
        DispatcherQueue dispatcherQueue,
        Action activateExistingWindow)
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync(_cancellation.Token);
                using var reader = new StreamReader(pipe);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
                readTimeout.CancelAfter(ServerReadTimeout);
                var command = await reader.ReadLineAsync(readTimeout.Token);

                if (string.Equals(command, ShowCommand, StringComparison.Ordinal))
                {
                    dispatcherQueue.TryEnqueue(() => activateExistingWindow());
                }
            }
            catch (OperationCanceledException)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    return;
                }
            }
            catch (IOException)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        _cancellation.Dispose();

        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
            _ownsMutex = false;
        }

        _mutex.Dispose();
    }
}
