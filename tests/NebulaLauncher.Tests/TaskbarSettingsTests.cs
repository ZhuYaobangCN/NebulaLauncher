using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class TaskbarSettingsTests
{
    [Fact]
    public void DemoWithoutServiceNeverEnablesPinning()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        Assert.False(model.CanConfigureTaskbar); Assert.False(model.CanRequestTaskbarPin);
        Assert.Contains("演示模式", model.TaskbarPinStatus);
    }

    [Fact]
    public async Task ExplicitPinUpdatesStatusAndAlreadyPinnedCannotRequestAgain()
    {
        var service = new Fixture(); var model = Open(service);
        Assert.Equal(1, service.Reads); Assert.Equal(0, service.Pins); Assert.True(model.CanRequestTaskbarPin);
        service.PinResult = new(TaskbarPinState.Pinned, "fixture pinned");
        Assert.Equal(TaskbarPinState.Pinned, (await model.RequestTaskbarPinAsync())!.State);
        Assert.Equal(1, service.Pins); Assert.True(model.IsSettingsOpen);
        Assert.False(model.CanRequestTaskbarPin); Assert.Null(await model.RequestTaskbarPinAsync());
        Assert.Equal("已固定到任务栏", model.TaskbarPinActionLabel);
    }

    [Fact]
    public async Task DeclinedConfirmationNeverCreatesManualEntry()
    {
        var service = new Fixture { PinResult = new(TaskbarPinState.Declined, "fixture declined") };
        var model = Open(service);
        Assert.Equal(TaskbarPinState.Declined, (await model.RequestTaskbarPinAsync())!.State);
        Assert.Equal(0, service.ManualEntries); Assert.Equal("fixture declined", model.TaskbarPinStatus);
        Assert.True(model.IsSettingsOpen); Assert.True(model.CanRequestTaskbarPin);
    }

    [Fact]
    public async Task ManualPreparationIsExplicitAndDoesNotInvokePin()
    {
        var service = new Fixture(); var model = Open(service);
        var result = await model.CreateTaskbarEntryAsync();
        Assert.Equal(@"D:\Fixture\Nebula.lnk", result!.ShortcutPath);
        Assert.Equal(1, service.ManualEntries); Assert.Equal(0, service.Pins);
        Assert.Equal(TaskbarPinState.ManualRequired, result.State); Assert.True(model.IsSettingsOpen);
    }

    [Fact]
    public async Task HidingCancelsPinAndRejectsLateSuccessWithoutReopening()
    {
        var service = new Fixture { PendingPin = NewCompletion() }; var model = Open(service);
        var pin = model.RequestTaskbarPinAsync();
        Assert.True(model.IsSavingLayout); Assert.False(model.CanConfigureTaskbar);
        Assert.Null(await model.CreateTaskbarEntryAsync());
        model.Hide(); Assert.True(service.PinToken.IsCancellationRequested);
        service.PendingPin.SetResult(new(TaskbarPinState.Pinned, "late success"));
        Assert.Null(await pin); Assert.False(model.IsSettingsOpen); Assert.False(model.IsSavingLayout);
        Assert.NotEqual("late success", model.TaskbarPinStatus);
        Assert.Equal(Core.Interaction.LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task OldStatusReadCannotReplaceReopenedEditor()
    {
        var service = new Fixture { PendingRead = NewCompletion() }; var model = Open(service);
        var pending = service.PendingRead;
        Assert.False(model.CanConfigureTaskbar);
        model.CloseSettings(); Assert.True(service.ReadToken.IsCancellationRequested);
        service.PendingRead = null; service.State = new(TaskbarPinState.Ready, "fresh editor");
        model.OpenSettings();
        pending.SetResult(new(TaskbarPinState.Pinned, "stale editor"));
        await Task.Delay(30);
        Assert.Equal("fresh editor", model.TaskbarPinStatus); Assert.True(model.CanRequestTaskbarPin);
    }

    [Fact]
    public async Task FailuresKeepSettingsAndReleaseSaveState()
    {
        var service = new Fixture { Failure = new IOException("fixture unavailable") }; var model = Open(service);
        Assert.Equal(TaskbarPinState.Failed, (await model.RequestTaskbarPinAsync())!.State);
        Assert.Contains("fixture unavailable", model.TaskbarPinStatus);
        Assert.True(model.IsSettingsOpen); Assert.False(model.IsSavingLayout); Assert.True(model.CanConfigureTaskbar);
    }

    private static TaskCompletionSource<TaskbarPinResult> NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static MainViewModel Model() => new(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
    private static MainViewModel Open(Fixture fixture)
    { var model = Model(); model.TaskbarPinning = fixture; model.Open(); Assert.True(model.OpenSettings()); return model; }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Taskbar fixtures never launch applications."); }
    private sealed class Fixture : ITaskbarPinning
    {
        public int Reads, Pins, ManualEntries;
        public TaskbarPinResult State = new(TaskbarPinState.Ready, "fixture ready");
        public TaskbarPinResult PinResult = new(TaskbarPinState.Ready, "fixture pending");
        public Exception? Failure;
        public TaskCompletionSource<TaskbarPinResult>? PendingRead, PendingPin;
        public CancellationToken ReadToken, PinToken;
        public Task<TaskbarPinResult> GetStatusAsync(CancellationToken cancellationToken = default)
        { Reads++; ReadToken = cancellationToken; return PendingRead?.Task ?? Task.FromResult(State); }
        public Task<TaskbarPinResult> RequestPinAsync(CancellationToken cancellationToken = default)
        { Pins++; PinToken = cancellationToken; if (Failure is not null) throw Failure; return PendingPin?.Task ?? Task.FromResult(PinResult); }
        public Task<TaskbarPinResult> CreateManualEntryAsync(CancellationToken cancellationToken = default)
        { ManualEntries++; return Task.FromResult(new TaskbarPinResult(TaskbarPinState.ManualRequired, "fixture manual", @"D:\Fixture\Nebula.lnk")); }
    }
}
