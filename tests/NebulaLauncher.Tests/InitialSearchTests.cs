using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Search;

namespace NebulaLauncher.Tests;

public sealed class InitialSearchTests
{
    [Theory]
    [InlineData("Visual Studio", 'v', true)]
    [InlineData("微信", 'W', true)]
    [InlineData("网易云音乐", 'W', true)]
    [InlineData("游戏", 'Y', true)]
    [InlineData("游戏", 'X', false)]
    [InlineData("【办公】", 'B', true)]
    [InlineData("ＶＳ Code", 'V', true)]
    [InlineData("重装工具", 'C', true)]
    [InlineData("重装工具", 'Z', true)]
    [InlineData("重庆", 'Q', false)]
    [InlineData("7-Zip", 'Z', false)]
    [InlineData("", 'A', false)]
    [InlineData("Windows", '1', false)]
    public void MatchesLeadingNameOrMandarinInitial(string name, char initial, bool expected) => Assert.Equal(expected, InitialMatcher.Matches(name, initial));

    [Fact]
    public void LayoutKeepsAllOverflowResultsGroupedAndInsideWidth()
    {
        var groups = new[] { new SearchGroup("a", Enumerable.Range(0, 120).Select(i => $"a{i}").ToArray()), new SearchGroup("b", ["b1", "b2"]), new SearchGroup("empty", []) };
        foreach (var width in new[] { 200d, 480d, 1280d })
        {
            var result = InitialSearchLayout.Arrange(groups, new(width, 280), new());
            Assert.Equal(2, result.Groups.Count); Assert.Equal(122, result.Groups.Sum(g => g.Tiles.Count)); Assert.True(result.Extent.Height > 280);
            Assert.True(result.Groups[1].Heading.Y > result.Groups[0].Tiles.Max(t => t.Center.Y + t.Radius));
            Assert.All(result.Groups.SelectMany(g => g.Tiles), t => { Assert.True(t.Center.X - t.Radius >= 0); Assert.True(t.Center.X + t.Radius <= width); });
        }
    }

    [Fact]
    public async Task SearchUsesProjectedNamesVisibilityAndPreservesNetworkChecks()
    {
        var catalog = new CatalogSnapshot([new("one", "分类一", "#4488AA"), new("two", "分类二", "#6688AA")],
            [new("a", "原始应用", "one", "manual", new(LaunchTargetKind.Executable, "fixture.exe")), new("b", "Word", "two", "manual", new(LaunchTargetKind.Executable, "fixture.exe")), new("c", "Windows", "two", "manual", new(LaunchTargetKind.Executable, "fixture.exe"))]);
        var launcher = new CountingLauncher();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), launcher, true,
            [new("c", Hidden: true), new("a", DisplayName: "微信", NetworkRule: new(NetworkConditionKind.ProxyOff))]);
        model.Open(); Assert.True(model.SearchInitial('w')); Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.Equal(2, model.Tiles.Count); Assert.Equal(2, model.SearchGroups.Count);
        var old = model.Tiles[0]; Assert.True(model.SearchInitial('x')); Assert.Empty(model.Tiles);
        await model.ActivateAsync(old); Assert.Equal(0, launcher.Count);
        Assert.True(model.SearchInitial('w')); await model.ActivateAsync(model.Tiles.Single(t => t.Id == "a"));
        Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, launcher.Count);
        Assert.False(model.SearchInitial('b')); model.CancelPendingLaunch();
        model.SecondaryAction(); Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        model.OpenSettings(); Assert.False(model.SearchInitial('w')); model.CloseSettings();
        model.ToggleEditing(); Assert.False(model.SearchInitial('w'));
    }

    private sealed class CountingLauncher : IApplicationLauncher { public int Count; public void Launch(LauncherItem item) => Count++; }
}
