using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

/// <summary>
/// Fixed-command, current-user/session maintenance channel. An acknowledgment
/// confirms preparation only: the installer must still observe process exit.
/// </summary>
public sealed class WindowsInstanceShutdown : IDisposable
{
    private static readonly byte[] QuitRequest = "quit"u8.ToArray();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private readonly NamedPipeServerStream _server;
    private readonly Func<CancellationToken, Task<bool>> _prepare;
    private readonly Action _complete;
    private readonly object _gate = new();
    private bool _disposed;
    public Task Completion { get; }

    public WindowsInstanceShutdown(Func<CancellationToken, Task<bool>> prepare, Action complete)
    {
        ArgumentNullException.ThrowIfNull(prepare); ArgumentNullException.ThrowIfNull(complete);
        _prepare = prepare; _complete = complete; _shutdownToken = _shutdown.Token;
        try
        {
            _server = new NamedPipeServerStream(GetPipeName(Environment.ProcessId), PipeDirection.InOut, 1,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 16, 16);
            Completion = Task.Run(ListenAsync);
        }
        catch { _shutdown.Dispose(); throw; }
    }

    public static string GetPipeName(int processId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var sid = user.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        return $"NebulaLauncher-Shutdown-{sid}-{process.SessionId}-{processId}";
    }

    public static async Task<bool> RequestShutdownAsync(int processId, string expectedExecutablePath,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedExecutablePath);
        if (!Path.IsPathFullyQualified(expectedExecutablePath)) throw new ArgumentException("An absolute executable path is required.", nameof(expectedExecutablePath));
        var expectedPath = Path.GetFullPath(expectedExecutablePath);
        var pipeName = GetPipeName(processId);
        var wait = timeout ?? TimeSpan.FromSeconds(30);
        if (wait <= TimeSpan.Zero || wait > TimeSpan.FromSeconds(30)) throw new ArgumentOutOfRangeException(nameof(timeout));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(wait);
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcessId) || serverProcessId != processId) return false;
            using var serverProcess = Process.GetProcessById(processId);
            using var currentProcess = Process.GetCurrentProcess();
            if (serverProcess.SessionId != currentProcess.SessionId ||
                !string.Equals(serverProcess.MainModule?.FileName, expectedPath, StringComparison.OrdinalIgnoreCase)) return false;
            deadline.Token.ThrowIfCancellationRequested();
            await pipe.WriteAsync(QuitRequest, deadline.Token).ConfigureAwait(false);
            var acknowledgment = new byte[2];
            if (await pipe.ReadAsync(acknowledgment, deadline.Token).ConfigureAwait(false) != 1 || !pipe.IsMessageComplete || acknowledgment[0] != 1) return false;
            await pipe.WriteAsync(new byte[] { 2 }, deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        { return false; }
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!_shutdownToken.IsCancellationRequested)
            {
                var prepared = false;
                try
                {
                    await _server.WaitForConnectionAsync(_shutdownToken).ConfigureAwait(false);
                    using var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
                    requestDeadline.CancelAfter(TimeSpan.FromMilliseconds(750));
                    var request = new byte[QuitRequest.Length + 1];
                    var count = await _server.ReadAsync(request, requestDeadline.Token).ConfigureAwait(false);
                    if (count == QuitRequest.Length && _server.IsMessageComplete && request.AsSpan(0, count).SequenceEqual(QuitRequest))
                    {
                        using var preparationDeadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
                        preparationDeadline.CancelAfter(TimeSpan.FromSeconds(25));
                        prepared = await _prepare(preparationDeadline.Token).WaitAsync(preparationDeadline.Token).ConfigureAwait(false);
                        if (!prepared)
                        {
                            await _server.WriteAsync(new byte[] { 0 }, _shutdownToken).ConfigureAwait(false);
                        }
                        else
                        {
                            using var acknowledgmentDeadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
                            acknowledgmentDeadline.CancelAfter(TimeSpan.FromMilliseconds(750));
                            await _server.WriteAsync(new byte[] { 1 }, acknowledgmentDeadline.Token).ConfigureAwait(false);
                            var confirmation = new byte[2];
                            await _server.ReadAsync(confirmation, acknowledgmentDeadline.Token).ConfigureAwait(false);
                            // Preparation has completed. Even if this caller disappears, finish
                            // the accepted normal exit rather than leave a half-closed instance.
                        }
                    }
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException) { }
                catch (Exception) { /* Preparation failure rejects maintenance, never force-terminates. */ }
                finally
                {
                    if (prepared && !_shutdownToken.IsCancellationRequested)
                    {
                        try { _complete(); } catch { }
                    }
                    try { if (_server.IsConnected) _server.Disconnect(); }
                    catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
                }
            }
        }
        catch (ObjectDisposedException) when (_shutdownToken.IsCancellationRequested) { }
        finally { _server.Dispose(); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _shutdown.Cancel(); _server.Dispose(); _shutdown.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
