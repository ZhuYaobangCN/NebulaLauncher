using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class PersistenceAndDiscoveryTests
{
    [Fact]
    public void NativeSqliteVersionIncludesTheSecurityFix()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "SELECT sqlite_version();";
        var actual = Assert.IsType<string>(command.ExecuteScalar());
        Assert.True(Version.Parse(actual) >= new Version(3, 50, 2), $"SQLite {actual} predates the CVE-2025-6965 fix.");
    }

    [Fact]
    public async Task RefreshSurvivesRestartWithoutOverwritingUserChoices()
    {
        var path = Path.Combine(CreateTestDirectory(), "launcher.db");
        var store = new SqliteLauncherStore(path);
        await store.InitializeAsync();
        var catalog = DemoCatalog.Create();
        var original = catalog.Items.First();
        var customization = new UserCustomization(original.Id, "我命名的工具", "build", new(0.25, 0.75));
        await store.SaveCatalogAsync(catalog);
        await store.SaveCustomizationAsync(customization);
        var settings = new LauncherSettings { CenterCursorOnOpen = false, Layout = new() { Gap = 24 } };
        await store.SaveSettingsAsync(settings);
        await store.SaveCatalogAsync(catalog with { Items = catalog.Items.Select(x => x with { Name = "扫描后的名称" }).ToArray() });

        var restarted = new SqliteLauncherStore(path);
        await restarted.InitializeAsync();
        var overrides = await restarted.LoadCustomizationsAsync();
        Assert.Equal(customization, Assert.Single(overrides));
        var projected = CatalogProjector.Apply(await restarted.LoadCatalogAsync(), overrides);
        var item = projected.Items.Single(x => x.Id == original.Id);
        Assert.Equal("我命名的工具", item.Name);
        Assert.Equal("build", item.CategoryId);
        var restoredSettings = await restarted.LoadSettingsAsync();
        Assert.NotNull(restoredSettings);
        Assert.False(restoredSettings.CenterCursorOnOpen);
        Assert.Equal(24, restoredSettings.Layout.Gap);
    }

    [Fact]
    public async Task DiscoveryRetainsDistinctShortcutsAndFiltersUnrelatedFiles()
    {
        var folder = CreateTestDirectory();
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        // Discovery only inventories these fixtures. They are never executed.
        await File.WriteAllTextAsync(Path.Combine(folder, "tool.lnk"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(folder, "nested", "tool.lnk"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(folder, "site.url"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(folder, "readme.txt"), "not an app");
        var source = new ApplicationSource("test", "测试来源", folder, "manual");
        var discovery = new FolderApplicationDiscovery();
        var first = await discovery.DiscoverAsync([source, source]);
        Assert.Empty(first.Warnings);
        Assert.Equal(3, first.Items.Count);
        Assert.Equal(3, first.Items.Select(x => x.Id).Distinct().Count());
        var second = await discovery.DiscoverAsync([source]);
        Assert.Equal(first.Items.Select(x => x.Id), second.Items.Select(x => x.Id));
    }

    [Fact]
    public async Task RefreshPreservesManualImportsEvenWhenTheSameShortcutIsDiscovered()
    {
        var folder = CreateTestDirectory();
        var path = Path.Combine(folder, "tool.lnk");
        await File.WriteAllTextAsync(path, "fixture");
        var manual = FolderApplicationDiscovery.FromFile(path, "manual", "manual");
        var store = new SqliteLauncherStore(Path.Combine(folder, "test.db"));
        await store.InitializeAsync();
        var catalog = WindowsDefaults.CreateCatalog() with { Items = [manual] };
        var settings = new LauncherSettings { Sources = [new("scan", "扫描来源", folder, "installed")] };
        var result = await new LauncherCatalogService(store, new FolderApplicationDiscovery()).RefreshAsync(catalog, settings);
        var item = Assert.Single(result.Catalog.Items);
        Assert.Equal("manual", item.CategoryId);
        Assert.Equal("manual", item.SourceId);
    }

    [Fact]
    public async Task UnavailableSourceDoesNotDeleteCachedItems()
    {
        var folder = CreateTestDirectory();
        var store = new SqliteLauncherStore(Path.Combine(folder, "test.db"));
        await store.InitializeAsync();
        var cached = new LauncherItem("cached", "应用", "installed", "offline", new(LaunchTargetKind.Shortcut, "missing.lnk"));
        var catalog = WindowsDefaults.CreateCatalog() with { Items = [cached] };
        var settings = new LauncherSettings { Sources = [new("offline", "离线来源", Path.Combine(folder, "missing"), "installed")] };
        var result = await new LauncherCatalogService(store, new FolderApplicationDiscovery()).RefreshAsync(catalog, settings);
        Assert.NotEmpty(result.Warnings);
        Assert.Equal(cached, Assert.Single(result.Catalog.Items));
    }

    private static string CreateTestDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
