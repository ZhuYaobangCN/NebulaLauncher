using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class ShellStaWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly object _lifetimeGate = new();
    private int _disposed;

    public ShellStaWorker()
    {
        var thread = new Thread(() =>
        {
            try { foreach (var operation in _queue.GetConsumingEnumerable()) operation(); }
            finally { lock (_lifetimeGate) _queue.Dispose(); }
        }) { IsBackground = true, Name = "Nebula Shell metadata" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> RunAsync<T>(Func<T> operation, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            lock (_lifetimeGate)
            {
                ObjectDisposedException.ThrowIf(_disposed != 0, this);
                _queue.Add(() =>
                {
                    var initialized = false;
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2));
                        initialized = true;
                        completion.SetResult(operation());
                    }
                    catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
                    catch (Exception exception) { completion.TrySetException(exception); }
                    finally { if (initialized) CoUninitialize(); }
                });
            }
        }
        catch (InvalidOperationException exception) { completion.TrySetException(exception); }
        return completion.Task;
    }

    public void Dispose()
    {
        lock (_lifetimeGate)
        {
            if (_disposed != 0) return;
            _disposed = 1;
            // The consumer must not dispose the queue while CompleteAdding is still returning.
            _queue.CompleteAdding();
        }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
