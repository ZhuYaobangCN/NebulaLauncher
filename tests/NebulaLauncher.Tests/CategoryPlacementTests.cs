using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class CategoryPlacementTests
{
    [Fact]
    public void VisibleHexagonsWithSufficientGapAreNotRejectedByTheirBoundingCircles()
    {
        TilePlacement[] tiles = [new("a", new(250, 200), 76), new("b", new(400, 200), 76)];
        Assert.True(EditableLayout.CategoriesFit(tiles, new(1000, 800), new()));
    }

    [Fact]
    public void ADirectRouteToTheVisibleSideOfACategoryIsEnoughToHoverIt()
    {
        TilePlacement[] tiles = [new("near", new(320, 400), 40), new("far", new(220, 340), 40)];
        Assert.True(EditableLayout.CategoriesFit(tiles, new(1000, 800), new()));
    }

    [Fact]
    public void ObscuredRoutesAreAllowedWhileRealOverlapIsStillRejected()
    {
        Assert.True(EditableLayout.CategoriesFit([new("near", new(320, 400), 40), new("far", new(220, 400), 40)],
            new(1000, 800), new()));
        Assert.False(EditableLayout.CategoriesFit([new("a", new(250, 200), 76), new("b", new(370, 200), 76)],
            new(1000, 800), new()));
    }

    [Fact]
    public void PlacementReportsTheActualConstraintAndAllowsFloatingPointBoundaryNoise()
    {
        var viewport = new Viewport(1000, 800);
        var options = new LayoutOptions();
        var overlap = EditableLayout.CheckCategories([new("a", new(250, 200), 76), new("b", new(370, 200), 76)], viewport, options);
        Assert.Equal(CategoryPlacementIssue.Overlap, overlap.Issue);
        Assert.Equal("a", overlap.CategoryId);
        Assert.Equal("b", overlap.OtherId);
        Assert.Equal(CategoryPlacementIssue.CenterReserved,
            EditableLayout.CheckCategories([new("a", new(500, 400), 40)], viewport, options).Issue);
        Assert.Equal(CategoryPlacementIssue.OutsideBounds,
            EditableLayout.CheckCategories([new("a", new(20, 200), 40)], viewport, options).Issue);
        Assert.True(EditableLayout.CategoriesFit([new("a", new(250, 200), 76),
            new("b", new(250 + Math.Sqrt(3) * 76 + options.Gap - 1e-10, 200), 76)], viewport, options));
    }

    [Fact]
    public async Task AnObscuredCategoryLayoutCanBeSavedReloadedAndEditedAgain()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"), "obscured-layout.db");
        var store = new SqliteLauncherStore(path);
        await store.InitializeAsync();
        var catalog = new CatalogSnapshot([new("near", "前方分类", "#87CBB7"), new("far", "后方分类", "#87CBB7")], []);
        var model = CreateModel(catalog, []);
        model.SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes);
        model.Open();
        model.SetViewport(new(1000, 800));
        model.ToggleEditing();
        // Clear the destination before moving the far category through the original upper sector.
        Assert.True(await model.MoveTileAsync(model.Tiles[0], new(320, 250)));
        Assert.True(await model.MoveTileAsync(model.Tiles[1], new(120, 400)));
        Assert.NotNull(model.PreviewMove(model.Tiles[0], new(320, 400)));
        Assert.True(await model.MoveTileAsync(model.Tiles[0], new(320, 400)));
        model.ToggleEditing();

        var reopenedStore = new SqliteLauncherStore(path);
        await reopenedStore.InitializeAsync();
        var restored = CreateModel(catalog, await reopenedStore.LoadCustomizationsAsync());
        restored.SaveLayoutAsync = changes => reopenedStore.SaveCustomizationsAsync(changes);
        restored.Open();
        restored.SetViewport(new(1000, 800));
        Assert.Equal(new(320, 400), restored.Tiles[0].Placement.Center);
        Assert.Equal(new(120, 400), restored.Tiles[1].Placement.Center);
        restored.ToggleEditing();
        Assert.True(await restored.MoveTileAsync(restored.Tiles[0], new(320, 250)));
        Assert.Equal(new(120, 400), restored.Tiles[1].Placement.Center);
    }

    [Fact]
    public async Task MovingACategoryReleasesItsOldPositionForAnotherCategoryIncludingAfterRestart()
    {
        var catalog = new CatalogSnapshot([new("a", "A", "#87CBB7"), new("b", "B", "#87CBB7")], []);
        var saved = new Dictionary<string, UserCustomization>();
        var model = CreateModel(catalog, []);
        model.SaveLayoutAsync = changes =>
        {
            foreach (var change in changes) saved[change.ItemId] = change;
            return Task.CompletedTask;
        };
        model.Open();
        model.SetViewport(new(1000, 800));
        model.ToggleEditing();
        var dropY = model.RecentTopInset + model.Settings.Layout.Padding + model.Tiles[0].Placement.Radius + 20;
        Assert.True(await model.MoveTileAsync(model.Tiles[0], new(250, dropY)));
        Assert.True(await model.MoveTileAsync(model.Tiles[0], new(750, dropY)));
        Assert.NotNull(model.PreviewMove(model.Tiles[1], new(250, dropY)));
        Assert.True(await model.MoveTileAsync(model.Tiles[1], new(250, dropY)));
        Assert.Equal(750, model.Tiles[0].Placement.Center.X);
        Assert.Equal(dropY, model.Tiles[0].Placement.Center.Y, 9);
        Assert.Equal(250, model.Tiles[1].Placement.Center.X);
        Assert.Equal(dropY, model.Tiles[1].Placement.Center.Y, 9);
        var restarted = CreateModel(catalog, saved.Values.ToArray());
        restarted.Open();
        restarted.SetViewport(new(1000, 800));
        Assert.Equal(model.Tiles.Select(t => t.Placement), restarted.Tiles.Select(t => t.Placement));
    }

    private static MainViewModel CreateModel(CatalogSnapshot catalog, IReadOnlyList<UserCustomization> saved) =>
        new(catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true, saved);
    private sealed class NoLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Do not launch fixture applications.");
    }
}
