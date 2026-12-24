using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class SourceDiscoveryTests
{
    [Fact]
    public void SourcePolicyRetainsBuiltInsAndUnknownSettingsWhileAddingAndRemoving()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"Sources":[{"Id":"start-menu-user","Name":"个人","DirectoryPath":"C:\\Menu","CategoryId":"installed","SourceFuture":{"v":2}}],"Future":{"keep":true}}
            """)!;
        Assert.False(settings.AutoSyncSources);
        var updated = SourceCatalogPolicy.Add(settings, @"D:\Apps", "工具库");
        Assert.Equal(2, updated.Sources.Count);
        Assert.Same(settings.Sources[0], updated.Sources[0]);
        Assert.Same(settings.AdditionalData, updated.AdditionalData);
        var source = updated.Sources[1];
        Assert.StartsWith("folder:", source.Id);
        Assert.Equal(FunctionalCategories.Other, source.CategoryId);
        Assert.Throws<ArgumentException>(() => SourceCatalogPolicy.Add(updated, @"d:/apps/"));
        Assert.Throws<InvalidOperationException>(() => SourceCatalogPolicy.Remove(updated, "start-menu-user"));
        Assert.Single(SourceCatalogPolicy.Remove(updated, source.Id).Sources);
        Assert.Throws<ArgumentException>(() => SourceCatalogPolicy.Remove(updated, "unknown"));
    }

    [Fact]
    public void SourcePathsCanonicalizeAndRejectSelfDirectoriesAndRelativePaths()
    {
        var folder = CreateTestDirectory();
        var dataRoot = Path.Combine(folder, "data");
        Directory.CreateDirectory(Path.Combine(dataRoot, "shortcuts"));
        Assert.Equal(Path.GetFullPath(folder), WindowsSourcePaths.Normalize(Path.Combine(dataRoot, ".."), dataRoot));
        Assert.Throws<ArgumentException>(() => WindowsSourcePaths.Normalize("relative"));
        Assert.Throws<ArgumentException>(() => WindowsSourcePaths.Normalize(dataRoot, dataRoot));
        Assert.Throws<ArgumentException>(() => WindowsSourcePaths.Normalize(Path.Combine(dataRoot, "shortcuts"), dataRoot));
        Assert.Throws<DirectoryNotFoundException>(() => WindowsSourcePaths.Normalize(Path.Combine(folder, "missing"), dataRoot));
    }

    [Fact]
    public async Task DiscoveryIncludesExecutablesAndProtocolsButExcludesAuxiliaryAndOwnedData()
    {
        var folder = CreateTestDirectory();
        var dataRoot = Path.Combine(folder, "data");
        Directory.CreateDirectory(Path.Combine(dataRoot, "shortcuts"));
        await File.WriteAllTextAsync(Path.Combine(folder, "Steam.exe"), "not executable; inventory fixture only");
        await File.WriteAllTextAsync(Path.Combine(folder, "uninstall.exe"), "not executable");
        await File.WriteAllTextAsync(Path.Combine(folder, "game.url"), "[InternetShortcut]\r\nURL=steam://rungameid/123\r\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "manual.url"), "[InternetShortcut]\r\nURL=https://example.invalid/manual\r\n");
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "shortcuts", "owned.exe"), "not executable");
        var result = await new FolderApplicationDiscovery(excludedDataRoot: dataRoot)
            .DiscoverAsync([new("custom", "自选", folder, FunctionalCategories.Other)]);
        Assert.Empty(result.Warnings);
        Assert.Equal(new[] { "Steam", "game" }, result.Items.Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.Contains(result.Items, item => item.Name == "Steam" && item.CategoryId == FunctionalCategories.Games);
        Assert.Equal(2, result.Exclusions!.Count);
        Assert.DoesNotContain(result.Items, item => item.Target.Value.Contains("owned", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RejectedOwnedSourceAndUnavailableFolderRetainPriorItemsAndManualCustomizations()
    {
        var folder = CreateTestDirectory();
        var dataRoot = Path.Combine(folder, "data");
        Directory.CreateDirectory(dataRoot);
        var store = new SqliteLauncherStore(Path.Combine(folder, "launcher.db"));
        await store.InitializeAsync();
        var own = new LauncherItem("owned", "旧入口", "installed", "own", new(LaunchTargetKind.Shortcut, Path.Combine(dataRoot, "old.lnk")));
        var unavailable = new LauncherItem("offline", "离线入口", "installed", "missing", new(LaunchTargetKind.Shortcut, "missing.lnk"));
        var customization = new UserCustomization("owned", "保留的改名", "custom:one", Hidden: true);
        await store.SaveCustomizationAsync(customization);
        var settings = new LauncherSettings
        {
            Sources = [new("own", "旧托管源", dataRoot, "installed"), new("missing", "离线", Path.Combine(folder, "offline"), "installed")]
        };
        var result = await new LauncherCatalogService(store, new FolderApplicationDiscovery(excludedDataRoot: dataRoot))
            .RefreshAsync(new([new("installed", "其他", "#87CBB7")], [own, unavailable]), settings);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal(2, result.Catalog.Items.Count);
        Assert.Equal(customization, Assert.Single(await store.LoadCustomizationsAsync()));
    }

    [Fact]
    public async Task RemovedSourceStopsScanningWithoutDeletingItsExistingEntrances()
    {
        var folder = CreateTestDirectory();
        var store = new SqliteLauncherStore(Path.Combine(folder, "launcher.db"));
        await store.InitializeAsync();
        var source = new ApplicationSource("folder:old", "旧目录", folder, "installed");
        var cached = new LauncherItem("cached", "缓存入口", "installed", source.Id, new(LaunchTargetKind.Executable, "old.exe"));
        var settings = SourceCatalogPolicy.Remove(new LauncherSettings { Sources = [source] }, source.Id);
        var result = await new LauncherCatalogService(store, new FolderApplicationDiscovery()).RefreshAsync(new([], [cached]), settings);
        Assert.Equal(cached, Assert.Single(result.Catalog.Items));
    }

    [Fact]
    public async Task SourcesAndAutomaticSyncRoundTripInSchemaOneWithNestedUnknownJson()
    {
        var folder = CreateTestDirectory();
        var database = Path.Combine(folder, "launcher.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var old = JsonSerializer.Deserialize<LauncherSettings>("""
            {"Sources":[{"Id":"folder:one","Name":"库","DirectoryPath":"C:\\Apps","CategoryId":"installed","FutureSource":{"flag":1}}],"FutureRoot":{"v":5},"ProxyConnection":{"FutureConnection":true}}
            """)!;
        Assert.False(old.AutoSyncSources);
        await store.SaveSettingsAsync(old with { AutoSyncSources = true });
        var restarted = new SqliteLauncherStore(database);
        var loaded = (await restarted.LoadSettingsAsync())!;
        Assert.True(loaded.AutoSyncSources);
        Assert.Equal(1, loaded.Sources[0].AdditionalData!["FutureSource"].GetProperty("flag").GetInt32());
        Assert.Equal(5, loaded.AdditionalData!["FutureRoot"].GetProperty("v").GetInt32());
        Assert.True(loaded.ProxyConnection.AdditionalData!["FutureConnection"].GetBoolean());
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public async Task MonitorWatchesOnlySelectedRootsAndIgnoresOwnedData()
    {
        var folder = CreateTestDirectory();
        var selected = Path.Combine(folder, "selected");
        var sibling = Path.Combine(folder, "sibling");
        var dataRoot = Path.Combine(selected, "data");
        Directory.CreateDirectory(selected);
        Directory.CreateDirectory(sibling);
        Directory.CreateDirectory(dataRoot);
        using var monitor = new WindowsApplicationSourceMonitor(dataRoot, TimeSpan.FromMilliseconds(150));
        var received = new TaskCompletionSource<SourceChangeEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, args) => received.TrySetResult(args);
        Assert.Empty(monitor.Configure([new("one", "库", selected, "installed")], true));
        var watchers = (IEnumerable<FileSystemWatcher>)typeof(WindowsApplicationSourceMonitor)
            .GetField("_watchers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(monitor)!;
        Assert.All(watchers.Where(w => w.IncludeSubdirectories), w => Assert.Equal(selected, w.Path));
        Assert.Contains(watchers, w => !w.IncludeSubdirectories && w.Path == folder);
        await File.WriteAllTextAsync(Path.Combine(sibling, "outside.exe"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "owned.exe"), "fixture");
        await Task.Delay(300);
        Assert.False(received.Task.IsCompleted);
        await File.WriteAllTextAsync(Path.Combine(selected, "inside.exe"), "fixture");
        var changed = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(monitor.Generation, changed.Generation);
        Assert.False(changed.RequiresFullRescan);
    }

    [Fact]
    public async Task MonitorReconfiguringDiscardsPendingEventsAndDisposalInvalidatesGeneration()
    {
        var folder = CreateTestDirectory();
        var source = new ApplicationSource("one", "库", folder, "installed");
        using var monitor = new WindowsApplicationSourceMonitor(debounce: TimeSpan.FromMilliseconds(500));
        var received = new TaskCompletionSource<SourceChangeEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, args) => received.TrySetResult(args);
        monitor.Configure([source], true);
        var activeGeneration = monitor.Generation;
        await File.WriteAllTextAsync(Path.Combine(folder, "first.exe"), "fixture");
        await Task.Delay(100);
        monitor.Configure([source], false);
        Assert.True(monitor.Generation > activeGeneration);
        await File.WriteAllTextAsync(Path.Combine(folder, "disabled.exe"), "fixture");
        await Task.Delay(650);
        Assert.False(received.Task.IsCompleted);
        var disabledGeneration = monitor.Generation;
        monitor.Dispose();
        Assert.True(monitor.Generation > disabledGeneration);
        Assert.Throws<ObjectDisposedException>(() => monitor.Configure([source], true));
    }

    [Fact]
    public async Task MonitorObservesAUnavailableSourceBeingRecreated()
    {
        var folder = CreateTestDirectory();
        var selected = Path.Combine(folder, "missing", "applications");
        using var monitor = new WindowsApplicationSourceMonitor(debounce: TimeSpan.FromMilliseconds(150));
        var received = new TaskCompletionSource<SourceChangeEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, args) => received.TrySetResult(args);
        Assert.Single(monitor.Configure([new("offline", "离线目录", selected, "installed")], true));
        Directory.CreateDirectory(selected);
        await File.WriteAllTextAsync(Path.Combine(selected, "recovered.exe"), "fixture");
        Assert.Equal(monitor.Generation, (await received.Task.WaitAsync(TimeSpan.FromSeconds(10))).Generation);
        var result = await new FolderApplicationDiscovery().DiscoverAsync([new("offline", "离线目录", selected, "installed")]);
        Assert.Empty(result.Warnings);
        Assert.Equal("recovered", Assert.Single(result.Items).Name);
    }

    private static string CreateTestDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var folder = Path.Combine(root, "sources", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
