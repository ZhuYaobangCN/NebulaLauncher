using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class LayoutHistoryTests
{
    [Fact]
    public async Task CategoryMoveUndoRedoAndResetAreSavedAndResetIsUndoable()
    {
        var model = Create(); model.Open(); model.ToggleEditing(); var tile = model.Tiles[0]; var original = tile.Placement.Center;
        var destination = new LayoutPoint(original.X - 20, original.Y - 8);
        Assert.True(await model.MoveTileAsync(tile, destination)); Assert.True(model.CanUndoLayout);
        Assert.True(await model.UndoLayoutAsync()); Assert.Equal(original, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.True(await model.RedoLayoutAsync()); Assert.Equal(destination, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.True(await model.ResetLayoutAsync()); Assert.Equal(original, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        Assert.True(await model.UndoLayoutAsync()); Assert.Equal(destination, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
        model.Hide(); Assert.False(await model.UndoLayoutAsync()); model.Open(); model.OpenSettings(); Assert.True(model.CanUndoLayout);
    }

    [Fact]
    public async Task ApplicationSwapUndoUsesOneAtomicSaveAndResetIsCategoryScoped()
    {
        var model = Create(); var saves = new List<IReadOnlyList<UserCustomization>>(); model.SaveLayoutAsync = rows => { saves.Add(rows); return Task.CompletedTask; };
        model.Open(); model.Expand("g"); model.ToggleEditing(); var a = model.Tiles.First(t => t.Id == "a"); var b = model.Tiles.First(t => t.Id == "b");
        Assert.True(await model.MoveTileAsync(a, b.Placement.Center)); Assert.Equal(2, saves[^1].Count);
        Assert.True(await model.UndoLayoutAsync()); Assert.Equal(2, saves[^1].Count); Assert.Equal(a.Placement.Center, model.Tiles.First(t => t.Id == "a").Placement.Center);
        Assert.True(await model.RedoLayoutAsync()); Assert.True(await model.ResetLayoutAsync());
        Assert.All(saves[^1], row => { Assert.Null(row.Position); Assert.True(LayoutCustomizations.IsApplicationPositionKey(row.ItemId, "g")); });
    }

    [Fact]
    public async Task TransfersAndHiddenEntriesCanBeUndoneWithoutLosingApplications()
    {
        var model = Create(); model.Open(); model.Expand("g"); model.ToggleEditing();
        Assert.True(await model.MoveToCategoryAsync(model.Tiles.First(t => t.Id == "a"), "h")); Assert.DoesNotContain(model.Tiles, t => t.Id == "a");
        Assert.True(await model.UndoLayoutAsync()); Assert.Contains(model.Tiles, t => t.Id == "a");
        Assert.True(await model.RemoveTileAsync(model.Tiles.First(t => t.Id == "a"))); Assert.Single(model.HiddenEntries);
        Assert.False(model.CanRedoLayout); Assert.True(await model.UndoLayoutAsync()); Assert.Empty(model.HiddenEntries);
        Assert.True(await model.RedoLayoutAsync()); Assert.Single(model.HiddenEntries);
        model.OpenSettings(); Assert.True(await model.RestoreEntryAsync(model.HiddenEntries[0]));
        Assert.True(await model.UndoLayoutAsync()); Assert.Single(model.HiddenEntries);
    }

    [Fact]
    public async Task FailedUndoKeepsHistoryAndCurrentLayoutAndFailedMoveCreatesNoHistory()
    {
        var model = Create(); model.Open(); model.ToggleEditing(); var tile = model.Tiles[0]; var destination = new LayoutPoint(tile.Placement.Center.X - 20, tile.Placement.Center.Y - 8);
        model.SaveLayoutAsync = _ => throw new IOException("fixture"); Assert.False(await model.MoveTileAsync(tile, destination)); Assert.False(model.CanUndoLayout);
        model.SaveLayoutAsync = _ => Task.CompletedTask; Assert.True(await model.MoveTileAsync(tile, destination));
        model.SaveLayoutAsync = _ => throw new IOException("fixture"); Assert.False(await model.UndoLayoutAsync()); Assert.True(model.CanUndoLayout); Assert.False(model.CanRedoLayout);
        Assert.Equal(destination, model.Tiles.First(t => t.Id == tile.Id).Placement.Center);
    }

    [Fact]
    public void UndoPatchesOnlyChangedLayoutFieldsAndKeepsLaterRulesAndUnknownFields()
    {
        var old = new UserCustomization("a", CategoryId: "g"); var history = new LayoutHistory(2);
        history.Record("move", new Dictionary<string, UserCustomization> { ["a"] = old }, [old with { CategoryId = "h" }]);
        var current = old with { CategoryId = "h", NetworkRule = new(NetworkConditionKind.ProxyOff), InputRule = new("p", "English"), LaunchOptions = new() { Arguments = "--new" },
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(19) } };
        var changed = Assert.Single(history.Undo!.Apply(new Dictionary<string, UserCustomization> { ["a"] = current }, true));
        Assert.Equal("g", changed.CategoryId); Assert.Equal(current.NetworkRule, changed.NetworkRule); Assert.Equal(current.InputRule, changed.InputRule); Assert.Equal(current.LaunchOptions, changed.LaunchOptions);
        Assert.Equal(19, changed.AdditionalData!["future"].GetInt32());
    }

    [Fact]
    public async Task ResetPositionNullReloadsInSchemaOneAndSearchDoesNotChangeLayouts()
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "history-" + Guid.NewGuid().ToString("N"));
        var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var model = Create(); model.SaveLayoutAsync = rows => store.SaveCustomizationsAsync(rows); model.Open(); model.ToggleEditing(); var tile = model.Tiles[0];
        Assert.True(await model.MoveTileAsync(tile, new(tile.Placement.Center.X - 20, tile.Placement.Center.Y - 8)));
        Assert.True(await model.ResetLayoutAsync()); Assert.Null(Assert.Single(await store.LoadCustomizationsAsync()).Position);
        Assert.True(await model.UndoLayoutAsync()); Assert.NotNull(Assert.Single(await store.LoadCustomizationsAsync()).Position);
        model.ToggleEditing(); model.SearchInitial('w'); model.OpenSettings(); Assert.False(model.CanResetLayout); Assert.False(await model.ResetLayoutAsync());
    }

    private static MainViewModel Create() => new(new([new("g", "办公", "#73A6BB"), new("h", "其他", "#79BDAD")],
        [new("a", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")), new("b", "WPS", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]),
        new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch in history checks."); }
}
