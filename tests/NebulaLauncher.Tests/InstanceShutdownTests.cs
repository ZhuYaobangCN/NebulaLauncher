using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class InstanceShutdownTests
{
    [Fact]
    public void PipeIdentityIsCurrentUserSessionAndPidSpecific()
    {
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var name = WindowsInstanceShutdown.GetPipeName(Environment.ProcessId);
        Assert.Contains(user.User!.Value, name); Assert.EndsWith($"-{process.SessionId}-{Environment.ProcessId}", name);
        Assert.NotEqual(name, WindowsInstanceShutdown.GetPipeName(Environment.ProcessId + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsInstanceShutdown.GetPipeName(0));
    }

    [Fact]
    public async Task ExpectedExecutableMustMatchTheRealPipeServerBeforeQuitIsSent()
    {
        var prepares = 0;
        using var listener = new WindowsInstanceShutdown(_ => { prepares++; return Task.FromResult(true); }, () => { });
        Assert.False(await WindowsInstanceShutdown.RequestShutdownAsync(Environment.ProcessId,
            Path.Combine(Path.GetTempPath(), "wrong", "NebulaLauncher.App.exe"), timeout: TimeSpan.FromSeconds(2)));
        Assert.Equal(0, prepares);
    }

    [Fact]
    public async Task PreparationAndCompletionAreSeparateAndNoProcessIsActuallyTerminated()
    {
        var preparation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new WindowsInstanceShutdown(_ => { begun.SetResult(); return preparation.Task; }, () => completed.TrySetResult());
        var request = RequestAsync();
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(request.IsCompleted); Assert.False(completed.Task.IsCompleted);
        preparation.SetResult(true);
        Assert.True(await request);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(Process.GetCurrentProcess().HasExited);
    }

    [Fact]
    public async Task RefusedAndFailedPreparationNeverCompletesAndAllowsLaterRetry()
    {
        var calls = 0; var completes = 0;
        using var listener = new WindowsInstanceShutdown(_ => ++calls switch
        {
            1 => Task.FromResult(false),
            2 => Task.FromException<bool>(new IOException("fixture save refused")),
            _ => Task.FromResult(true)
        }, () => Interlocked.Increment(ref completes));
        Assert.False(await RequestAsync()); Assert.False(await RequestAsync()); Assert.Equal(0, completes);
        Assert.True(await RequestAsync());
        await WaitForAsync(() => Volatile.Read(ref completes) == 1);
    }

    [Theory]
    [InlineData("QUIT")]
    [InlineData("quit!")]
    [InlineData("qui")]
    [InlineData("quit\n")]
    [InlineData("quit arbitrary-path")]
    public async Task MalformedCommandsDoNotPrepareAndDoNotDisableTheListener(string text)
    {
        var calls = 0;
        using var listener = new WindowsInstanceShutdown(_ => { calls++; return Task.FromResult(false); }, () => { });
        using (var client = new NamedPipeClientStream(".", WindowsInstanceShutdown.GetPipeName(Environment.ProcessId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.ConnectAsync(cancellation.Token); await client.WriteAsync(Encoding.ASCII.GetBytes(text), cancellation.Token);
        }
        Assert.False(await RequestAsync()); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RequestUsesNativeServerPidAndRejectsAnotherProcessIdentity()
    {
        var wrongPid = Environment.ProcessId + 100000;
        using var server = new NamedPipeServerStream(WindowsInstanceShutdown.GetPipeName(wrongPid), PipeDirection.InOut, 1,
            PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var request = WindowsInstanceShutdown.RequestShutdownAsync(wrongPid, Environment.ProcessPath!, timeout: TimeSpan.FromSeconds(2));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await server.WaitForConnectionAsync(cancellation.Token);
        Assert.False(await request);
    }

    [Fact]
    public async Task DisposalCancelsStalledClientAndReleasesTheOwnedPipe()
    {
        var listener = new WindowsInstanceShutdown(_ => Task.FromResult(true), () => { });
        using var stalled = new NamedPipeClientStream(".", WindowsInstanceShutdown.GetPipeName(Environment.ProcessId), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await stalled.ConnectAsync(timeout.Token); listener.Dispose();
        await listener.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        using var replacement = new WindowsInstanceShutdown(_ => Task.FromResult(false), () => { });
        Assert.False(await RequestAsync());
    }

    private static Task<bool> RequestAsync() => WindowsInstanceShutdown.RequestShutdownAsync(Environment.ProcessId,
        Environment.ProcessPath!, timeout: TimeSpan.FromSeconds(4));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }
}
