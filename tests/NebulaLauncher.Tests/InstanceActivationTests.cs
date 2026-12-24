using System.IO.Pipes;
using System.Text;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class InstanceActivationTests
{
    [Fact]
    public void IdentityPreservesExistingMutexFormulaAndSeparatesDataRootsAndModes()
    {
        Assert.Equal("4AE034619E0409E3", WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Profile", false));
        Assert.Equal(WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Profile", false),
            WindowsInstanceActivation.CreateIdentity(@"c:\nebula\profile", false));
        Assert.NotEqual(WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Profile", false),
            WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Profile", true));
        Assert.NotEqual(WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Profile", false),
            WindowsInstanceActivation.CreateIdentity(@"C:\Nebula\Other", false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative-name")]
    [InlineData("0123456789ABCDEF00")]
    [InlineData("0123456789ABCDE/")]
    [InlineData("0123456789ABCDEG")]
    public void ArbitraryPipeNamesAreRejected(string identity) =>
        Assert.ThrowsAny<ArgumentException>(() => WindowsInstanceActivation.GetPipeName(identity));

    [Fact]
    public void PipeNameSeparatesSessionsAndUsersAndCanonicalizesIdentity()
    {
        var identity = NewIdentity();
        var pipeName = WindowsInstanceActivation.GetPipeName(identity);
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Contains(user.User!.Value, pipeName);
        Assert.Contains($"-{process.SessionId}-", pipeName);
        Assert.EndsWith(identity, pipeName);
        Assert.Equal(pipeName, WindowsInstanceActivation.GetPipeName(identity.ToLowerInvariant()));
    }

    [Fact]
    public async Task RequestDuringStartupIsRetainedBeforeSubscriberOrUiExists()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
        Assert.False(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task ForegroundGrantUsesActualPipeOwnerAndIsNeverTakenFromPayload()
    {
        var identity = NewIdentity();
        using var server = CreateRawServer(identity);
        var grants = new List<int>();
        var clientRequest = WindowsInstanceActivation.RequestActivationAsync(identity,
            allowForeground: processId => grants.Add(processId));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await server.WaitForConnectionAsync(timeout.Token);
        var request = new byte[16];
        var count = await server.ReadAsync(request, timeout.Token);
        Assert.Equal("show", Encoding.ASCII.GetString(request, 0, count));
        // A fake responder cannot grant a PID encoded in an acknowledgment.
        await server.WriteAsync(new byte[] { 1 }.Concat("424242"u8.ToArray()).ToArray(), timeout.Token);
        Assert.False(await clientRequest);
        Assert.Equal(Environment.ProcessId, Assert.Single(grants));
        Assert.DoesNotContain(424242, grants);
    }

    [Fact]
    public async Task ForegroundPermissionFailureDoesNotPreventOpeningRequest()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        Assert.True(await WindowsInstanceActivation.RequestActivationAsync(identity,
            allowForeground: _ => throw new InvalidOperationException("Fixture permission denied.")));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task ConcurrentRepeatRequestsCoalesceAndListenerRemainsAvailableAfterConsumption()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        var notifications = 0;
        listener.ActivationRequested += () => Interlocked.Increment(ref notifications);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RequestAsync(identity)));
        Assert.All(results, result => Assert.True(result));
        Assert.Equal(8, notifications);
        Assert.True(listener.TryConsumePendingActivation());
        Assert.False(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task SubscriberFailureDoesNotKillListenerOrLoseRetainedRequest()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        listener.ActivationRequested += () => throw new InvalidOperationException("Fixture dispatch unavailable.");
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task ConsumptionDuringNotificationDoesNotConsumeTheFollowingRequest()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        var count = 0;
        var consumedDuringNotification = false;
        listener.ActivationRequested += () =>
        {
            if (Interlocked.Increment(ref count) == 1)
                consumedDuringNotification = listener.TryConsumePendingActivation();
        };
        Assert.True(await RequestAsync(identity));
        Assert.True(consumedDuringNotification);
        Assert.False(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
        Assert.False(listener.TryConsumePendingActivation());
    }

    [Theory]
    [InlineData("SHOW")]
    [InlineData("show!")]
    [InlineData("sh")]
    [InlineData("show\n")]
    [InlineData("show show")]
    public async Task InvalidOrOversizedMessageCannotTriggerAndDoesNotDisableLaterRequests(string message)
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        Assert.False(await RawRequestAsync(identity, Encoding.ASCII.GetBytes(message)));
        Assert.False(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task SeparatePacketsCannotBeJoinedIntoAValidCommand()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        Assert.False(await RawRequestAsync(identity, "sh"u8.ToArray(), "ow"u8.ToArray()));
        Assert.False(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task AcceptedReplyRemainsReadableUntilTheClientConfirmsReceipt()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        using var client = new NamedPipeClientStream(".", WindowsInstanceActivation.GetPipeName(identity),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await client.ConnectAsync(timeout.Token);
        client.ReadMode = PipeTransmissionMode.Message;
        await client.WriteAsync("show"u8.ToArray(), timeout.Token);
        // A scheduled client continuation can be delayed after the server's write.
        // Disconnect must not discard its still-unread acknowledgment in that gap.
        await Task.Delay(100, timeout.Token);
        var acknowledgment = new byte[2];
        Assert.Equal(1, await client.ReadAsync(acknowledgment, timeout.Token));
        Assert.True(client.IsMessageComplete);
        Assert.Equal(1, acknowledgment[0]);
        await client.WriteAsync(new byte[] { 2 }, timeout.Token);
        Assert.True(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task ClientThatReadsTheReplyButWithholdsConfirmationCannotBlockLaterRequests()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        using var stalled = new NamedPipeClientStream(".", WindowsInstanceActivation.GetPipeName(identity),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await stalled.ConnectAsync(timeout.Token);
        await stalled.WriteAsync("show"u8.ToArray(), timeout.Token);
        var acknowledgment = new byte[1];
        Assert.Equal(1, await stalled.ReadAsync(acknowledgment, timeout.Token));
        Assert.Equal(1, acknowledgment[0]);
        Assert.True(listener.TryConsumePendingActivation());
        Assert.True(await RequestAsync(identity));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task IncompleteClientIsTimedOutAndCannotBlockAValidClientIndefinitely()
    {
        var identity = NewIdentity();
        using var listener = new WindowsInstanceActivation(identity);
        using var stalled = new NamedPipeClientStream(".", WindowsInstanceActivation.GetPipeName(identity),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await stalled.ConnectAsync(timeout.Token);
        Assert.True(await WindowsInstanceActivation.RequestActivationAsync(identity,
            timeout: TimeSpan.FromSeconds(3), allowForeground: _ => { }));
        Assert.True(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task ClientCancellationAndUnavailableOldVersionReturnWithoutAnyActivation()
    {
        var identity = NewIdentity();
        using var cancellation = new CancellationTokenSource();
        var grants = 0;
        cancellation.Cancel();
        Assert.False(await WindowsInstanceActivation.RequestActivationAsync(identity, cancellation.Token,
            allowForeground: _ => Interlocked.Increment(ref grants)));
        Assert.False(await WindowsInstanceActivation.RequestActivationAsync(identity,
            timeout: TimeSpan.FromMilliseconds(60),
            allowForeground: _ => Interlocked.Increment(ref grants)));
        Assert.Equal(0, grants);
    }

    [Fact]
    public async Task ConnectedResponderWithoutAcknowledgmentHonorsClientDeadline()
    {
        var identity = NewIdentity();
        using var server = CreateRawServer(identity);
        var request = WindowsInstanceActivation.RequestActivationAsync(identity,
            timeout: TimeSpan.FromMilliseconds(150), allowForeground: _ => { });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await server.WaitForConnectionAsync(timeout.Token);
        Assert.False(await request.WaitAsync(timeout.Token));
    }

    [Fact]
    public async Task DifferentIdentityCannotReachAnExistingListener()
    {
        using var listener = new WindowsInstanceActivation(NewIdentity());
        Assert.False(await WindowsInstanceActivation.RequestActivationAsync(NewIdentity(),
            timeout: TimeSpan.FromMilliseconds(60), allowForeground: _ => { }));
        Assert.False(listener.TryConsumePendingActivation());
    }

    [Fact]
    public async Task DisposalCancelsIdleListenerAndAllowsTheIdentityToBeReused()
    {
        var identity = NewIdentity();
        var listener = new WindowsInstanceActivation(identity);
        listener.Dispose();
        listener.Dispose();
        await listener.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(listener.TryConsumePendingActivation());
        using var replacement = new WindowsInstanceActivation(identity);
        Assert.True(await RequestAsync(identity));
        Assert.True(replacement.TryConsumePendingActivation());
    }

    [Fact]
    public async Task DisposalCancelsConnectedReadAndClearsPendingWithoutWaitingForClient()
    {
        var identity = NewIdentity();
        var listener = new WindowsInstanceActivation(identity);
        Assert.True(await RequestAsync(identity));
        using var stalled = new NamedPipeClientStream(".", WindowsInstanceActivation.GetPipeName(identity),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await stalled.ConnectAsync(timeout.Token);
        listener.Dispose();
        await listener.Completion.WaitAsync(timeout.Token);
        Assert.False(listener.TryConsumePendingActivation());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(31000)]
    public async Task InvalidDeadlineIsRejectedBeforeConnecting(int milliseconds) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => WindowsInstanceActivation.RequestActivationAsync(NewIdentity(),
            timeout: TimeSpan.FromMilliseconds(milliseconds), allowForeground: _ => { }));

    private static string NewIdentity() => Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();

    private static Task<bool> RequestAsync(string identity) => WindowsInstanceActivation.RequestActivationAsync(identity,
        timeout: TimeSpan.FromSeconds(3), allowForeground: _ => { });

    private static NamedPipeServerStream CreateRawServer(string identity) => new(WindowsInstanceActivation.GetPipeName(identity),
        PipeDirection.InOut, 1, PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 16, 16);

    private static async Task<bool> RawRequestAsync(string identity, byte[] message, byte[]? followingMessage = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var client = new NamedPipeClientStream(".", WindowsInstanceActivation.GetPipeName(identity),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(timeout.Token);
            await client.WriteAsync(message, timeout.Token);
            if (followingMessage is not null) await client.WriteAsync(followingMessage, timeout.Token);
            var acknowledgment = new byte[1];
            return await client.ReadAsync(acknowledgment, timeout.Token) == 1 && acknowledgment[0] == 1;
        }
        catch (IOException) { return false; }
        catch (OperationCanceledException) { return false; }
    }
}
