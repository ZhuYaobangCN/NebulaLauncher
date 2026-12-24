using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class ShellWorkerLifetimeTests
{
    [Fact]
    public async Task DisposalDrainsQueuedMetadataAndRejectsNewWork()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var worker = new ShellStaWorker();
        var first = worker.RunAsync(() => { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); return 1; });
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var second = worker.RunAsync(() => 2);
        worker.Dispose(); worker.Dispose();
        release.Set();
        Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => worker.RunAsync(() => 3));
    }

    [Fact]
    public async Task RepeatedFastCompletionAndConcurrentDisposalAreSafe()
    {
        for (var iteration = 0; iteration < 100; iteration++)
        {
            using var worker = new ShellStaWorker();
            Assert.Equal(iteration, await worker.RunAsync(() => iteration));
            await Task.WhenAll(Task.Run(worker.Dispose), Task.Run(worker.Dispose));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => worker.RunAsync(() => 0));
        }
    }
}
