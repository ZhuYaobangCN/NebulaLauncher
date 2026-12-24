using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class SettingsInteractionTests
{
    [Fact]
    public async Task SettingsSuspendSceneActionsAndPreserveCurrentEditingContext()
    {
        var launcher = new CountingLauncher();
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), launcher, true);
        Assert.False(model.OpenSettings());
        model.Open(); model.OpenSettings(); model.Expand("create");
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        model.CloseSettings(); model.Expand("create");
        var tile = model.Tiles.First(t => !t.IsCategory);
        model.OpenSettings(); model.Activate(tile); model.ToggleEditing();
        Assert.Equal(0, launcher.Count); Assert.False(model.IsEditing);
        model.CloseSettings(); model.ToggleEditing(); tile = model.Tiles.First(t => !t.IsCategory);
        model.OpenSettings();
        Assert.Null(model.PreviewMove(tile, tile.Placement.Center));
        Assert.False(await model.RemoveTileAsync(tile));
        Assert.False(await model.MoveToCategoryAsync(tile, "build"));
        model.CloseSettings();
        Assert.True(model.IsEditing); Assert.Equal("create", model.Session.ActiveCategoryId);
        model.OpenSettings(); model.Hide(); model.Open();
        Assert.False(model.IsSettingsOpen); Assert.False(model.IsEditing); Assert.True(model.IsSceneInteractive);
    }

    [Fact]
    public async Task RestoreFromSettingsDoesNotEnableEditingAndRefreshKeepsPanelOpen()
    {
        var catalog = DemoCatalog.Create();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new CountingLauncher(), true,
            [new(VisibilityCustomizations.CategoryKey("create"), Hidden: true)]);
        model.Open(); var entry = Assert.Single(model.HiddenEntries);
        Assert.False(await model.RestoreEntryAsync(entry));
        model.OpenSettings();
        model.SaveLayoutAsync = _ => throw new IOException("fixture failure");
        Assert.False(await model.RestoreEntryAsync(entry)); Assert.NotEmpty(model.HiddenEntries);
        model.SaveLayoutAsync = _ => Task.CompletedTask;
        Assert.True(await model.RestoreEntryAsync(entry)); Assert.False(model.IsEditing);
        Assert.Contains(model.ManagedCategories, c => c.Id == "create");
        model.SetCatalog(catalog);
        Assert.True(model.IsSettingsOpen); Assert.False(model.IsSceneInteractive);
        Assert.True(await model.AddCategoryAsync("分类面板中新建"));
        Assert.Contains(model.ManagedCategories, c => c.Name == "分类面板中新建");
        Assert.True(model.IsSettingsOpen);
    }

    private sealed class CountingLauncher : IApplicationLauncher
    {
        public int Count { get; private set; }
        public void Launch(LauncherItem item) => Count++;
    }
}
