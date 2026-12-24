using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class LayoutEditingTests
{
    [Fact]
    public void PointerThresholdPreservesGrabOffsetAndDoesNotTurnAJitterIntoADrag()
    {
        var drag = new PointerDrag(new(110, 105), new(100, 100));
        drag.Update(new(112, 106), 4, 4);
        Assert.False(drag.HasMoved);
        Assert.Equal(new(100, 100), drag.Center);
        drag.Update(new(135, 140), 4, 4);
        Assert.True(drag.HasMoved);
        Assert.Equal(new(125, 135), drag.Center);
    }

    [Fact]
    public async Task CategoryMovePersistsAcrossOpenAndResizeWithoutOverlap()
    {
        var model = Model();
        model.Open();
        model.ToggleEditing();
        var tile = model.Tiles[0];
        var destination = new LayoutPoint(tile.Placement.Center.X + 22, tile.Placement.Center.Y + 10);
        Assert.Equal(destination, Assert.IsType<TileMove>(model.PreviewMove(tile, destination)).Center);
        Assert.Null(model.PreviewMove(tile, new(640, 276)));
        Assert.Null(model.PreviewMove(tile, model.Tiles[1].Placement.Center));
        Assert.True(await model.MoveTileAsync(tile, destination));
        model.ToggleEditing();
        model.Expand(tile.Id);
        Assert.Equal(destination, model.ExpansionAnchor!.Value);
        model.Back();
        Assert.Equal(destination, model.Tiles[0].Placement.Center);
        model.SetViewport(new(800, 432));
        Assert.True(EditableLayout.CategoriesFit(model.Tiles.Select(t => t.Placement).ToArray(), new(800, 432), model.Settings.Layout));
        model.SetViewport(new(1280, 552));
        Assert.Equal(destination, model.Tiles[0].Placement.Center);
    }

    [Fact]
    public async Task EditingPreventsLaunchAndHoverExpansionAndRejectsStaleOrSelectedTiles()
    {
        var launcher = new RecordingLauncher();
        var model = Model(launcher);
        model.Open();
        var old = model.Tiles[0];
        model.ToggleEditing();
        model.Expand(old.Id);
        model.Activate(model.Tiles[0]);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        Assert.Null(model.PreviewMove(old, old.Placement.Center));
        model.ToggleEditing();
        model.Expand(old.Id);
        model.ToggleEditing();
        model.Activate(model.Tiles.First(t => !t.IsCategory));
        Assert.Equal(0, launcher.Calls);
        var selected = model.Tiles.Single(t => t.IsSelected);
        Assert.False(await model.MoveTileAsync(selected, new(100, 100)));
        model.SecondaryAction();
        Assert.False(model.IsEditing);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    [Fact]
    public async Task OccupiedApplicationCellSwapsOnlyTwoItemsAndSurvivesCatalogRefresh()
    {
        var model = Model();
        model.Open();
        model.Expand("create");
        model.ToggleEditing();
        var before = model.Tiles.Where(t => !t.IsCategory).ToArray();
        IReadOnlyList<UserCustomization>? writes = null;
        model.SaveLayoutAsync = changes => { writes = changes; return Task.CompletedTask; };
        Assert.True(await model.MoveTileAsync(before[0], before[1].Placement.Center));
        Assert.Equal(2, writes!.Count);
        Assert.Equal(before[1].Placement.Center, model.Tiles.Single(t => t.Id == before[0].Id).Placement.Center);
        Assert.Equal(before[0].Placement.Center, model.Tiles.Single(t => t.Id == before[1].Id).Placement.Center);
        foreach (var tile in before.Skip(2)) Assert.Equal(tile.Placement, model.Tiles.Single(t => t.Id == tile.Id).Placement);
        model.SetCatalog(DemoCatalog.Create());
        model.Expand("create");
        Assert.Equal(before[1].Placement.Center, model.Tiles.Single(t => t.Id == before[0].Id).Placement.Center);
    }

    [Fact]
    public async Task EmptyCellMoveAndOverflowKeepEveryApplicationAccessible()
    {
        var catalog = DemoCatalog.Create();
        var template = catalog.Items[0];
        catalog = catalog with { Items = Enumerable.Range(0, 160).Select(i => template with { Id = $"app:{i}" }).ToArray() };
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new RecordingLauncher(), true);
        model.Open();
        model.Expand(template.CategoryId);
        model.ToggleEditing();
        var tile = model.Tiles.First(t => !t.IsCategory);
        var options = model.Settings.Layout with { ApplicationRadius = tile.Placement.Radius };
        var target = FindEmptyCell(model, options, belowScene: true);
        var oldHeight = model.Extent.Height;
        Assert.True(await model.MoveTileAsync(tile, target));
        Assert.True(model.Extent.Height > oldHeight);
        Assert.Equal(160, model.Tiles.Count(t => !t.IsCategory));
        Assert.Equal(161, model.Tiles.Select(t => t.Placement.Center).Distinct().Count());
        model.SetViewport(new(800, 432));
        Assert.Equal(160, model.Tiles.Count(t => !t.IsCategory));
        Assert.Equal(161, model.Tiles.Select(t => t.Placement.Center).Distinct().Count());
        Assert.All(model.Tiles.Where(t => !t.IsCategory), t =>
        {
            Assert.InRange(t.Placement.Center.X, t.Placement.Radius, model.Extent.Width - t.Placement.Radius);
            Assert.InRange(t.Placement.Center.Y, t.Placement.Radius, model.Extent.Height - t.Placement.Radius);
        });
    }

    [Fact]
    public async Task FailedSaveKeepsOriginalLayoutAndConcurrentDropsAreBlocked()
    {
        var model = Model();
        model.Open();
        model.Expand("create");
        model.ToggleEditing();
        var before = model.Tiles.ToArray();
        var apps = before.Where(t => !t.IsCategory).ToArray();
        var pending = new TaskCompletionSource();
        model.SaveLayoutAsync = _ => pending.Task;
        var saving = model.MoveTileAsync(apps[0], apps[1].Placement.Center);
        Assert.True(model.IsSavingLayout);
        Assert.False(model.CanEditLayout);
        Assert.Null(model.PreviewMove(apps[1], apps[0].Placement.Center));
        model.ToggleEditing();
        Assert.True(model.IsEditing);
        pending.SetException(new IOException("磁盘写入失败"));
        Assert.False(await saving);
        Assert.Equal(before, model.Tiles);
        Assert.Contains("位置未保存", model.Status);
        Assert.False(model.IsSavingLayout);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.3, 1.5)]
    [InlineData(double.NaN, 1)]
    [InlineData(99999, 0)]
    public void InvalidStoredCellsFallBackToCompleteAutomaticLayout(double q, double r)
    {
        string[] ids = ["one", "two", "three"];
        var result = EditableLayout.ArrangeApplications(new HoneycombLayoutEngine(), ids, new(250, 200), new(800, 432),
            new(), new Dictionary<string, LayoutPoint> { ["one"] = new(q, r) });
        Assert.Equal(3, result.Tiles.Count);
        Assert.Equal(3, result.Tiles.Select(t => t.Center).Distinct().Count());
        Assert.All(result.Tiles, t => Assert.True(double.IsFinite(t.Center.X) && double.IsFinite(t.Center.Y)));
    }

    [Fact]
    public async Task VersionOneDatabaseRestoresMovesAndPreservesOldOverridesAfterScanning()
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data"),
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "layout.db");
        var store = new SqliteLauncherStore(path);
        await store.InitializeAsync();
        var catalog = DemoCatalog.Create();
        var app = catalog.Items[0];
        var old = new UserCustomization(app.Id, "人工名称", Position: new(0.25, 0.75));
        await store.SaveCustomizationAsync(old);
        await store.SaveSettingsAsync(new());
        await store.SaveCatalogAsync(catalog);
        var model = new MainViewModel(CatalogProjector.Apply(catalog, [old]), new(), new HoneycombLayoutEngine(), new RecordingLauncher(), false, [old])
        { SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes) };
        model.Open();
        model.ToggleEditing();
        var category = model.Tiles[0];
        var categoryPoint = new LayoutPoint(category.Placement.Center.X + 22, category.Placement.Center.Y + 10);
        Assert.Equal(categoryPoint, Assert.IsType<TileMove>(model.PreviewMove(category, categoryPoint)).Center);
        Assert.True(await model.MoveTileAsync(category, categoryPoint));
        model.ToggleEditing();
        model.Expand(app.CategoryId);
        model.ToggleEditing();
        var apps = model.Tiles.Where(t => !t.IsCategory).ToArray();
        Assert.True(await model.MoveTileAsync(apps[0], apps[1].Placement.Center));
        var expected = model.Tiles.ToDictionary(t => t.Id, t => t.Placement);

        var restarted = new SqliteLauncherStore(path);
        await restarted.InitializeAsync();
        var refresh = await new LauncherCatalogService(restarted, new EmptyDiscovery()).RefreshAsync(catalog,
            new() { Sources = [new(app.SourceId, "fixture", "unused", app.CategoryId)] });
        Assert.Contains(refresh.Catalog.Items, i => i.Id == apps[1].Id); // Position-only customization survives an exclusion.
        var saved = await restarted.LoadCustomizationsAsync();
        Assert.Contains(old, saved);
        var restored = new MainViewModel(CatalogProjector.Apply(await restarted.LoadCatalogAsync(), saved), new(),
            new HoneycombLayoutEngine(), new RecordingLauncher(), false, saved);
        restored.Open();
        Assert.Equal(categoryPoint, restored.Tiles[0].Placement.Center);
        restored.Expand(app.CategoryId);
        foreach (var tile in restored.Tiles.Where(t => t.Id == apps[0].Id || t.Id == apps[1].Id))
            Assert.Equal(expected[tile.Id], tile.Placement);
        Assert.Equal("人工名称", restored.Tiles.Single(t => t.Id == app.Id).Name);
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public async Task BatchSaveRollsBackIfAnySwapEntryFails()
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data"),
            Guid.NewGuid().ToString("N"));
        var store = new SqliteLauncherStore(Path.Combine(folder, "atomic.db"));
        await store.InitializeAsync();
        var original = new UserCustomization("first", Position: new(1, 2));
        await store.SaveCustomizationAsync(original);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveCustomizationsAsync([
            original with { Position = new(3, 4) }, new("second", Position: new(double.NaN, 0))]));
        Assert.Equal(original, Assert.Single(await store.LoadCustomizationsAsync()));
    }

    [Fact]
    public void VersionedKeysKeepCategoriesAndIdenticallyNamedItemsSeparate()
    {
        var itemId = "path:with:colon/中文%";
        Assert.Equal(itemId, LayoutCustomizations.ApplicationItemId(LayoutCustomizations.ApplicationKey("cat:a", itemId)));
        Assert.NotEqual(LayoutCustomizations.CategoryKey(itemId), LayoutCustomizations.ApplicationKey(itemId, itemId));
        Assert.NotEqual(LayoutCustomizations.ApplicationKey("a", itemId), LayoutCustomizations.ApplicationKey("b", itemId));
    }

    private static LayoutPoint FindEmptyCell(MainViewModel model, LayoutOptions options, bool belowScene)
    {
        for (var r = -50; r < 200; r++)
            for (var q = -100; q < 100; q++)
            {
                var point = EditableLayout.FromCell(new(q, r), model.ExpansionAnchor!.Value, options);
                if (belowScene && point.Y <= model.Extent.Height) continue;
                if (model.Tiles.Any(t => t.Placement.Center.DistanceTo(point) < 1)) continue;
                if (model.PreviewMove(model.Tiles.First(t => !t.IsCategory), point) is not null) return point;
            }
        throw new InvalidOperationException("No free fixture cell.");
    }

    private static MainViewModel Model(RecordingLauncher? launcher = null) =>
        new(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), launcher ?? new(), true);
    private sealed class RecordingLauncher : IApplicationLauncher
    {
        public int Calls { get; private set; }
        public void Launch(LauncherItem item) => Calls++;
    }
    private sealed class EmptyDiscovery : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult([], []));
    }
}
