using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class InteractionTests
{
    [Fact]
    public void ExpansionShrinksSelectedCategoryAtItsOriginalPositionAndHidesAllOthers()
    {
        var model = CreateModel();
        model.Open();
        var before = model.Tiles.First();
        model.Expand(before.Id);
        var selected = Assert.Single(model.Tiles, x => x.IsCategory);
        Assert.True(selected.IsSelected);
        Assert.Equal(before.Placement.Center, selected.Placement.Center);
        Assert.True(selected.Placement.Radius < before.Placement.Radius);
        Assert.Equal(8, model.Tiles.Count(x => !x.IsCategory));
    }

    [Theory]
    [InlineData(8, 800, 432)]
    [InlineData(9, 1280, 552)]
    [InlineData(9, 1920, 912)]
    public void DenseOverviewStillShrinksItsSelectedCategory(int count, double width, double height)
    {
        var catalog = DemoCatalog.Create();
        var categories = Enumerable.Range(0, count).Select(i => new Category($"category:{i}", $"分类 {i}", "#87CBB7")).ToArray();
        var model = new MainViewModel(catalog with { Categories = categories, Items = [] }, new(), new HoneycombLayoutEngine(), new RecordingLauncher(), true);
        model.Open();
        model.SetViewport(new(width, height));
        var original = model.Tiles.First();
        model.Expand(original.Id);
        var selected = Assert.Single(model.Tiles);
        Assert.True(selected.Placement.Radius < original.Placement.Radius);
        Assert.Equal(original.Placement.Center, selected.Placement.Center);
    }

    [Fact]
    public void ExpandedSessionCannotSwitchToAnInvisibleCategory()
    {
        var model = CreateModel();
        model.Open();
        model.Expand("create");
        model.Expand("build");
        Assert.Equal("create", model.Session.ActiveCategoryId);
        Assert.Equal(LauncherStage.Category, model.Session.Stage);
        model.Back();
        Assert.Equal(4, model.Tiles.Count);
        Assert.All(model.Tiles, tile => Assert.True(tile.IsCategory));
    }

    [Fact]
    public void SuccessfulLaunchHidesButFailedLaunchKeepsTheSceneAvailable()
    {
        var launcher = new RecordingLauncher();
        var model = CreateModel(launcher);
        model.Open();
        model.Expand("create");
        var app = model.Tiles.First(x => !x.IsCategory);
        launcher.Fail = true;
        model.Activate(app);
        Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.Contains("测试失败", model.Status);
        launcher.Fail = false;
        model.Activate(app);
        Assert.Equal(app.Id, launcher.LastId);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open();
        Assert.Null(model.Session.ActiveCategoryId);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    private static MainViewModel CreateModel(RecordingLauncher? launcher = null) => new(
        DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), launcher ?? new(), true);

    [Fact]
    public void SecondaryActionReturnsThenHidesAndSelectedCategoryIsOnlyALabel()
    {
        var model = CreateModel();
        model.Open();
        model.Expand("create");
        var selected = Assert.Single(model.Tiles, x => x.IsSelected);
        model.Activate(selected);
        Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.DoesNotContain("返回", selected.Detail);
        model.SecondaryAction();
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        model.SecondaryAction();
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open();
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    [Fact]
    public void RebuiltCategoryCannotHoverOrActivateUntilThePointerLeaves()
    {
        var guard = new HoverReentryGuard();
        guard.Reset("create");
        Assert.False(guard.CanEnter("create"));
        guard.PointerMoved("create");
        Assert.False(guard.CanEnter("create"));
        // A second synthetic MouseEnter still cannot rearm the category.
        Assert.False(guard.CanEnter("create"));
        guard.PointerMoved(null);
        Assert.True(guard.CanEnter("create"));
        guard.Reset("create");
        guard.PointerMoved("build");
        Assert.True(guard.CanEnter("build"));
        Assert.True(guard.CanEnter("create"));
        guard.Reset("build");
        guard.Reset();
        Assert.True(guard.CanEnter("build"));
    }

    [Fact]
    public void AStaleApplicationClickAfterReturningCannotLaunchAnything()
    {
        var launcher = new RecordingLauncher();
        var model = CreateModel(launcher);
        model.Open();
        model.Expand("create");
        var oldTile = model.Tiles.First(x => !x.IsCategory);
        model.SecondaryAction();
        model.Activate(oldTile);
        Assert.Null(launcher.LastId);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    private sealed class RecordingLauncher : IApplicationLauncher
    {
        public bool Fail { get; set; }
        public string? LastId { get; private set; }
        public void Launch(LauncherItem item)
        {
            if (Fail) throw new InvalidOperationException("测试失败");
            LastId = item.Id;
        }
    }
}
