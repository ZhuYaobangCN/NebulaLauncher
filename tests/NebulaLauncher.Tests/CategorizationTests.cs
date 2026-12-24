using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class CategorizationTests
{
    [Theory]
    [InlineData("Game", "steam://rungameid/123", "", "", FunctionalCategories.Games)]
    [InlineData("Game", "com.epicgames.launcher://apps/sample", "", "", FunctionalCategories.Games)]
    [InlineData("Renamed", @"C:\Office\WINWORD.EXE", "", "", FunctionalCategories.Office)]
    [InlineData("Renamed", @"C:\Steam\steamapps\common\Blender\blender.exe", "", "", FunctionalCategories.Creative)]
    [InlineData("Renamed", @"D:\Steam\steamapps\common\Game\game.exe", "", "", FunctionalCategories.Games)]
    [InlineData("Renamed", @"C:\Epic Games\Game\game.exe", "", "", FunctionalCategories.Games)]
    [InlineData("Editor", @"C:\Apps\Code.exe", @"C:\Games\game.txt", "", FunctionalCategories.Development)]
    [InlineData("Notion", @"C:\Apps\chrome.exe", "--app=https://notion.so", "", FunctionalCategories.Office)]
    [InlineData("Unknown PWA", @"C:\Apps\msedge.exe", "--app-id=opaque", "", FunctionalCategories.Internet)]
    [InlineData("Player", @"C:\Apps\vlc.exe", "", "", FunctionalCategories.Media)]
    [InlineData("Terminal", @"C:\Windows\System32\cmd.exe", "", "", FunctionalCategories.System)]
    [InlineData("Word 2024", "", "", "", FunctionalCategories.Office)]
    [InlineData("Adobe Photoshop 2025", "", "", "", FunctionalCategories.Creative)]
    [InlineData("Unknown", "", "", @"Games\Unknown.lnk", FunctionalCategories.Games)]
    [InlineData("Unknown", "", "", @"Microsoft Office\Unknown.lnk", FunctionalCategories.Office)]
    [InlineData("微信", "", "", "", FunctionalCategories.Internet)]
    [InlineData("Unknown", @"C:\Users\Games\Unknown.exe", "", "Unknown.lnk", FunctionalCategories.Other)]
    [InlineData("SteamCleaner", "", "", "", FunctionalCategories.Other)]
    [InlineData("OfficeWorkerTool", "", "", "", FunctionalCategories.Other)]
    [InlineData("Unknown", "", "", "Unknown.lnk", FunctionalCategories.Other)]
    [InlineData("微信开发者工具", "", "", "", FunctionalCategories.Development)]
    [InlineData("Developer Command Prompt for VS", @"C:\Windows\System32\cmd.exe", "", "", FunctionalCategories.Development)]
    [InlineData("AutoCAD 2027", "", "", "", FunctionalCategories.Creative)]
    [InlineData("米哈游启动器", "", "", "", FunctionalCategories.Games)]
    [InlineData("英雄联盟WeGame版", "", "", "", FunctionalCategories.Games)]
    [InlineData("Computer Management", "", "", "", FunctionalCategories.System)]
    public void LocalHintsAreSpecificAndUnknownItemsRemainAvailable(string name, string target, string arguments, string relativePath, string expected)
    {
        Assert.Equal(expected, ApplicationCategoryClassifier.Classify(name, new(target, arguments), relativePath));
    }

    [Fact]
    public async Task ExplicitSourceCategoryTakesPriorityOverAutomaticClassification()
    {
        var folder = CreateDirectory();
        await File.WriteAllTextAsync(Path.Combine(folder, "Steam.lnk"), "fixture, never executed");
        var discovery = new FolderApplicationDiscovery();
        var automatic = await discovery.DiscoverAsync([new("test", "来源", folder, "installed")]);
        Assert.Equal(FunctionalCategories.Games, Assert.Single(automatic.Items).CategoryId);
        var assigned = await discovery.DiscoverAsync([new("test", "来源", folder, "personal")]);
        Assert.Equal("personal", Assert.Single(assigned.Items).CategoryId);
    }

    [Fact]
    public async Task ExistingSchemaOneCatalogIsReclassifiedWithoutLosingManualChoicesAfterRestart()
    {
        var folder = CreateDirectory();
        foreach (var name in new[] { "Word", "Steam", "Excel", "Blender" })
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".lnk"), "fixture, never executed");
        var word = FolderApplicationDiscovery.FromFile(Path.Combine(folder, "Word.lnk"), "installed", "scan");
        var manual = FolderApplicationDiscovery.FromFile(Path.Combine(folder, "Steam.lnk"), "manual", "manual");
        var customized = FolderApplicationDiscovery.FromFile(Path.Combine(folder, "Excel.lnk"), "installed", "scan");
        var customGroup = FolderApplicationDiscovery.FromFile(Path.Combine(folder, "Blender.lnk"), "personal", "scan");
        var offline = new LauncherItem("offline", "离线应用", "installed", "offline", new(LaunchTargetKind.Shortcut, "missing.lnk"));
        var oldCatalog = new CatalogSnapshot(
            [new("installed", "应用程序", "#87CBB7"), new("manual", "我的快捷方式", "#B7A7ED"),
             new("personal", "我的项目", "#FFAA88"), new("empty", "我的空分类", "#AAAAAA")],
            [word, manual, customized, customGroup, offline]);
        var settings = new LauncherSettings { Sources = [new("scan", "来源", folder, "installed"),
            new("offline", "离线来源", Path.Combine(folder, "missing"), "installed")] };
        var choice = new UserCustomization(customized.Id, "我的表格", "personal", new(0.3, 0.6));
        var database = Path.Combine(folder, "launcher.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        await store.SaveSettingsAsync(settings);
        await store.SaveCatalogAsync(oldCatalog);
        await store.SaveCustomizationAsync(choice);
        var service = new LauncherCatalogService(store, new FolderApplicationDiscovery());
        var refreshed = await service.RefreshAsync(oldCatalog, settings);
        Assert.Equal(5, refreshed.Catalog.Items.Count);
        Assert.Equal(FunctionalCategories.Office, refreshed.Catalog.Items.Single(x => x.Id == word.Id).CategoryId);
        Assert.Equal(manual, refreshed.Catalog.Items.Single(x => x.Id == manual.Id));
        Assert.Equal("personal", refreshed.Catalog.Items.Single(x => x.Id == customGroup.Id).CategoryId);
        Assert.Contains(offline, refreshed.Catalog.Items);

        var restarted = new SqliteLauncherStore(database);
        await restarted.InitializeAsync();
        var choices = await restarted.LoadCustomizationsAsync();
        Assert.Equal(choice, Assert.Single(choices));
        var displayed = CatalogProjector.Apply(await restarted.LoadCatalogAsync(), choices);
        Assert.Contains(displayed.Items, x => x.Id == customized.Id && x.Name == "我的表格" && x.CategoryId == "personal");
        Assert.Contains(displayed.Categories, x => x.Id == "installed" && x.Name == "其他应用");
        Assert.Contains(displayed.Categories, x => x.Id == "empty");
        Assert.Contains(displayed.Categories, x => x.Id == "manual");
        Assert.DoesNotContain(displayed.Categories, x => x.Id == FunctionalCategories.Games);
        var restoredSettings = await restarted.LoadSettingsAsync();
        Assert.Equal(settings.Sources, restoredSettings!.Sources);
        var repeated = await service.RefreshAsync(refreshed.Catalog, settings);
        Assert.Equal(refreshed.Catalog.Categories, repeated.Catalog.Categories);
        Assert.Equal(refreshed.Catalog.Items, repeated.Catalog.Items);
        await using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly");
        await connection.OpenAsync();
        using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        Assert.Equal(1L, await version.ExecuteScalarAsync());
    }

    [Fact]
    public void EmptyDefaultGroupsAreHiddenButRenamedGroupsAndManualBucketStayVisible()
    {
        var renamed = FunctionalCategories.All.Single(c => c.Id == FunctionalCategories.Games) with { Name = "我的游戏库" };
        var catalog = new CatalogSnapshot([renamed, .. FunctionalCategories.All.Where(c => c.Id != renamed.Id),
            new("manual", "我的快捷方式", "#B7A7ED")], []);
        var displayed = CatalogProjector.Apply(catalog, []);
        Assert.Equal(new[] { renamed.Id, "manual" }, displayed.Categories.Select(c => c.Id));
        Assert.Equal(renamed, displayed.Categories[0]);
        Assert.Equal(9, catalog.Categories.Count); // Visibility is a projection, not deletion from storage.
    }

    [Fact]
    public void RefreshKeepsExistingCategoryOrderNamesAndColors()
    {
        Category[] arranged = [new("personal", "常用", "#123456"),
            FunctionalCategories.All.Single(c => c.Id == FunctionalCategories.Office),
            FunctionalCategories.All.Single(c => c.Id == FunctionalCategories.Games) with { Name = "我的游戏库" }];
        var merged = FunctionalCategories.Merge(arranged, []);
        Assert.Equal(arranged, merged.Take(arranged.Length));
        Assert.Equal(merged.Count, merged.Select(c => c.Id).Distinct().Count());
    }

    private static string CreateDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
