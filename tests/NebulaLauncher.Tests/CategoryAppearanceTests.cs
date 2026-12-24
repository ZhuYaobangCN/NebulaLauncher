using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class CategoryAppearanceTests
{
    [Theory]
    [InlineData(null, "#123456")]
    [InlineData(" ", "#123456")]
    [InlineData("一\n二", "#123456")]
    [InlineData("组", null)]
    [InlineData("组", "123456")]
    [InlineData("组", "#12345")]
    [InlineData("组", "#12345678")]
    [InlineData("组", "#12G456")]
    [InlineData("组", "#１２３４５６")]
    public async Task InvalidAppearanceNeverReachesStorage(string? name, string? accent)
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var before = model.Tiles;
        model.SaveCatalogAsync = _ => throw new Xunit.Sdk.XunitException("Invalid appearance reached storage.");
        Assert.False(await model.UpdateCategoryAsync("custom:a", name, accent));
        Assert.Same(before, model.Tiles); Assert.False(model.IsSavingLayout);
        Assert.True(model.IsSettingsOpen);
    }

    [Fact]
    public void AppearanceKeepsIdentityAndRejectsNamesConflictingWithHiddenNondefaultGroups()
    {
        var source = Catalog();
        var updated = CategoryAppearance.Update(source, "custom:a", "  工作台  ", " #a1b2c3 ");
        Assert.Equal(new Category("custom:a", "工作台", "#A1B2C3"), updated);
        Assert.Throws<ArgumentException>(() => CategoryAppearance.Update(source, "custom:a", new string('中', 41), "#123456"));
        Assert.Throws<ArgumentException>(() => CategoryAppearance.Update(source, "missing", "组", "#123456"));
        Assert.Throws<ArgumentException>(() => CategoryAppearance.Update(source, "custom:a", " MY TOOLS ", "#123456"));
        // An automatic group has a stable identity independent of its label; custom groups may share its name.
        var automatic = CategoryAppearance.Update(source, FunctionalCategories.Office, "我的游戏", "#123456");
        Assert.True(FunctionalCategories.IsAutomatic(automatic));
        var renamedCatalog = source with { Categories = source.Categories.Select(c => c.Id == automatic.Id ? automatic : c).ToArray() };
        Assert.Equal("我的游戏", CustomCategories.Create(renamedCatalog, "我的游戏").Name);
        Assert.Equal("办公学习", CategoryAppearance.Update(source, "custom:a", "办公学习", "#123456").Name);
        Assert.Equal("我的游戏", CategoryAppearance.Update(source, "custom:a", "我的游戏", "#123456").Name);
    }

    [Fact]
    public async Task SuccessfulSavePublishesCompleteCatalogBeforeUpdatingCurrentScene()
    {
        var original = Catalog();
        var row = new UserCustomization("a", "自定名称", "custom:a", NetworkRule: new(NetworkConditionKind.ProxyOff))
        { AdditionalData = new() { ["futureRule"] = JsonSerializer.SerializeToElement("keep") } };
        var model = Model(original, [row]); model.Open(); model.Expand("custom:a"); model.OpenSettings();
        CatalogSnapshot? saved = null;
        model.SaveCatalogAsync = snapshot =>
        {
            saved = snapshot;
            Assert.Equal("我的应用", model.Heading); // No provisional appearance is published before persistence.
            return Task.CompletedTask;
        };
        Assert.True(await model.UpdateCategoryAsync("custom:a", "工作台", "#1a2b3c"));
        Assert.NotNull(saved);
        Assert.Equal(original.Categories.Select(c => c.Id), saved.Categories.Select(c => c.Id));
        Assert.Same(original.Items, saved.Items);
        Assert.Equal(original.Categories.Skip(1), saved.Categories.Skip(1));
        Assert.True(model.IsSettingsOpen); Assert.Equal("工作台", model.Heading);
        Assert.Equal("custom:a", model.Session.ActiveCategoryId);
        Assert.All(model.Tiles, t => Assert.Equal("#1A2B3C", t.Accent));
        Assert.Contains(model.Tiles, t => t.Id == "a" && t.Name == "自定名称");
        model.CloseSettings();
        await model.ActivateAsync(model.Tiles.Single(t => t.Id == "a"));
        Assert.True(model.IsLaunchPromptOpen); // Appearance does not drop the application's network guard.
    }

    [Fact]
    public async Task FailureConcurrentCallsAndNoChangesNeverPublishPhantomAppearance()
    {
        var model = Model(); model.Open();
        Assert.False(await model.UpdateCategoryAsync("custom:a", "关闭面板时不能改", "#123456"));
        model.OpenSettings(); var before = model.Tiles;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveCatalogAsync = _ => pending.Task;
        var first = model.UpdateCategoryAsync("custom:a", "新名称", "#123456");
        Assert.True(model.IsSavingLayout);
        Assert.False(await model.UpdateCategoryAsync("custom:a", "另一个名称", "#654321"));
        Assert.Equal("我的应用", model.ManagedCategories.Single(c => c.Id == "custom:a").Name);
        pending.SetException(new IOException("fixture write failure"));
        Assert.False(await first); Assert.Same(before, model.Tiles); Assert.False(model.IsSavingLayout);
        Assert.Contains("fixture write failure", model.Status);
        model.SaveCatalogAsync = _ => throw new Xunit.Sdk.XunitException("No-op reached storage.");
        Assert.True(await model.UpdateCategoryAsync("custom:a", " 我的应用 ", "#73a6bb"));
        Assert.Same(before, model.Tiles);
    }

    [Fact]
    public async Task HiddenCategoryRenamePreservesIndependentApplicationHidingAndCustomizations()
    {
        var visibility = new UserCustomization(VisibilityCustomizations.CategoryKey("custom:a"), Hidden: true);
        var application = new UserCustomization("a", "自定名称", "custom:a", Hidden: true)
        { LaunchOptions = new() { Arguments = "--keep" }, AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(42) } };
        var model = Model(Catalog(), [visibility, application]); model.Open(); model.OpenSettings();
        Assert.True(await model.UpdateCategoryAsync("custom:a", "隐私工具", "#C37DEC"));
        Assert.Contains(model.HiddenEntries, e => e.IsCategory && e.Name == "隐私工具");
        Assert.DoesNotContain(model.ManagedCategories, c => c.Id == "custom:a");
        Assert.False(await model.AddCategoryAsync("隐私工具")); // Hidden names remain reserved.
        Assert.True(await model.RestoreEntryAsync(model.HiddenEntries.Single(e => e.IsCategory)));
        model.CloseSettings(); model.Expand("custom:a");
        Assert.DoesNotContain(model.Tiles, t => t.Id == "a");
        model.ToggleEditing();
        UserCustomization? restored = null;
        model.SaveLayoutAsync = changes => { restored = Assert.Single(changes); return Task.CompletedTask; };
        Assert.True(await model.RestoreEntryAsync(Assert.Single(model.HiddenEntries)));
        Assert.Equal(application with { Hidden = false }, restored);
        Assert.Contains(model.Tiles, t => t.Id == "a" && t.Accent == "#C37DEC");
    }

    [Fact]
    public async Task RenamedAutomaticGroupsKeepPresentationWithoutFreezingAutomaticClassificationAfterReload()
    {
        var path = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data",
            "appearance-" + Guid.NewGuid().ToString("N"), "launcher.db"));
        var store = new SqliteLauncherStore(path); await store.InitializeAsync();
        var automatic = new LauncherItem("auto", "Automatically found", FunctionalCategories.Office, "scan", new(LaunchTargetKind.Executable, "never.exe"));
        var moved = automatic with { Id = "moved", Name = "Moved application" };
        var manual = automatic with { Id = "manual", SourceId = "manual", CategoryId = "custom:a" };
        var original = Catalog() with { Items = [automatic, moved, manual] };
        var row = new UserCustomization(moved.Id, "人工名称", "custom:a", Hidden: true)
        { AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(7) } };
        await store.SaveCatalogAsync(original); await store.SaveCustomizationsAsync([row]);
        var model = Model(original, [row]); model.Open(); model.OpenSettings();
        model.SaveCatalogAsync = snapshot => store.SaveCatalogAsync(snapshot);
        Assert.True(await model.UpdateCategoryAsync(FunctionalCategories.Office, "我的办公", "#46CEDE"));
        Assert.True(await model.UpdateCategoryAsync(FunctionalCategories.Other, "应用程序", "#87CBB7"));
        var reloaded = await store.LoadCatalogAsync();
        var discovered = new[] { automatic with { CategoryId = FunctionalCategories.Games }, moved with { CategoryId = FunctionalCategories.Games } };
        var settings = new LauncherSettings { Sources = [new("scan", "Fixture", "unused", FunctionalCategories.Other)] };
        var refreshed = await new LauncherCatalogService(store, new FixedDiscovery(discovered)).RefreshAsync(reloaded, settings);
        Assert.Equal(FunctionalCategories.Games, refreshed.Catalog.Items.Single(i => i.Id == automatic.Id).CategoryId);
        Assert.Contains(manual, refreshed.Catalog.Items);
        Assert.Equal(original.Categories.Select(c => c.Id), refreshed.Catalog.Categories.Select(c => c.Id));
        Assert.Contains(refreshed.Catalog.Categories, c => c.Id == FunctionalCategories.Office && c.Name == "我的办公" && c.Accent == "#46CEDE");
        Assert.Contains(refreshed.Catalog.Categories, c => c.Id == FunctionalCategories.Other && c.Name == "应用程序");
        var savedRow = Assert.Single(await store.LoadCustomizationsAsync());
        Assert.Equal(row.ItemId, savedRow.ItemId); Assert.Equal("custom:a", savedRow.CategoryId); Assert.True(savedRow.Hidden);
        Assert.Equal(7, savedRow.AdditionalData!["future"].GetInt32());
        var projection = CatalogProjector.Apply(refreshed.Catalog, [savedRow]);
        Assert.DoesNotContain(projection.Items, i => i.Id == moved.Id);
        Assert.Contains(projection.Categories, c => c.Id == FunctionalCategories.Office && c.Name == "我的办公");
    }

    [Fact]
    public void BackupKeepsAutomaticPresentationAndLocalIdentityWithoutRenamingIndependentCustomGroups()
    {
        var automatic = FunctionalCategories.All.Single(c => c.Id == FunctionalCategories.Games) with { Name = "收藏游戏", Accent = "#44CDEE" };
        var snapshot = new LauncherBackupSnapshot(new([automatic, new("custom:a", "收藏游戏", "#AB3CDE")], []), []);
        var clean = BackupCatalogMerge.Merge(new(CatalogSnapshot.Empty, []), snapshot);
        Assert.Equal(snapshot.Catalog.Categories, clean.Snapshot.Catalog.Categories);
        Assert.Empty(clean.Warnings);
        var local = new LauncherBackupSnapshot(new([automatic with { Name = "本地游戏", Accent = "#FFFFFF" }], []), []);
        var merged = BackupCatalogMerge.Merge(local, snapshot);
        Assert.Equal(local.Catalog.Categories[0], merged.Snapshot.Catalog.Categories[0]);
        Assert.Contains(merged.Snapshot.Catalog.Categories, c => c.Id == "custom:a" && c.Name == "收藏游戏");
        Assert.Empty(merged.Warnings);
    }

    private static CatalogSnapshot Catalog() => new(
        [new("custom:a", "我的应用", "#73A6BB"), new("custom:b", "My Tools", "#B7A7ED"), .. FunctionalCategories.All],
        [new("a", "Word", "custom:a", "manual", new(LaunchTargetKind.Executable, "fixture-never-run.exe"))]);
    private static MainViewModel Model(CatalogSnapshot? catalog = null, IReadOnlyList<UserCustomization>? custom = null) =>
        new(catalog ?? Catalog(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true, custom);
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch category fixtures."); }
    private sealed class FixedDiscovery(IReadOnlyList<LauncherItem> items) : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult(items, []));
    }
}
