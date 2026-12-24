using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

/// <summary>
/// A current-user, current-session channel for reopening an existing launcher.
/// The owning application must acquire its single-instance mutex first.
/// Notifications run on the pipe worker; they do not access windows or input.
/// </summary>
public sealed class WindowsInstanceActivation : IDisposable
{
    private static readonly byte[] ShowRequest = "show"u8.ToArray();
    private const byte AcceptedResponse = 1;
    private const byte ReceivedConfirmation = 2;
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ClientMessageTimeout = TimeSpan.FromMilliseconds(750);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private readonly string _pipeName;
    private NamedPipeServerStream? _activeServer;
    private int _pending;
    private bool _disposed;

    /// <summary>Raised after a valid show request is retained; dispatch to the UI if needed.</summary>
    public event Action? ActivationRequested;

    /// <summary>Completes after cancellation has released the listener and any active connection.</summary>
    public Task Completion { get; }

    public WindowsInstanceActivation(string identity)
    {
        _pipeName = GetPipeName(identity);
        _shutdownToken = _shutdown.Token;
        try
        {
            // Create the first pipe before returning, rather than racing a second startup
            // against a scheduled worker. Requests during scanning remain pending.
            var firstServer = CreateServer();
            Completion = Task.Run(() => ListenAsync(firstServer));
        }
        catch
        {
            _shutdown.Dispose();
            throw;
        }
    }

    /// <summary>Preserves the existing mutex identity: normalized data directory plus demo mode.</summary>
    public static string CreateIdentity(string dataRoot, bool isDemo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataRoot.ToUpperInvariant() + isDemo)))[..16];
    }

    /// <summary>The pipe also isolates Windows users and interactive sessions.</summary>
    public static string GetPipeName(string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        if (identity.Length != 16 || identity.Any(character => !char.IsAsciiHexDigit(character)))
            throw new ArgumentException("Instance identity must be exactly 16 hexadecimal characters.", nameof(identity));
        using var user = WindowsIdentity.GetCurrent();
        var userIdentity = user.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        using var process = Process.GetCurrentProcess();
        return $"NebulaLauncher-Activate-{userIdentity}-{process.SessionId}-{identity.ToUpperInvariant()}";
    }

    /// <summary>
    /// Coalesces repeated requests into one opening. Do not consume until startup is ready.
    /// A locked/shutting-down UI may consume and discard the request without reopening later.
    /// </summary>
    public bool TryConsumePendingActivation() => Interlocked.Exchange(ref _pending, 0) != 0;

    /// <summary>
    /// Requests opening, with a bounded connect/write/acknowledgment wait. Unavailable,
    /// old-version, canceled or malformed responders return false without a duplicate warning.
    /// Foreground permission is best effort and applies only to the server PID obtained
    /// from Windows for the authenticated pipe handle, never a PID from message content.
    /// </summary>
    public static async Task<bool> RequestActivationAsync(string identity, CancellationToken cancellationToken = default,
        TimeSpan? timeout = null, Action<int>? allowForeground = null)
    {
        var pipeName = GetPipeName(identity);
        var wait = timeout ?? DefaultRequestTimeout;
        if (wait <= TimeSpan.Zero || wait > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(wait);
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            pipe.ReadMode = PipeTransmissionMode.Message;
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcessId) &&
                serverProcessId is > 0 and <= int.MaxValue)
            {
                try
                {
                    if (allowForeground is not null) allowForeground((int)serverProcessId);
                    else AllowSetForegroundWindow(serverProcessId);
                }
                catch
                {
                    // Focus entitlement is optional; it must not suppress an otherwise valid request.
                }
            }
            await pipe.WriteAsync(ShowRequest, deadline.Token).ConfigureAwait(false);
            var acknowledgment = new byte[2];
            if (await pipe.ReadAsync(acknowledgment, deadline.Token).ConfigureAwait(false) != 1 ||
                !pipe.IsMessageComplete || acknowledgment[0] != AcceptedResponse) return false;
            // Disconnect discards unread Windows pipe buffers. Confirm that the reply
            // was read so the server cannot tear down a successful exchange too early.
            await pipe.WriteAsync(new byte[] { ReceivedConfirmation }, deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private NamedPipeServerStream CreateServer()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                16, 16);
            _activeServer = server;
            return server;
        }
    }

    private async Task ListenAsync(NamedPipeServerStream firstServer)
    {
        var server = firstServer;
        try
        {
            while (!_shutdownToken.IsCancellationRequested)
            {
                try
                {
                    await server.WaitForConnectionAsync(_shutdownToken).ConfigureAwait(false);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
                    deadline.CancelAfter(ClientMessageTimeout);
                    // The protocol is exactly one four-byte message. The extra byte and
                    // message boundary reject long, truncated and multi-part commands.
                    var request = new byte[ShowRequest.Length + 1];
                    var count = await server.ReadAsync(request, deadline.Token).ConfigureAwait(false);
                    if (count == ShowRequest.Length && server.IsMessageComplete &&
                        request.AsSpan(0, count).SequenceEqual(ShowRequest))
                    {
                        var retained = false;
                        lock (_gate)
                        {
                            if (!_disposed)
                            {
                                Interlocked.Exchange(ref _pending, 1);
                                retained = true;
                            }
                        }
                        if (retained)
                        {
                            try { ActivationRequested?.Invoke(); }
                            catch { /* A subscriber failure must not terminate the listener. */ }
                            await server.WriteAsync(new byte[] { AcceptedResponse }, deadline.Token).ConfigureAwait(false);
                            // Keep this connection until the client has consumed its
                            // acknowledgment. The same deadline bounds a stalled peer.
                            var confirmation = new byte[2];
                            await server.ReadAsync(confirmation, deadline.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (ObjectDisposedException) when (_shutdownToken.IsCancellationRequested) { }
                if (_shutdownToken.IsCancellationRequested) break;
                try
                {
                    if (server.IsConnected) server.Disconnect();
                }
                catch (IOException) { }
                catch (ObjectDisposedException) when (_shutdownToken.IsCancellationRequested) { }
            }
        }
        catch (ObjectDisposedException) when (_shutdownToken.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeServer, server)) _activeServer = null;
            }
            server.Dispose();
            // The CTS belongs to Dispose, so an unexpected listener failure does not
            // make later application exit throw while canceling its owned resources.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _shutdown.Cancel();
            _activeServer?.Dispose();
            _activeServer = null;
            Interlocked.Exchange(ref _pending, 0);
            _shutdown.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
