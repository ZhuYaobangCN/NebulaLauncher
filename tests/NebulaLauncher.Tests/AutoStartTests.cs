using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class AutoStartTests
{
    private const string Executable = @"C:\Apps With Spaces\NebulaLauncher.App.exe";

    [Fact]
    public async Task RegistrationQuotesPathsRunsInBackgroundAndRemovesOnlyOwnedEntry()
    {
        var entries = new MemoryEntries(); var controller = new WindowsAutoStartController(Executable, @"C:\Profiles\Current User", entries);
        Assert.False(controller.Read().Enabled);
        var enabled = await controller.SetEnabledAsync(true, controller.Read(), default);
        Assert.True(enabled.Enabled); Assert.True(enabled.IsCurrentCommand);
        Assert.Equal("\"" + Executable + "\" --background --data-dir \"C:\\Profiles\\Current User\"", entries.Value);
        Assert.False((await controller.SetEnabledAsync(false, enabled, default)).Enabled); Assert.Null(entries.Value);
    }

    [Fact]
    public async Task ExistingLauncherPathCanBeUpdatedButForeignAndStaleCommandsArePreserved()
    {
        var entries = new MemoryEntries { Value = "\"C:\\Old\\NebulaLauncher.App.exe\" --background" };
        var controller = new WindowsAutoStartController(Executable, @"C:\Data", entries); var old = controller.Read();
        Assert.True(old.Enabled); Assert.False(old.IsCurrentCommand);
        Assert.True((await controller.SetEnabledAsync(true, old, default)).IsCurrentCommand);
        var expected = controller.Read(); entries.Value = "foreign.exe --keep";
        Assert.False(controller.Read().CanConfigure);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetEnabledAsync(false, expected, default));
        Assert.Equal("foreign.exe --keep", entries.Value);
        entries.Value = "\"C:\\Other\\NebulaLauncher.App.exe\" --background";
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetEnabledAsync(true, expected, default));
        Assert.Contains("Other", entries.Value);
    }

    [Fact]
    public void InvalidHostAndOversizedCommandsAreRejectedAndRootBackslashesAreEscaped()
    {
        Assert.Throws<ArgumentException>(() => new WindowsAutoStartController(@"C:\dotnet.exe", @"C:\Data", new MemoryEntries()));
        Assert.Throws<ArgumentException>(() => new WindowsAutoStartController(Executable, @"C:\" + new string('a', 240), new MemoryEntries()));
        var controller = new WindowsAutoStartController(Executable, @"C:\", new MemoryEntries());
        Assert.EndsWith("--data-dir \"C:\\\\\"", controller.Command);
    }

    [Fact]
    public async Task CancelledRegistrationDoesNotWrite()
    {
        var entries = new MemoryEntries(); var controller = new WindowsAutoStartController(Executable, @"C:\Data", entries);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.SetEnabledAsync(true, controller.Read(), new(true)));
        Assert.Null(entries.Value);
    }

    [Fact]
    public async Task SettingsApplyExplicitlyAndFailureRestoresReadStateWithoutChangingScene()
    {
        var entries = new MemoryEntries(); var controller = new WindowsAutoStartController(Executable, @"C:\Data", entries);
        var model = Model(); model.AutoStartController = controller; model.Open(); model.Expand("create"); model.OpenSettings();
        model.AutoStartEnabled = true; Assert.Null(entries.Value);
        Assert.True(await model.ApplyAutoStartAsync()); Assert.True(model.AutoStartEnabled); Assert.True(model.IsSettingsOpen);
        Assert.Equal("create", model.Session.ActiveCategoryId);
        entries.Fail = true; model.AutoStartEnabled = false;
        Assert.False(await model.ApplyAutoStartAsync()); Assert.True(model.AutoStartEnabled); Assert.Contains("未保存", model.AutoStartStatus);
        Assert.True(controller.Read().Enabled); Assert.False(model.IsSavingLayout);
        model.CloseSettings(); Assert.False(model.CanApplyAutoStart);
        var demo = Model(); demo.Open(); demo.OpenSettings(); Assert.False(demo.CanApplyAutoStart);
    }

    [Fact]
    public async Task PendingApplyRejectsAnotherWriteAndLateResultDoesNotOpenClosedSettings()
    {
        var fixture = new PendingController(); var model = Model(); model.AutoStartController = fixture; model.Open(); model.OpenSettings();
        model.AutoStartEnabled = true; var pending = model.ApplyAutoStartAsync(); Assert.False(model.CanApplyAutoStart);
        Assert.False(await model.ApplyAutoStartAsync()); model.CloseSettings();
        fixture.Completion.SetResult(new(true, true, true, "saved", "fixture")); Assert.True(await pending);
        Assert.False(model.IsSettingsOpen); Assert.False(model.IsSavingLayout); Assert.True(model.AutoStartEnabled);
    }

    private static MainViewModel Model() => new(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
    [Fact]
    public async Task MalformedRegistrationIsReadOnlyAndNeverRemovedOrShownAsEnabled()
    {
        foreach (var command in new[] { "", "\"", "\"C:\\Apps\\NebulaLauncher.App.exe\" --background-invalid" })
        {
            var entries = new MemoryEntries { Value = command }; var controller = new WindowsAutoStartController(Executable, @"C:\Data", entries);
            var model = Model(); model.AutoStartController = controller; model.Open(); model.OpenSettings();
            Assert.False(model.CanApplyAutoStart); Assert.False(model.AutoStartEnabled); _ = model.AutoStartLocation;
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetEnabledAsync(false, controller.Read(), default));
            Assert.Equal(command, entries.Value);
        }
    }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Not used in startup checks."); }
    private sealed class MemoryEntries : IAutoStartEntryStore
    {
        public string? Value; public bool Fail;
        public string? Read() => Value;
        public void Write(string command) { if (Fail) throw new IOException("fixture"); Value = command; }
        public void Remove() { if (Fail) throw new IOException("fixture"); Value = null; }
    }
    private sealed class PendingController : IAutoStartController
    {
        public TaskCompletionSource<AutoStartState> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AutoStartState Read() => new(false, false, true, "fixture");
        public Task<AutoStartState> SetEnabledAsync(bool enabled, AutoStartState expected, CancellationToken token) => Completion.Task;
    }
}
