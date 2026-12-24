using NebulaLauncher.Application.Lifecycle;

namespace NebulaLauncher.Tests;

public sealed class LauncherExitPreparationTests
{
    [Fact]
    public async Task PreparationReleasesInputBeforeDrainingSavesAndRestoresDisplayBeforeConfirmation()
    {
        var order = new List<string>();
        var preparation = new LauncherExitPreparation(() => true, () => order.Add("pause"), () => order.Add("release"),
            _ => { order.Add("drain"); return Task.CompletedTask; }, () => { order.Add("restore"); return true; },
            () => order.Add("resume"), _ => order.Add("report"));
        Assert.True(await preparation.PrepareAsync());
        Assert.True(preparation.IsPrepared);
        Assert.Equal(["pause", "release", "drain", "restore"], order);
        Assert.True(await preparation.PrepareAsync());
        Assert.Equal(4, order.Count);
    }

    [Fact]
    public async Task BusyOrAlreadyCanceledRequestsDoNotTouchInputOrPersistence()
    {
        var calls = 0;
        var preparation = new LauncherExitPreparation(() => false, () => calls++, () => calls++,
            _ => { calls++; return Task.CompletedTask; }, () => { calls++; return true; }, () => calls++, _ => calls++);
        Assert.False(await preparation.PrepareAsync());
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.False(await preparation.PrepareAsync(canceled.Token));
        Assert.Equal(0, calls); Assert.False(preparation.IsPrepared);
    }

    [Fact]
    public async Task SavesMustCompleteBeforePreparedAndConcurrentRequestIsRejected()
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var preparation = new LauncherExitPreparation(() => true, () => calls++, () => calls++,
            _ => save.Task, () => { calls++; return true; }, () => calls++, _ => calls++);
        var pending = preparation.PrepareAsync();
        Assert.False(preparation.IsPrepared);
        Assert.False(await preparation.PrepareAsync());
        Assert.Equal(2, calls);
        save.SetResult();
        Assert.True(await pending); Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistenceFailureOrFailedRestorationRejectsAndResumes(bool saveFails)
    {
        var resumed = 0; var reports = new List<string>(); var restored = 0;
        var preparation = new LauncherExitPreparation(() => true, () => { }, () => { },
            _ => saveFails ? Task.FromException(new IOException("fixture save refused")) : Task.CompletedTask,
            () => { restored++; return false; }, () => resumed++, reports.Add);
        Assert.False(await preparation.PrepareAsync());
        Assert.False(preparation.IsPrepared); Assert.Equal(1, resumed); Assert.Single(reports);
        Assert.Equal(saveFails ? 0 : 1, restored);
    }

    [Fact]
    public async Task CancellationAfterDelayedSaveCannotPrepareOrRestoreAndAllowsRetry()
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = 0; var restore = 0;
        var preparation = new LauncherExitPreparation(() => true, () => { }, () => { }, _ => save.Task,
            () => { restore++; return true; }, () => resumed++, _ => { });
        using var cancellation = new CancellationTokenSource();
        var pending = preparation.PrepareAsync(cancellation.Token);
        cancellation.Cancel(); save.SetResult();
        Assert.False(await pending); Assert.Equal(1, resumed); Assert.Equal(0, restore);
        Assert.False(preparation.IsPrepared);
        Assert.True(await preparation.PrepareAsync()); Assert.Equal(1, restore);
    }

    [Fact]
    public async Task InputReleaseFailureNeverDrainsOrConfirms()
    {
        var drained = false; var resumed = false;
        var preparation = new LauncherExitPreparation(() => true, () => { }, () => throw new IOException("fixture hook cleanup failed"),
            _ => { drained = true; return Task.CompletedTask; }, () => true, () => resumed = true, _ => { });
        Assert.False(await preparation.PrepareAsync()); Assert.False(drained); Assert.True(resumed);
    }
}
