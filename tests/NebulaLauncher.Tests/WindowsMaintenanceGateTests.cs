using NebulaLauncher.Infrastructure.Windows.Maintenance;

namespace NebulaLauncher.Tests;

public sealed class WindowsMaintenanceGateTests
{
    [Fact]
    public void ExecutableIdentityIsStableAcrossCaseAndSeparatesInstallations()
    {
        var first = WindowsMaintenanceGate.GetMutexName(@"C:\Nebula\NebulaLauncher.App.exe");
        Assert.StartsWith("Global\\NebulaLauncher-Maintenance-", first);
        Assert.Equal(first, WindowsMaintenanceGate.GetMutexName(@"c:\nebula\NebulaLauncher.App.exe"));
        Assert.NotEqual(first, WindowsMaintenanceGate.GetMutexName(@"C:\Other\NebulaLauncher.App.exe"));
        Assert.Throws<ArgumentException>(() => WindowsMaintenanceGate.GetMutexName("NebulaLauncher.App.exe"));
        Assert.Throws<ArgumentException>(() => WindowsMaintenanceGate.GetMutexName(@"C:\Nebula\Other.exe"));
    }

    [Fact]
    public async Task MaintenanceBlocksRuntimeAndOtherMaintenanceUntilAsyncOwnerReleases()
    {
        var executable = Path.Combine(Path.GetTempPath(), "Nebula-gate-" + Guid.NewGuid().ToString("N"), "NebulaLauncher.App.exe");
        Assert.True(WindowsMaintenanceGate.TryAcquire(executable, out var owner, out var error), error);
        Assert.True(WindowsMaintenanceGate.TryVerifyHeld(executable, out error), error);
        Assert.False(WindowsMaintenanceGate.TryEnterRuntime(executable, out var runtime, out error));
        Assert.Null(runtime); Assert.NotNull(error);
        Assert.False(WindowsMaintenanceGate.TryAcquire(executable, out var second, out error)); Assert.Null(second);
        await Task.Run(() => owner!.Dispose());
        Assert.False(WindowsMaintenanceGate.TryVerifyHeld(executable, out error));
        Assert.NotNull(error);
        Assert.True(WindowsMaintenanceGate.TryEnterRuntime(executable, out runtime, out error), error);
        runtime!.Dispose();
    }

    [Fact]
    public void RuntimeEntryBlocksMaintenanceOnlyForItsOwnInstallPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "Nebula-gate-" + Guid.NewGuid().ToString("N"));
        var first = Path.Combine(root, "one", "NebulaLauncher.App.exe");
        var second = Path.Combine(root, "two", "NebulaLauncher.App.exe");
        Assert.True(WindowsMaintenanceGate.TryEnterRuntime(first, out var runtime, out var error), error);
        using (runtime)
        {
            Assert.False(WindowsMaintenanceGate.TryAcquire(first, out _, out _));
            Assert.True(WindowsMaintenanceGate.TryAcquire(second, out var other, out error), error);
            other!.Dispose();
        }
        Assert.True(WindowsMaintenanceGate.TryAcquire(first, out var maintenance, out error), error);
        maintenance!.Dispose();
    }
}
