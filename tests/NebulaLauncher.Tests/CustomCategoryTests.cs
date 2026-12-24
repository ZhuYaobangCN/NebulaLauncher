using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class CustomCategoryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("一\n二")]
    [InlineData("分类\t名称")]
    public async Task InvalidNamesNeverReachStorage(string? name)
    {
        var model = Model(DemoCatalog.Create()); model.Open();
        model.SaveCatalogAsync = _ => throw new Xunit.Sdk.XunitException("Invalid name reached storage.");
        Assert.False(await model.AddCategoryAsync(name)); Assert.Equal(4, model.Tiles.Count);
        Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public void NamesAreTrimmedBoundedAndIndependentOfDefaultCategoryIdentity()
    {
        var catalog = new CatalogSnapshot(FunctionalCategories.All, []);
        var games = CustomCategories.Create(catalog, "  游戏  ");
        Assert.Equal("游戏", games.Name); Assert.NotEqual(FunctionalCategories.Games, games.Id);
        Assert.False(FunctionalCategories.IsDefault(games));
        Assert.Equal(40, CustomCategories.Create(catalog, new string('中', 40)).Name.Length);
        Assert.Throws<ArgumentException>(() => CustomCategories.Create(catalog, new string('中', 41)));
        var named = catalog with { Categories = [.. catalog.Categories, games, new("custom:test", "My Tools", "#87CBB7")] };
        Assert.Throws<ArgumentException>(() => CustomCategories.Create(named, "游戏"));
        Assert.Throws<ArgumentException>(() => CustomCategories.Create(named, " my tools "));
    }

    [Fact]
    public async Task NewCategorySurvivesReloadRefreshTransferAndHideRestore()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine("work", "test-data");
        var store = new SqliteLauncherStore(Path.GetFullPath(Path.Combine(root, Guid.NewGuid().ToString("N"), "launcher.db")));
        await store.InitializeAsync();
        var source = DemoCatalog.Create(); var item = source.Items.First();
        var oldOverride = new UserCustomization(item.Id, "旧名称", Position: new(.2, .3));
        await store.SaveCustomizationsAsync([oldOverride]);
        var model = Model(source, [oldOverride]);
        model.SaveCatalogAsync = snapshot => store.SaveCatalogAsync(snapshot);
        model.SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes);
        model.Open();
        Assert.True(await model.AddCategoryAsync("  我的游戏  "));
        var created = model.Tiles.Single(t => t.Name == "我的游戏");
        Assert.Equal("00 个应用", created.Detail);
        var saved = await store.LoadCatalogAsync();
        Assert.Equal(source.Categories, saved.Categories.Take(source.Categories.Count));
        Assert.Equal(source.Items, saved.Items);
        var refreshed = await new LauncherCatalogService(store, new EmptyDiscovery()).RefreshAsync(saved, new());
        model.SetCatalog(refreshed.Catalog);
        Assert.Contains(model.Tiles, t => t.Id == created.Id);
        model.Expand(item.CategoryId); model.ToggleEditing();
        Assert.Contains(model.TransferCategories, c => c.Id == created.Id);
        Assert.True(await model.MoveToCategoryAsync(model.Tiles.Single(t => t.Id == item.Id), created.Id));
        var overrides = await store.LoadCustomizationsAsync();
        Assert.Contains(oldOverride with { CategoryId = created.Id }, overrides);
        var restored = Model(await store.LoadCatalogAsync(), overrides); restored.Open(); restored.Expand(created.Id);
        Assert.Contains(restored.Tiles, t => t.Id == item.Id && t.Name == "旧名称");
        restored.Back(); restored.ToggleEditing();
        Assert.True(await restored.RemoveTileAsync(restored.Tiles.Single(t => t.Id == created.Id)));
        Assert.False(await restored.AddCategoryAsync("我的游戏"));
        Assert.True(await restored.RestoreEntryAsync(restored.HiddenEntries.Single()));
        Assert.Contains(restored.Tiles, t => t.Id == created.Id);
    }

    [Fact]
    public async Task SaveFailureAndConcurrentRequestsDoNotCreatePhantomCategories()
    {
        var model = Model(DemoCatalog.Create()); model.Open(); model.Expand("create");
        var before = model.Tiles; var pending = new TaskCompletionSource();
        model.SaveCatalogAsync = _ => pending.Task;
        var saving = model.AddCategoryAsync("新分类");
        Assert.True(model.IsSavingLayout); Assert.False(await model.AddCategoryAsync("另一个"));
        Assert.DoesNotContain(model.TransferCategories, c => c.Name == "新分类");
        pending.SetException(new IOException("fixture write failure"));
        Assert.False(await saving); Assert.Same(before, model.Tiles); Assert.False(model.IsSavingLayout);
        Assert.Contains("fixture write failure", model.Status);
        model.SaveCatalogAsync = _ => Task.CompletedTask;
        Assert.True(await model.AddCategoryAsync("新分类"));
        Assert.Equal("create", model.Session.ActiveCategoryId);
        Assert.Contains(model.TransferCategories, c => c.Name == "新分类");
    }

    private static MainViewModel Model(CatalogSnapshot catalog, IReadOnlyList<UserCustomization>? custom = null) =>
        new(catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true, custom);
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch test entries."); }
    private sealed class EmptyDiscovery : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult([], []));
    }
}
