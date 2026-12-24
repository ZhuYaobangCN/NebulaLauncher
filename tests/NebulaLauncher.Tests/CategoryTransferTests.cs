using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class CategoryTransferTests
{
    [Fact]
    public async Task TransferPreservesOldOverridesAndScopedPositionsAcrossReload()
    {
        var catalog = DemoCatalog.Create(); var item = catalog.Items.First();
        var target = catalog.Categories.First(c => c.Id != item.CategoryId);
        var custom = new UserCustomization(item.Id, "自定名称", item.CategoryId, new(0.2, 0.3));
        var sourcePosition = new UserCustomization(LayoutCustomizations.ApplicationKey(item.CategoryId, item.Id), Position: new(2, 1));
        var targetPosition = new UserCustomization(LayoutCustomizations.ApplicationKey(target.Id, item.Id), Position: new(-2, 1));
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine("work", "test-data");
        var path = Path.GetFullPath(Path.Combine(root, Guid.NewGuid().ToString("N"), "launcher.db"));
        var store = new SqliteLauncherStore(path); await store.InitializeAsync();
        await store.SaveCatalogAsync(catalog); await store.SaveCustomizationsAsync([custom, sourcePosition, targetPosition]);
        var model = Model(catalog, await store.LoadCustomizationsAsync());
        model.SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes);
        model.Open(); model.Expand(item.CategoryId); model.ToggleEditing();
        Assert.True(await model.MoveToCategoryAsync(model.Tiles.Single(t => t.Id == item.Id), target.Id));
        Assert.DoesNotContain(model.Tiles, t => t.Id == item.Id);
        var reopened = new SqliteLauncherStore(path); await reopened.InitializeAsync();
        var saved = await reopened.LoadCustomizationsAsync();
        Assert.Contains(custom with { CategoryId = target.Id }, saved);
        Assert.Contains(sourcePosition, saved); Assert.Contains(targetPosition, saved);
        var refreshed = await new LauncherCatalogService(reopened, new FixedDiscovery(catalog.Items)).RefreshAsync(catalog,
            new() { Sources = [new(item.SourceId, "fixture", "", item.CategoryId)] });
        var restored = Model(refreshed.Catalog, saved);
        restored.Open(); restored.Expand(target.Id);
        Assert.Contains(restored.Tiles, t => t.Id == item.Id && t.Name == "自定名称");
    }

    [Fact]
    public async Task TransferCanPopulateAnUnusedDefaultCategoryButCannotUseHiddenOrSameCategory()
    {
        var category = FunctionalCategories.All.First();
        var target = FunctionalCategories.All.Last();
        var item = new LauncherItem("fixture", "工具", category.Id, "fixture", new(LaunchTargetKind.Executable, ""));
        var model = Model(new(FunctionalCategories.All, [item]), [new(VisibilityCustomizations.CategoryKey(FunctionalCategories.Office), Hidden: true)]);
        model.Open(); Assert.Single(model.Tiles);
        model.Expand(category.Id); model.ToggleEditing();
        var tile = model.Tiles.Single(t => !t.IsCategory);
        Assert.Contains(model.TransferCategories, c => c.Id == target.Id);
        Assert.False(await model.MoveToCategoryAsync(tile, category.Id));
        Assert.False(await model.MoveToCategoryAsync(tile, FunctionalCategories.Office));
        Assert.False(await model.MoveToCategoryAsync(tile, "missing"));
        Assert.True(await model.MoveToCategoryAsync(tile, target.Id));
        Assert.Single(model.Tiles); Assert.Equal(target.Id, model.Tiles[0].Id);
        Assert.True(model.IsEditing);
    }

    [Fact]
    public async Task FailedTransferKeepsSourceAndEditingGuardsRejectStaleTiles()
    {
        var catalog = DemoCatalog.Create(); var item = catalog.Items.First();
        var target = catalog.Categories.First(c => c.Id != item.CategoryId).Id;
        var model = Model(catalog); model.Open(); model.Expand(item.CategoryId);
        var stale = model.Tiles.Single(t => t.Id == item.Id);
        Assert.False(await model.MoveToCategoryAsync(stale, target));
        model.ToggleEditing();
        Assert.False(await model.MoveToCategoryAsync(stale, target));
        Assert.False(await model.MoveToCategoryAsync(model.Tiles.Single(t => t.IsCategory), target));
        var tile = model.Tiles.Single(t => t.Id == item.Id);
        model.SaveLayoutAsync = _ => throw new IOException("fixture");
        Assert.False(await model.MoveToCategoryAsync(tile, target));
        Assert.Contains(tile, model.Tiles); Assert.False(model.IsSavingLayout);
    }

    private static MainViewModel Model(CatalogSnapshot catalog, IReadOnlyList<UserCustomization>? custom = null) =>
        new(catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true, custom);
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Do not launch test items."); }
    private sealed class FixedDiscovery(IReadOnlyList<LauncherItem> items) : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult(items, []));
    }
}
