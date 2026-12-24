using System.Diagnostics;
using System.Runtime.InteropServices;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class TaskbarPinningTests
{
    private const string Executable = @"C:\Apps With Spaces\NebulaLauncher.App.exe";

    [Fact]
    public async Task ReadingStateDoesNotCreateEntriesOrRequestConfirmation()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var manager = new MemoryManager(); var service = Service(worker, manager, entries);
        Assert.Equal(TaskbarPinState.Ready, (await service.GetStatusAsync()).State);
        Assert.Equal(0, entries.Calls); Assert.Equal(0, manager.Requests); Assert.True(manager.Disposed);
    }

    [Fact]
    public async Task ExistingPinIsReadWithoutAConfirmation()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var manager = new MemoryManager { Pinned = true }; var service = Service(worker, manager, entries);
        Assert.Equal(TaskbarPinState.Pinned, (await service.GetStatusAsync()).State);
        Assert.Equal(0, entries.Calls); Assert.Equal(0, manager.Requests);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task UnsupportedOrRestrictedSystemsOfferAnExplicitManualPath(bool supported, bool allowed)
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var manager = new MemoryManager { Supported = supported, Allowed = allowed };
        var service = Service(worker, manager, entries);
        Assert.Equal(TaskbarPinState.ManualRequired, (await service.GetStatusAsync()).State);
        var result = await service.RequestPinAsync();
        Assert.Equal(TaskbarPinState.ManualRequired, result.State); Assert.Equal(entries.Path, result.ShortcutPath);
        Assert.Equal(1, entries.Calls); Assert.Equal(0, manager.Requests);
    }

    [Fact]
    public async Task MissingPlatformFactoryHasNoPretendSuccess()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var service = new WindowsTaskbarPinning(Executable, @"C:\Data", worker, () => null, entries);
        Assert.Equal(TaskbarPinState.ManualRequired, (await service.RequestPinAsync()).State);
        Assert.Equal(1, entries.Calls);
    }

    [Fact]
    public async Task AcceptedRequestRechecksActualPinBeforeReportingSuccess()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var manager = new MemoryManager { PinAfterRequest = true };
        var result = await Service(worker, manager, entries).RequestPinAsync();
        Assert.Equal(TaskbarPinState.Pinned, result.State); Assert.Equal(2, manager.Reads);
        Assert.Equal(1, manager.Requests); Assert.Equal(1, entries.Calls);
    }

    [Fact]
    public async Task AcceptedRequestWithoutConfirmedPinDoesNotReportPinned()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries(); var manager = new MemoryManager();
        Assert.Equal(TaskbarPinState.Ready, (await Service(worker, manager, entries).RequestPinAsync()).State);
        Assert.Equal(2, manager.Reads);
    }

    [Fact]
    public async Task DeclinedConfirmationDoesNotRecheckOrCreateAnotherEntry()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var manager = new MemoryManager { Accept = false };
        var result = await Service(worker, manager, entries).RequestPinAsync();
        Assert.Equal(TaskbarPinState.Declined, result.State); Assert.Equal(1, entries.Calls);
        Assert.Equal(1, manager.Reads); Assert.Equal(1, manager.Requests);
    }

    [Fact]
    public async Task ExplicitManualPreparationNeverCallsNativePinManager()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries();
        var service = new WindowsTaskbarPinning(Executable, @"C:\Data", worker,
            () => throw new InvalidOperationException("Manual preparation must not use the native manager."), entries);
        var result = await service.CreateManualEntryAsync();
        Assert.Equal(TaskbarPinState.ManualRequired, result.State); Assert.Equal(entries.Path, result.ShortcutPath);
        Assert.Equal(1, entries.Calls);
    }

    [Fact]
    public async Task EntryFailurePreservesNativeStateAndReportsFailure()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries { Fail = true }; var manager = new MemoryManager();
        Assert.Equal(TaskbarPinState.Failed, (await Service(worker, manager, entries).RequestPinAsync()).State);
        Assert.Equal(0, manager.Reads); Assert.Equal(0, manager.Requests);
    }

    [Fact]
    public async Task NativeFailureReturnsManualAvailabilityWithoutClaimingAPin()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries(); var manager = new MemoryManager { Fail = true };
        var result = await Service(worker, manager, entries).RequestPinAsync();
        Assert.Equal(TaskbarPinState.ManualRequired, result.State); Assert.Equal(entries.Path, result.ShortcutPath);
        Assert.Equal(1, entries.Calls);
    }

    [Fact]
    public async Task CancellationBeforeRequestDoesNotCreateAnEntry()
    {
        using var worker = new ShellStaWorker(); var entries = new MemoryEntries(); var manager = new MemoryManager();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(worker, manager, entries).RequestPinAsync(new(true)));
        Assert.Equal(0, entries.Calls); Assert.Equal(0, manager.Requests);
    }

    [Fact]
    public async Task CancellationAfterPreparationDoesNotOpenAConfirmation()
    {
        using var worker = new ShellStaWorker(); using var cancellation = new CancellationTokenSource();
        var entries = new MemoryEntries { AfterCreate = cancellation.Cancel }; var manager = new MemoryManager();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(worker, manager, entries).RequestPinAsync(cancellation.Token));
        Assert.Equal(0, manager.Requests); Assert.Equal(0, manager.Reads);
    }

    [Fact]
    public async Task LateNativeCompletionAfterCancellationIsNotReportedAsSuccess()
    {
        using var worker = new ShellStaWorker(); using var cancellation = new CancellationTokenSource();
        var entries = new MemoryEntries(); var manager = new MemoryManager { PinAfterRequest = true, OnRequest = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(worker, manager, entries).RequestPinAsync(cancellation.Token));
        Assert.Equal(1, manager.Reads); Assert.True(manager.Disposed);
    }

    [Fact]
    public void ApplicationIdentityIsStablePerCanonicalDataRootAndDistinctAcrossProfiles()
    {
        var identity = WindowsTaskbarIdentity.CreateApplicationId(@"C:\Data\Profile");
        Assert.Equal(identity, WindowsTaskbarIdentity.CreateApplicationId(@"c:\data\profile\"));
        Assert.NotEqual(identity, WindowsTaskbarIdentity.CreateApplicationId(@"C:\Data\Other"));
        Assert.StartsWith("EterMory.NebulaLauncher.", identity); Assert.True(identity.Length < 128);
        Assert.Throws<ArgumentException>(() => WindowsTaskbarIdentity.CreateApplicationId("relative"));
        Assert.Throws<ArgumentException>(() => WindowsTaskbarIdentity.CreateApplicationId("C:\\Data\nInjected"));
    }

    [Fact]
    public async Task IsolatedEntryCarriesCurrentExecutableDataRootIconAndAumidWithoutBackgroundFlag()
    {
        var root = Root(); var executable = Path.Combine(root, "App With Spaces", "NebulaLauncher.App.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!); await File.WriteAllTextAsync(executable, "fixture; never executed");
        using var worker = new ShellStaWorker(); var data = Path.Combine(root, "data profile");
        var entries = new WindowsTaskbarEntryStore(executable, data, worker, Path.Combine(root, "isolated-start-menu"));
        var path = await entries.EnsureEntryAsync(default);
        var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(path));
        Assert.Equal(executable, metadata.TargetPath, ignoreCase: true); Assert.Equal(executable, metadata.IconPath, ignoreCase: true);
        Assert.Equal(0, metadata.IconIndex); Assert.Equal("--data-dir \"" + data + "\"", metadata.Arguments);
        Assert.DoesNotContain("--background", metadata.Arguments);
        Assert.Equal(entries.ApplicationId, await worker.RunAsync(() => WindowsTaskbarEntryStore.ReadApplicationId(path)));
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(path, await entries.EnsureEntryAsync(default)); Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task OwnedEntryUpdatesAfterExecutableMovesWithoutChangingItsIdentity()
    {
        var root = Root(); using var worker = new ShellStaWorker();
        var old = Path.Combine(root, "old", "NebulaLauncher.App.exe"); var current = Path.Combine(root, "current", "NebulaLauncher.App.exe");
        foreach (var executable in new[] { old, current }) { Directory.CreateDirectory(Path.GetDirectoryName(executable)!); await File.WriteAllTextAsync(executable, "never executed"); }
        var directory = Path.Combine(root, "isolated-start-menu"); var data = Path.Combine(root, "data");
        var previous = new WindowsTaskbarEntryStore(old, data, worker, directory); var path = await previous.EnsureEntryAsync(default);
        var next = new WindowsTaskbarEntryStore(current, data, worker, directory); Assert.Equal(path, next.ShortcutPath);
        Assert.Equal(previous.ApplicationId, next.ApplicationId); _ = await next.EnsureEntryAsync(default);
        Assert.Equal(current, (await worker.RunAsync(() => WindowsShortcutInspector.Read(path))).TargetPath, ignoreCase: true);
    }

    [Fact]
    public async Task ForeignSameNamedEntryIsNotOverwritten()
    {
        var root = Root(); using var worker = new ShellStaWorker(); var executable = Path.Combine(root, "NebulaLauncher.App.exe");
        await File.WriteAllTextAsync(executable, "never executed"); var directory = Path.Combine(root, "isolated-start-menu"); Directory.CreateDirectory(directory);
        var entries = new WindowsTaskbarEntryStore(executable, Path.Combine(root, "data"), worker, directory);
        await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(entries.ShortcutPath, new ShortcutMetadata(executable, "--foreign")); return true; });
        var original = await File.ReadAllBytesAsync(entries.ShortcutPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => entries.EnsureEntryAsync(default));
        Assert.Equal(original, await File.ReadAllBytesAsync(entries.ShortcutPath));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void ExplicitSelectorValidatesPathAndUsesAQuotedExplorerSelectionWithFixtureStarter()
    {
        var root = Root(); var path = Path.Combine(root, "入口 with spaces.lnk"); File.WriteAllText(path, "fixture");
        ProcessStartInfo? captured = null; WindowsTaskbarEntrySelector.Select(path, info => captured = info);
        Assert.NotNull(captured); Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), captured.FileName);
        Assert.True(captured.UseShellExecute);
        Assert.Equal("/select,\"" + path + "\"", captured.Arguments);
        Assert.Throws<ArgumentException>(() => WindowsTaskbarEntrySelector.Select("relative.lnk", _ => Assert.Fail("Must not start.")));
        Assert.Throws<ArgumentException>(() => WindowsTaskbarEntrySelector.Select(Path.Combine(root, "program.exe"), _ => Assert.Fail("Must not start.")));
        Assert.Throws<FileNotFoundException>(() => WindowsTaskbarEntrySelector.Select(Path.Combine(root, "missing.lnk"), _ => Assert.Fail("Must not start.")));
    }

    private static WindowsTaskbarPinning Service(ShellStaWorker worker, MemoryManager manager, MemoryEntries entries) =>
        new(Executable, @"C:\Data", worker, () => manager, entries);
    private static string Root()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "taskbar-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root); return root;
    }
    private sealed class MemoryEntries : ITaskbarEntryStore
    {
        public string Path = @"C:\Fixture\entry.lnk"; public int Calls; public bool Fail; public Action? AfterCreate;
        public Task<string> EnsureEntryAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            if (Fail) throw new InvalidDataException("Foreign entry fixture.");
            AfterCreate?.Invoke(); return Task.FromResult(Path);
        }
    }
    private sealed class MemoryManager : ITaskbarManagerSession
    {
        public bool Supported = true, Allowed = true, Pinned, Accept = true, PinAfterRequest, Fail, Disposed;
        public int Reads, Requests; public Action? OnRequest;
        public bool IsSupported => Supported; public bool IsPinningAllowed => Allowed;
        public Task<bool> IsCurrentAppPinnedAsync(CancellationToken cancellationToken) { Reads++; return Task.FromResult(Pinned); }
        public Task<bool> RequestPinCurrentAppAsync(CancellationToken cancellationToken)
        {
            Requests++; if (Fail) throw new COMException("Fixture native failure.");
            OnRequest?.Invoke(); if (PinAfterRequest) Pinned = true; return Task.FromResult(Accept);
        }
        public void Dispose() => Disposed = true;
    }
}
