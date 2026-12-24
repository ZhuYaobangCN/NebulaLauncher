using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class QuickUndoTests
{
    [Fact]
    public async Task FinishingEditingKeepsQuickUndoAvailableAndExhaustingHistoryKeepsItVisible()
    {
        var model = Create(); model.Open();
        Assert.False(model.ShowQuickUndo);
        model.ToggleEditing();
        var tile = model.Tiles[0]; var original = tile.Placement.Center;
        Assert.True(await model.MoveTileAsync(tile, Destination(tile)));
        model.ToggleEditing();
        Assert.False(model.IsEditing); Assert.False(model.IsSettingsOpen);
        Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
        Assert.True(await model.UndoLayoutAsync());
        Assert.Equal(original, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.True(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        Assert.False(await model.UndoLayoutAsync());
        Assert.True(model.ShowQuickUndo);
    }

    [Fact]
    public async Task ReturningAndClosingSettingsKeepTheShortcutButNewOpeningKeepsOnlySettingsHistory()
    {
        var model = Create(); model.Open(); model.ToggleEditing();
        var tile = model.Tiles[0];
        Assert.True(await model.MoveTileAsync(tile, Destination(tile)));
        model.ToggleEditing(); model.Expand("g"); model.Back();
        Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
        Assert.True(model.OpenSettings()); model.CloseSettings();
        Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
        model.Hide();
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        model.Open();
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        Assert.True(model.OpenSettings()); Assert.True(model.CanUndoLayout);
        Assert.True(await model.UndoLayoutAsync());
        model.CloseSettings();
        Assert.True(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
    }

    [Fact]
    public async Task FailedAndUnchangedMovesDoNotRevealTheShortcut()
    {
        var model = Create(); model.Open(); model.ToggleEditing();
        var tile = model.Tiles[0]; var original = tile.Placement.Center;
        Assert.False(await model.MoveTileAsync(tile, original));
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        model.SaveLayoutAsync = _ => throw new IOException("fixture write failure");
        Assert.False(await model.MoveTileAsync(tile, Destination(tile)));
        Assert.Equal(original, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task LateSavePreservesTheChangeWithoutRevealingTheShortcutInANewOpening()
    {
        var model = Create(); model.Open(); model.ToggleEditing();
        var tile = model.Tiles[0]; var destination = Destination(tile);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => saved.Task;
        var moving = model.MoveTileAsync(tile, destination);
        Assert.True(model.IsSavingLayout); Assert.False(model.ShowQuickUndo);
        model.Hide(); model.Open();
        saved.SetResult(); Assert.True(await moving);
        Assert.Equal(destination, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        Assert.True(model.OpenSettings()); Assert.True(model.CanUndoLayout);
        model.CloseSettings(); Assert.False(model.ShowQuickUndo);
        model.SaveLayoutAsync = _ => Task.CompletedTask;
        model.ToggleEditing();
        var current = model.Tiles.First(t => t.Id == tile.Id);
        Assert.True(await model.MoveTileAsync(current, new(current.Placement.Center.X - 20, current.Placement.Center.Y + 8)));
        model.ToggleEditing();
        Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
    }

    [Fact]
    public async Task PendingUndoDisablesActionsAndFailureKeepsItsHistoryUntilSuccessfulRetry()
    {
        var model = Create(); model.Open(); model.ToggleEditing();
        var tile = model.Tiles[0]; var original = tile.Placement.Center; var destination = Destination(tile);
        Assert.True(await model.MoveTileAsync(tile, destination)); model.ToggleEditing();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => failed.Task;
        var undoing = model.UndoLayoutAsync();
        Assert.True(model.ShowQuickUndo); Assert.True(model.IsSavingLayout);
        Assert.False(model.CanUndoLayout); Assert.False(await model.UndoLayoutAsync());
        failed.SetException(new IOException("fixture undo failure")); Assert.False(await undoing);
        Assert.False(model.IsSavingLayout); Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
        Assert.Equal(destination, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => saved.Task;
        var retry = model.UndoLayoutAsync();
        model.Hide(); model.Open(); saved.SetResult(); Assert.True(await retry);
        Assert.Equal(original, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.False(model.ShowQuickUndo); Assert.False(model.CanUndoLayout);
        Assert.True(model.OpenSettings()); Assert.True(model.CanRedoLayout);
    }

    private static LayoutPoint Destination(SceneTile tile) => new(tile.Placement.Center.X - 20, tile.Placement.Center.Y - 8);
    private static MainViewModel Create() => new(new([new("g", "办公", "#73A6BB"), new("h", "其他", "#79BDAD")],
        [new("a", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")),
         new("b", "WPS", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]),
        new(), new HoneycombLayoutEngine(), new NoLaunch(), true);

    private sealed class NoLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Quick undo verification never launches applications.");
    }
}
