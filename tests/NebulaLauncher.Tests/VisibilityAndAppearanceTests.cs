using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class VisibilityAndAppearanceTests
{
    [Fact]
    public async Task RemovalRequiresEditingAndPreservesCategoryApplicationsAndPositionsForRestore()
    {
        var model = Model();
        model.Open();
        Assert.False(await model.RemoveTileAsync(model.Tiles[0]));
        model.ToggleEditing();
        var category = model.Tiles[0];
        var point = new LayoutPoint(category.Placement.Center.X + 22, category.Placement.Center.Y + 10);
        Assert.Equal(point, Assert.IsType<TileMove>(model.PreviewMove(category, point)).Center);
        Assert.True(await model.MoveTileAsync(category, point));
        category = model.Tiles[0];
        Assert.True(await model.RemoveTileAsync(category));
        Assert.DoesNotContain(model.Tiles, t => t.Id == category.Id);
        Assert.False(await model.RemoveTileAsync(category));
        Assert.True(await model.RestoreEntryAsync(Assert.Single(model.HiddenEntries)));
        Assert.Equal(point, model.Tiles.Single(t => t.Id == category.Id).Placement.Center);
        model.ToggleEditing();
        model.Expand(category.Id);
        Assert.True(model.Tiles.Count > 1);
        model.ToggleEditing();
        Assert.False(await model.RemoveTileAsync(model.Tiles.Single(t => t.IsSelected)));
    }

    [Fact]
    public async Task ApplicationRestorePreservesOverridesAndIndependentCategoryHiding()
    {
        var catalog = DemoCatalog.Create();
        var item = catalog.Items.First();
        var original = new UserCustomization(item.Id, "自定名称", item.CategoryId, new(0.2, 0.3));
        List<UserCustomization> saved = [];
        var model = Model(catalog, [original]);
        model.SaveLayoutAsync = changes => { saved.AddRange(changes); return Task.CompletedTask; };
        model.Open(); model.Expand(item.CategoryId); model.ToggleEditing();
        Assert.True(await model.RemoveTileAsync(model.Tiles.Single(t => t.Id == item.Id)));
        Assert.Equal(original with { Hidden = true }, saved.Last());
        model.Back(); model.ToggleEditing();
        Assert.True(await model.RemoveTileAsync(model.Tiles.Single(t => t.Id == item.CategoryId)));
        Assert.Equal(2, model.HiddenEntries.Count);
        Assert.True(await model.RestoreEntryAsync(model.HiddenEntries.Single(e => e.IsCategory)));
        model.ToggleEditing(); model.Expand(item.CategoryId);
        Assert.DoesNotContain(model.Tiles, t => t.Id == item.Id);
        model.ToggleEditing();
        Assert.True(await model.RestoreEntryAsync(Assert.Single(model.HiddenEntries)));
        Assert.Contains(model.Tiles, t => t.Id == item.Id && t.Name == "自定名称");
        Assert.Equal(original, saved.Last());
    }

    [Fact]
    public async Task FailedRemovalAndRestoreKeepTheirPriorState()
    {
        var model = Model(); model.Open(); model.ToggleEditing();
        var tile = model.Tiles[0];
        model.SaveLayoutAsync = _ => throw new IOException("fixture");
        Assert.False(await model.RemoveTileAsync(tile));
        Assert.Contains(tile, model.Tiles); Assert.Empty(model.HiddenEntries);
        model.SaveLayoutAsync = null;
        Assert.True(await model.RemoveTileAsync(tile));
        model.SaveLayoutAsync = _ => throw new IOException("fixture");
        Assert.False(await model.RestoreEntryAsync(Assert.Single(model.HiddenEntries)));
        Assert.DoesNotContain(model.Tiles, t => t.Id == tile.Id);
        Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task EmptyOverviewStillAllowsRestoration()
    {
        var model = Model(); model.Open(); model.ToggleEditing();
        while (model.Tiles.Count > 0) Assert.True(await model.RemoveTileAsync(model.Tiles[0]));
        Assert.True(model.IsEditing);
        Assert.NotEmpty(model.HiddenEntries);
        Assert.True(await model.RestoreEntryAsync(model.HiddenEntries[0]));
        Assert.Single(model.Tiles);
    }

    [Fact]
    public async Task HiddenEntriesAndTransparencySurviveSchemaOneReloadAndRefresh()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine("work", "test-data");
        var path = Path.GetFullPath(Path.Combine(root, Guid.NewGuid().ToString("N"), "launcher.db"));
        var store = new SqliteLauncherStore(path); await store.InitializeAsync();
        var catalog = DemoCatalog.Create(); var item = catalog.Items.First();
        await store.SaveCatalogAsync(catalog);
        await store.SaveCustomizationsAsync([new(item.Id, "自定名称", Hidden: true),
            new(VisibilityCustomizations.CategoryKey(item.CategoryId), Hidden: true)]);
        var settings = new LauncherSettings { TransparencyPercent = 57, CenterCursorOnOpen = false,
            Sources = [new(item.SourceId, "fixture", "", item.CategoryId)] };
        await store.SaveSettingsAsync(settings);
        var reopened = new SqliteLauncherStore(path); await reopened.InitializeAsync();
        var refreshed = await new LauncherCatalogService(reopened, new FixedDiscovery(catalog.Items))
            .RefreshAsync(await reopened.LoadCatalogAsync(), (await reopened.LoadSettingsAsync())!);
        var custom = await reopened.LoadCustomizationsAsync();
        Assert.Contains(refreshed.Catalog.Items, i => i.Id == item.Id);
        var visible = CatalogProjector.Apply(refreshed.Catalog, custom);
        Assert.DoesNotContain(visible.Categories, c => c.Id == item.CategoryId);
        Assert.DoesNotContain(visible.Items, i => i.Id == item.Id);
        var restored = CatalogProjector.Apply(refreshed.Catalog, custom.Select(c => c with { Hidden = false }).ToArray());
        Assert.Contains(restored.Items, i => i.Id == item.Id && i.Name == "自定名称");
        Assert.Equal(57, (await reopened.LoadSettingsAsync())!.TransparencyPercent);
        Assert.False((await reopened.LoadSettingsAsync())!.CenterCursorOnOpen);
    }

    [Fact]
    public async Task TransparencyCoalescesAndRollsBackFailedWrites()
    {
        var model = Model();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<double> saved = [];
        model.SaveTransparencyAsync = async p => { saved.Add(p); if (p == 30) await gate.Task; };
        var first = model.SetTransparencyAsync(30);
        var middle = model.SetTransparencyAsync(40);
        var last = model.SetTransparencyAsync(60);
        Assert.Equal(0.4, model.SceneOpacity, 8);
        gate.SetResult();
        await Task.WhenAll(first, middle, last);
        Assert.Equal(new double[] { 30, 60 }, saved);
        Assert.Equal(60, model.Settings.TransparencyPercent);
        model.SaveTransparencyAsync = _ => throw new IOException("fixture");
        await model.SetTransparencyAsync(70);
        Assert.Equal(60, model.TransparencyPercent);
        Assert.Contains("未保存", model.Status);
    }

    [Fact]
    public async Task OldPayloadDefaultsAndTransparencyRangeAreCompatible()
    {
        Assert.False(JsonSerializer.Deserialize<UserCustomization>("{\"ItemId\":\"old\"}")!.Hidden);
        Assert.Equal(20, JsonSerializer.Deserialize<LauncherSettings>("{}")!.TransparencyPercent);
        var model = Model();
        await model.SetTransparencyAsync(100); Assert.Equal(80, model.TransparencyPercent);
        await model.SetTransparencyAsync(-1); Assert.Equal(0, model.TransparencyPercent);
        await model.SetTransparencyAsync(double.NaN); Assert.Equal(0, model.TransparencyPercent);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LauncherSettings { TransparencyPercent = double.NaN }.Validate());
    }

    private static MainViewModel Model(CatalogSnapshot? catalog = null, IReadOnlyList<UserCustomization>? custom = null) =>
        new(catalog ?? DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true, custom);
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("No launching in tests."); }
    private sealed class FixedDiscovery(IReadOnlyList<LauncherItem> items) : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult(items, []));
    }
}
