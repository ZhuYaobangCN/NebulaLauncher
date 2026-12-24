using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class WidgetPanelTests
{
    [Fact]
    public async Task LibrarySuspendsSearchNavigationLaunchAndRecentActivationWithoutChangingSelection()
    {
        var launcher = new CountingLauncher();
        var catalog = DemoCatalog.Create();
        var model = new MainViewModel(catalog, new() { RecentApplicationIds = [catalog.Items[0].Id] },
            new HoneycombLayoutEngine(), launcher, true);
        Assert.False(model.OpenWidgetLibrary());
        model.Open();
        Assert.True(model.SearchInitial('S'));
        var selected = model.KeyboardTileId;
        var tiles = model.Tiles.ToArray();
        Assert.NotEmpty(tiles);
        Assert.True(model.OpenWidgetLibrary());
        Assert.False(model.IsSceneInteractive);
        Assert.False(model.IsSettingsOpen);
        Assert.False(model.OpenSettings());
        Assert.False(model.CanActivateRecentApplications);
        Assert.False(model.SearchInitial('T'));
        Assert.False(model.SearchInitial('S'));
        Assert.False(model.MoveKeyboardSelection(TileDirection.Right));
        await model.ActivateKeyboardSelectionAsync();
        await model.ActivateAsync(tiles[0]);
        Assert.False(await model.ActivateRecentApplicationAsync(0));
        Assert.Equal(0, launcher.Count);
        Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.Equal('S', model.Session.SearchInitial);
        Assert.Equal(selected, model.KeyboardTileId);
        Assert.Equal(tiles, model.Tiles);

        model.CloseWidgetLibrary();
        Assert.True(model.IsSceneInteractive);
        Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.Equal('S', model.Session.SearchInitial);
        Assert.Equal(selected, model.KeyboardTileId);
        Assert.True(model.CanActivateRecentApplications);
        Assert.True(model.SearchInitial('S'));
    }

    [Fact]
    public void ClosingLibraryPreservesExpandedCategoryAndDoesNotEnterLayoutEditing()
    {
        var model = Model();
        model.Open(); model.Expand("create");
        var tiles = model.Tiles.ToArray();
        Assert.True(model.OpenWidgetLibrary());
        model.ToggleEditing();
        Assert.False(model.IsEditing);
        model.CloseWidgetLibrary();
        Assert.False(model.IsWidgetLibraryOpen);
        Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.Equal("create", model.Session.ActiveCategoryId);
        Assert.Equal(tiles, model.Tiles);
    }

    [Fact]
    public void LibraryCannotInterruptLayoutEditingOrAnotherSettingsPanel()
    {
        var model = Model();
        model.Open(); model.ToggleEditing();
        Assert.True(model.IsEditing);
        Assert.False(model.OpenWidgetLibrary());
        Assert.True(model.IsEditing);
        model.ToggleEditing();
        Assert.True(model.OpenSettings());
        Assert.False(model.OpenWidgetLibrary());
        Assert.True(model.IsSettingsOpen);
        model.CloseSettings();
        Assert.True(model.OpenWidgetLibrary());
    }

    [Fact]
    public void HidingClosesLibraryAndFreshOpeningRestoresSceneInput()
    {
        var model = Model();
        model.Open();
        Assert.True(model.OpenWidgetLibrary());
        model.Hide();
        Assert.False(model.IsWidgetLibraryOpen);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open();
        Assert.True(model.IsSceneInteractive);
        Assert.True(model.SearchInitial('S'));
    }

    [Fact]
    public void CatalogRefreshKeepsLibraryOpenAndRecentCommandAvailabilityNotifies()
    {
        var model = Model();
        var notifications = new List<string?>();
        model.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        model.Open();
        notifications.Clear();
        Assert.True(model.OpenWidgetLibrary());
        Assert.Contains(nameof(MainViewModel.CanActivateRecentApplications), notifications);
        model.SetCatalog(DemoCatalog.Create());
        Assert.True(model.IsWidgetLibraryOpen);
        Assert.False(model.IsSceneInteractive);
        notifications.Clear();
        model.CloseWidgetLibrary();
        Assert.Contains(nameof(MainViewModel.CanActivateRecentApplications), notifications);
    }

    private static MainViewModel Model() => new(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new CountingLauncher(), true);

    private sealed class CountingLauncher : IApplicationLauncher
    {
        public int Count { get; private set; }
        public void Launch(LauncherItem item) => Count++;
    }
}
