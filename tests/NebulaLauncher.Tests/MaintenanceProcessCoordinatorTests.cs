using NebulaLauncher.Infrastructure.Windows.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class MaintenanceProcessCoordinatorTests
{
    private const string Executable = @"C:\Nebula-Fixture\NebulaLauncher.App.exe";
    private static InstallationProcess Instance(int pid = 101, long created = 1, string sid = "S-1-fixture", int session = 3) =>
        new(pid, created, Executable, sid, session);

    [Fact]
    public async Task AcknowledgmentDoesNotReplaceWaitingForActualExitAndFinalSnapshot()
    {
        var fixture = new ProcessFixture { Items = [Instance()] };
        fixture.Request = (_, _, _) => Task.FromResult(true);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Wait = async (_, cancellation) => { waiting.SetResult(); await exited.Task.WaitAsync(cancellation); fixture.Items = []; };
        var coordinator = new MaintenanceProcessCoordinator(fixture);
        var task = coordinator.PrepareAsync(Executable, timeout: TimeSpan.FromSeconds(3));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(task.IsCompleted); Assert.False(coordinator.CheckEmpty(Executable).Success);
        exited.SetResult(); Assert.True((await task).Success);
        Assert.Equal(1, fixture.Requests); Assert.Equal(1, fixture.Waits); Assert.True(fixture.Snapshots >= 3);
    }

    [Theory]
    [InlineData("S-1-other", 3)]
    [InlineData("S-1-fixture", 4)]
    public async Task OtherUsersOrSessionsRejectBeforeRequestingEvenAnOwnedInstance(string sid, int session)
    {
        var fixture = new ProcessFixture { Items = [Instance(), Instance(202, sid: sid, session: session)] };
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable);
        Assert.False(result.Success); Assert.Equal(0, fixture.Requests); Assert.Equal(0, fixture.Waits);
        Assert.Contains("其他用户", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task UnknownSameNameProcessFailsClosedInsteadOfAppearingEmpty()
    {
        var fixture = new ProcessFixture { Complete = false, Items = [] };
        var coordinator = new MaintenanceProcessCoordinator(fixture);
        Assert.False(coordinator.CheckEmpty(Executable).Success);
        Assert.False((await coordinator.PrepareAsync(Executable)).Success); Assert.Equal(0, fixture.Requests);
    }

    [Theory]
    [InlineData(202, 1)]
    [InlineData(101, 2)]
    public async Task NewInstanceOrReusedPidAfterExitStopsMaintenance(int pid, long created)
    {
        var fixture = new ProcessFixture { Items = [Instance()] };
        fixture.Wait = (_, _) => { fixture.Items = [Instance(pid, created)]; return Task.CompletedTask; };
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable);
        Assert.False(result.Success); Assert.Equal(1, fixture.Requests); Assert.Equal(1, fixture.Waits);
        Assert.Contains("新的", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task BusyInstanceCanRejectThenPrepareWithinOneSharedDeadline()
    {
        var fixture = new ProcessFixture { Items = [Instance()] };
        fixture.Request = (_, _, _) => Task.FromResult(fixture.Requests > 1);
        fixture.Wait = (_, _) => { fixture.Items = []; return Task.CompletedTask; };
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable, timeout: TimeSpan.FromSeconds(2));
        Assert.True(result.Success); Assert.Equal(2, fixture.Requests); Assert.Equal(1, fixture.Waits);
        Assert.True(fixture.Timeouts[1] < fixture.Timeouts[0]);
    }

    [Fact]
    public async Task PreparedInstanceThatDoesNotExitTimesOutWithoutAnyForcedTermination()
    {
        var fixture = new ProcessFixture { Items = [Instance()] };
        fixture.Wait = (_, cancellation) => Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable, timeout: TimeSpan.FromMilliseconds(100));
        Assert.False(result.Success); Assert.Contains("超时", Assert.Single(result.Warnings));
        Assert.Single(fixture.Items); Assert.Equal(1, fixture.Requests);
    }

    [Fact]
    public async Task AWaitImplementationIgnoringCancellationStillCannotExceedTheTotalDeadline()
    {
        var fixture = new ProcessFixture { Items = [Instance()] };
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Wait = (_, _) => stalled.Task;
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable, timeout: TimeSpan.FromMilliseconds(100))
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(result.Success); Assert.Equal(1, fixture.Waits); Assert.Single(fixture.Items);
        stalled.SetResult();
    }

    [Fact]
    public async Task CancellationCannotConfirmExitOrRequestAnotherInstance()
    {
        var fixture = new ProcessFixture { Items = [Instance(), Instance(202)] };
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var result = await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable, canceled.Token);
        Assert.False(result.Success); Assert.Equal(0, fixture.Requests); Assert.Equal(0, fixture.Waits);
    }

    [Fact]
    public async Task MultipleDataRootInstancesAtSameExecutableAreAllWaitedBeforeSuccess()
    {
        var fixture = new ProcessFixture { Items = [Instance(), Instance(202)] };
        fixture.Wait = (instance, _) => { fixture.Items = fixture.Items.Where(p => p.ProcessId != instance.ProcessId).ToArray(); return Task.CompletedTask; };
        Assert.True((await new MaintenanceProcessCoordinator(fixture).PrepareAsync(Executable)).Success);
        Assert.Equal(2, fixture.Requests); Assert.Equal(2, fixture.Waits);
    }

    private sealed class ProcessFixture : IInstallationProcesses
    {
        public string CurrentUserSid => "S-1-fixture";
        public int CurrentSessionId => 3;
        public IReadOnlyList<InstallationProcess> Items { get; set; } = [];
        public bool Complete { get; set; } = true;
        public int Requests { get; private set; }
        public int Waits { get; private set; }
        public int Snapshots { get; private set; }
        public List<TimeSpan> Timeouts { get; } = [];
        public Func<InstallationProcess, TimeSpan, CancellationToken, Task<bool>> Request { get; set; } = (_, _, _) => Task.FromResult(true);
        public Func<InstallationProcess, CancellationToken, Task> Wait { get; set; } = (_, _) => Task.CompletedTask;
        public InstallationProcessSnapshot Snapshot(string executablePath) { Snapshots++; return new(Items, Complete, Complete ? [] : ["fixture inaccessible process"]); }
        public Task<bool> RequestShutdownAsync(InstallationProcess process, TimeSpan timeout, CancellationToken cancellationToken)
        { Requests++; Timeouts.Add(timeout); return Request(process, timeout, cancellationToken); }
        public Task WaitForExitAsync(InstallationProcess process, CancellationToken cancellationToken)
        { Waits++; return Wait(process, cancellationToken); }
    }
}
