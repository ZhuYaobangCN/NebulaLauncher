using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class KeyboardNavigationTests
{
    private static readonly TilePlacement[] Rows =
    [new("a", new(30, 30), 20), new("b", new(90, 30), 20), new("c", new(150, 30), 20),
     new("d", new(30, 90), 20), new("e", new(90, 90), 20),
     new("f", new(30, 210), 20), new("g", new(90, 210), 20), new("h", new(150, 210), 20)];

    [Theory]
    [InlineData("a", false, "b")]
    [InlineData("h", false, "a")]
    [InlineData("a", true, "h")]
    [InlineData("missing", false, "a")]
    [InlineData(null, true, "h")]
    public void RepeatedInitialCyclesInVisualOrder(string? current, bool reverse, string expected) =>
        Assert.Equal(expected, KeyboardTileNavigation.Cycle(Rows.Reverse().ToArray(), current, reverse));

    [Theory]
    [InlineData("b", TileDirection.Left, "a")]
    [InlineData("a", TileDirection.Left, "a")]
    [InlineData("c", TileDirection.Right, "c")]
    [InlineData("c", TileDirection.Down, "e")]
    [InlineData("e", TileDirection.Down, "g")]
    [InlineData("g", TileDirection.Up, "e")]
    [InlineData("h", TileDirection.Down, "h")]
    public void ArrowNavigationUsesRowsAndCrossesCategoryGaps(string current, TileDirection direction, string expected) =>
        Assert.Equal(expected, KeyboardTileNavigation.Move(Rows, current, direction, true, null, new())!.Id);

    [Fact]
    public void ShortRowDoesNotLoseThePreferredColumn()
    {
        var first = KeyboardTileNavigation.Move(Rows, "c", TileDirection.Down, true, 150, new());
        Assert.Equal("e", first!.Id);
        Assert.Equal("h", KeyboardTileNavigation.Move(Rows, first.Id, TileDirection.Down, true, 150, new())!.Id);
        Assert.Equal("c", KeyboardTileNavigation.Move(Rows, first.Id, TileDirection.Up, true, 150, new())!.Id);
    }

    [Fact]
    public void EmptyAndSpatialScenesHaveSafeNavigation()
    {
        Assert.Null(KeyboardTileNavigation.Cycle([], null, false));
        Assert.Null(KeyboardTileNavigation.Move([], null, TileDirection.Down, true, null, new()));
        var tiles = new TilePlacement[] { new("left", new(80, 60), 20), new("right", new(350, 280), 20) };
        Assert.Equal("left", KeyboardTileNavigation.Move(tiles, null, TileDirection.Up, false, null, new(250, 150))!.Id);
        Assert.Equal("right", KeyboardTileNavigation.Move(tiles, "left", TileDirection.Right, false, null, new())!.Id);
        Assert.Equal("right", KeyboardTileNavigation.Move(tiles, "right", TileDirection.Right, false, null, new())!.Id);
    }

    [Fact]
    public async Task ModelCyclesPreservesSelectionAcrossPanelsAndNeverChangesLayouts()
    {
        var (model, launcher) = Create(); var saves = 0; model.SaveLayoutAsync = _ => { saves++; return Task.CompletedTask; };
        model.Open(); model.SetViewport(new(250, 230));
        Assert.True(model.SearchInitial('w')); Assert.Equal("word", model.KeyboardTileId);
        var tiles = model.Tiles;
        Assert.True(model.SearchInitial('W')); Assert.Equal("wps", model.KeyboardTileId); Assert.Same(tiles, model.Tiles);
        Assert.True(model.SearchInitial('w', true)); Assert.Equal("word", model.KeyboardTileId);
        Assert.True(model.SearchInitial('w', true)); Assert.Equal("wechat", model.KeyboardTileId);
        model.SetViewport(new(500, 300)); Assert.Equal("wechat", model.KeyboardTileId);
        Assert.True(model.OpenSettings()); Assert.False(model.SearchInitial('w')); Assert.False(model.MoveKeyboardSelection(TileDirection.Up));
        model.CloseSettings(); Assert.Equal("wechat", model.KeyboardTileId);
        await model.OpenApplicationSettingsAsync(model.KeyboardTile!);
        Assert.False(model.MoveKeyboardSelection(TileDirection.Down)); await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.CloseApplicationSettings(); Assert.Equal("wechat", model.KeyboardTileId); Assert.Contains("微信", model.KeyboardSelectionLabel);
        Assert.True(model.SearchInitial('z')); Assert.Null(model.KeyboardTileId); await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync(); Assert.Equal(1, launcher.Count); Assert.Equal("word", launcher.LastId);
        Assert.Equal(0, saves); Assert.False(model.HasKeyboardSelection); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task KeyboardEnterPreservesStrictNetworkGuardAndCancelledSelection()
    {
        var (model, launcher) = Create([new("wechat", NetworkRule: new(NetworkConditionKind.ProxyOff))]);
        model.Open(); model.SearchInitial('w'); model.SearchInitial('w', true);
        Assert.Equal("wechat", model.KeyboardTileId);
        await model.ActivateKeyboardSelectionAsync();
        Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, launcher.Count);
        Assert.False(model.SearchInitial('a')); Assert.False(model.MoveKeyboardSelection(TileDirection.Left));
        await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.CancelPendingLaunch(); Assert.Equal("wechat", model.KeyboardTileId);
        model.SearchInitial('w'); Assert.Equal("word", model.KeyboardTileId);
    }

    [Fact]
    public async Task OverviewAndCategorySupportKeyboardWhileEditingAndLabelsStayProtected()
    {
        var (model, launcher) = Create(); model.Open();
        model.MoveKeyboardSelection(TileDirection.Up); Assert.True(model.KeyboardTile!.IsCategory);
        await model.ActivateKeyboardSelectionAsync(); Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.NotNull(model.KeyboardTile); Assert.False(model.KeyboardTile!.IsCategory); Assert.Equal(0, launcher.Count);
        model.ToggleEditing(); Assert.False(model.HasKeyboardSelection); Assert.False(model.MoveKeyboardSelection(TileDirection.Right));
        await model.ActivateKeyboardSelectionAsync(); Assert.Equal(0, launcher.Count);
        model.ToggleEditing(); model.Back(); Assert.False(model.HasKeyboardSelection);
        model.SearchInitial('w'); model.ResumePointerNavigation(); Assert.False(model.HasKeyboardSelection);
        model.MoveKeyboardSelection(TileDirection.Right); Assert.True(model.HasKeyboardSelection);
        model.Hide(); Assert.False(model.MoveKeyboardSelection(TileDirection.Down)); Assert.False(model.SearchInitial('w'));
    }

    private static (MainViewModel Model, Counter Launcher) Create(IReadOnlyList<UserCustomization>? overrides = null)
    {
        var catalog = new CatalogSnapshot([new("work", "办公", "#4488AA"), new("network", "通讯", "#66AA88")],
            [new("word", "Word", "work", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")),
             new("wps", "WPS", "work", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")),
             new("wechat", "微信", "network", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")),
             new("hidden", "Windows", "work", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]);
        var launcher = new Counter();
        return (new(catalog, new(), new HoneycombLayoutEngine(), launcher, true, [new("hidden", Hidden: true), .. overrides ?? []]), launcher);
    }
    private sealed class Counter : IApplicationLauncher
    {
        public int Count; public string? LastId;
        public void Launch(LauncherItem item) { Count++; LastId = item.Id; }
    }
}
