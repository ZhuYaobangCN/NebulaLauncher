using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Search;

namespace NebulaLauncher.Tests;

public sealed class SymbolSearchViewModelTests
{
    [Fact]
    public void SearchUsesCustomizedNamesAndVisibleCategoriesWithoutSavingCoordinates()
    {
        var categoryPosition = new LayoutPoint(.25, .35);
        var appPosition = new LayoutPoint(2, 1);
        var model = Model(new(), [new("letter", DisplayName: "①自定义名称"), new("hidden", Hidden: true),
            new(LayoutCustomizations.CategoryKey("one"), Position: categoryPosition),
            new(LayoutCustomizations.ApplicationKey("one", "number"), Position: appPosition)]);
        var saves = 0; model.SaveLayoutAsync = _ => { saves++; return Task.CompletedTask; };
        model.Open(); model.SetViewport(new(1280, 632));
        var categoryPlacements = model.Tiles.Select(tile => tile.Placement).ToArray();
        model.Expand("one");
        var applicationPlacement = model.Tiles.Single(tile => tile.Id == "number").Placement;
        model.Back();
        Assert.True(model.SearchInitial(InitialMatcher.SymbolInitial));
        Assert.Equal(new[] { "symbols", "number", "letter", "emoji" }.Order(), model.Tiles.Select(tile => tile.Id).Order());
        Assert.Equal(new[] { "分类一", "分类二" }, model.SearchGroups.Select(group => group.Name));
        Assert.Contains("数字/符号", model.Heading); Assert.Contains("数字/符号", model.KeyboardSelectionLabel);
        var before = model.Tiles;
        model.SetViewport(new(640, 384)); Assert.Equal(4, model.Tiles.Count);
        Assert.Equal(0, saves); Assert.NotSame(before, model.Tiles);
        model.SetViewport(new(1280, 632)); model.Back();
        Assert.Equal(categoryPlacements, model.Tiles.Select(tile => tile.Placement));
        model.Expand("one"); Assert.Equal(applicationPlacement, model.Tiles.Single(tile => tile.Id == "number").Placement);
    }

    [Fact]
    public void RepeatCyclesWithoutRebuildingAndLetterSwitchSelectsTheFirstResult()
    {
        var model = Model(new(), [new("hidden", Hidden: true)]); model.Open();
        Assert.True(model.SearchInitial(';'));
        var tiles = model.Tiles;
        var ids = tiles.OrderBy(tile => tile.Placement.Center.Y).ThenBy(tile => tile.Placement.Center.X).Select(tile => tile.Id).ToArray();
        Assert.Equal(ids[0], model.KeyboardTileId);
        Assert.True(model.SearchInitial(';', true)); Assert.Equal(ids[^1], model.KeyboardTileId);
        Assert.True(model.SearchInitial(';')); Assert.Equal(ids[0], model.KeyboardTileId);
        Assert.True(model.SearchInitial(';')); Assert.Equal(ids[1], model.KeyboardTileId); Assert.Same(tiles, model.Tiles);
        Assert.True(model.SearchInitial('a')); Assert.Equal("letter", model.KeyboardTileId);
        Assert.True(model.SearchInitial(';')); Assert.Equal(ids[0], model.KeyboardTileId);
        Assert.False(model.SearchInitial('1')); Assert.Equal(';', model.Session.SearchInitial);
    }

    [Fact]
    public async Task SettingsPreserveSymbolSelectionAndSuspendActions()
    {
        var launcher = new Counter(); var model = Model(launcher); model.Open(); model.SearchInitial(';');
        var selected = model.KeyboardTileId; var tiles = model.Tiles;
        model.OpenSettings(); Assert.False(model.SearchInitial(';')); Assert.False(model.SearchInitial(';', true));
        await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.CloseSettings(); Assert.Equal(selected, model.KeyboardTileId); Assert.Same(tiles, model.Tiles);
        Assert.True(await model.OpenApplicationSettingsAsync(model.KeyboardTile!));
        Assert.False(model.SearchInitial(';')); await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.CloseApplicationSettings(); Assert.Equal(selected, model.KeyboardTileId); Assert.Equal(';', model.Session.SearchInitial);
        Assert.True(model.SearchInitial(';')); Assert.NotEqual(selected, model.KeyboardTileId);
        model.Back(); model.ToggleEditing(); Assert.False(model.SearchInitial(';'));
        model.Hide(); Assert.False(model.SearchInitial(';')); Assert.Null(model.Session.SearchInitial);
    }

    [Fact]
    public async Task SymbolActivationKeepsNetworkGuardAndRecordsOnlySuccessfulLaunch()
    {
        var launcher = new Counter(); var network = new Network();
        var model = Model(launcher, [new("number", NetworkRule: new(NetworkConditionKind.ProxyOff))], network);
        model.Open(); model.SearchInitial(';');
        for (var attempt = 0; attempt < model.Tiles.Count && model.KeyboardTileId != "number"; attempt++) model.SearchInitial(';');
        Assert.Equal("number", model.KeyboardTileId);
        await model.ActivateKeyboardSelectionAsync(); Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, launcher.Count);
        Assert.Empty(model.Settings.RecentApplicationIds); Assert.False(model.SearchInitial(';'));
        model.CancelPendingLaunch(); Assert.Equal("number", model.KeyboardTileId); Assert.Equal(';', model.Session.SearchInitial);
        await model.ActivateKeyboardSelectionAsync(); network.State = network.State with { SystemProxyEnabled = false };
        await model.RecheckNetworkAsync(); Assert.Equal(1, launcher.Count); Assert.Equal("number", launcher.LastId);
        Assert.Equal("number", Assert.Single(model.Settings.RecentApplicationIds)); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task EmptySymbolGroupHasSpecificFeedbackAndSafeSelection()
    {
        var launcher = new Counter();
        var model = new MainViewModel(Catalog with { Items = Catalog.Items.Where(item => item.Id == "letter").ToArray() },
            new(), new HoneycombLayoutEngine(), launcher, true);
        model.Open(); Assert.True(model.SearchInitial(';')); Assert.Empty(model.Tiles); Assert.Empty(model.SearchGroups);
        Assert.Null(model.KeyboardTileId); Assert.Contains("没有数字或符号", model.Status);
        await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.SearchInitial('A'); Assert.Equal("letter", model.KeyboardTileId); Assert.Equal("", model.Status);
    }

    private static readonly CatalogSnapshot Catalog = new([new("one", "分类一", "#4488AA"), new("two", "分类二", "#66AA88")],
        [Item("number", "7-Zip", "one"), Item("symbols", "[Word]", "one"), Item("letter", "App", "one"),
         Item("emoji", "🎮游戏", "two"), Item("hidden", "$Hidden", "two")]);
    private static LauncherItem Item(string id, string name, string group) => new(id, name, group, "fixture", new(LaunchTargetKind.Executable, "fixture.exe"));
    private static MainViewModel Model(Counter launcher, IReadOnlyList<UserCustomization>? customizations = null, INetworkEnvironment? network = null) =>
        new(Catalog, new(), new HoneycombLayoutEngine(), launcher, true, customizations, network);
    private sealed class Counter : IApplicationLauncher
    {
        public int Count; public string? LastId;
        public void Launch(LauncherItem item) { Count++; LastId = item.Id; }
    }
    private sealed class Network : INetworkEnvironment
    {
        public NetworkEnvironmentState State = new(true, false, "rule", []);
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken token = default) => Task.FromResult(State);
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken token = default) => throw new InvalidOperationException("Not used by symbol-search fixtures.");
    }
}
