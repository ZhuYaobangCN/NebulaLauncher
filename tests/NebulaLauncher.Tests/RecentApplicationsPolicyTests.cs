using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class RecentApplicationsPolicyTests
{
    [Fact]
    public void SuccessMovesTheSameIdentityToFrontWithoutChangingThePreviousHistory()
    {
        string[] previous = ["a", "b", "c", "b"];
        var result = RecentApplicationsPolicy.RecordSuccessfulActivation(previous, "b");
        Assert.Equal(new[] { "b", "a", "c" }, result);
        Assert.Equal(new[] { "a", "b", "c", "b" }, previous);
        Assert.Equal(result, RecentApplicationsPolicy.RecordSuccessfulActivation(result, "b"));
    }

    [Fact]
    public void HistoryUsesOrdinalIdentitiesAndNeverTrimsOrCombinesIndependentEntrances()
    {
        var result = RecentApplicationsPolicy.RecordSuccessfulActivation(["Tool", "tool", " tool ", "Tool"], "tool");
        Assert.Equal(new[] { "tool", "Tool", " tool " }, result);
        var catalog = Catalog("Tool", "tool", " tool ");
        Assert.Equal(result, RecentApplicationsPolicy.Project(result, catalog).Select(item => item.Id));
        Assert.Same(catalog.Items[1], RecentApplicationsPolicy.Project(result, catalog)[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MalformedStoredValuesAndMissingSuccessIdentityAreHarmless(string? itemId)
    {
        Assert.Empty(RecentApplicationsPolicy.RecordSuccessfulActivation(null, itemId));
        Assert.Equal(new[] { "a", "b" },
            RecentApplicationsPolicy.RecordSuccessfulActivation([null!, "", " ", "a", "b", "a"], itemId));
        Assert.Empty(RecentApplicationsPolicy.Project(null, Catalog("a")));
        Assert.Equal("a", Assert.Single(RecentApplicationsPolicy.Project([null!, "", " ", "a", "a"], Catalog("a"))).Id);
    }

    [Fact]
    public void StoredHistoryIsBoundedWithoutDiscardingUnavailableIdentitiesBeforeTheBound()
    {
        var previous = Enumerable.Range(0, RecentApplicationsPolicy.MaximumStoredCount + 10)
            .Select(index => $"app:{index}").ToArray();
        var result = RecentApplicationsPolicy.RecordSuccessfulActivation(previous, "new");
        Assert.Equal(RecentApplicationsPolicy.MaximumStoredCount, result.Count);
        Assert.Equal("new", result[0]);
        Assert.Equal("app:0", result[1]);
        Assert.Equal($"app:{RecentApplicationsPolicy.MaximumStoredCount - 2}", result[^1]);
        Assert.Equal(RecentApplicationsPolicy.MaximumStoredCount,
            RecentApplicationsPolicy.RecordSuccessfulActivation(previous, null).Count);
    }

    [Fact]
    public void ProjectionSkipsHiddenAndMissingItemsThenAssignsTenVisiblePositionsInHistoryOrder()
    {
        var history = new[] { "hidden", "missing", "case" }
            .Concat(Enumerable.Range(1, 12).Select(index => $"app:{index}"))
            .Concat(["app:1"]).ToArray();
        var catalog = Catalog(Enumerable.Range(1, 12).Select(index => $"app:{index}").Prepend("Case").ToArray());
        var result = RecentApplicationsPolicy.Project(history, catalog);
        Assert.Equal(Enumerable.Range(1, 10).Select(index => $"app:{index}"), result.Select(item => item.Id));
        Assert.Equal(new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" },
            Enumerable.Range(0, result.Count).Select(RecentApplicationsPolicy.ShortcutLabel));
        Assert.Equal("hidden", history[0]);
        Assert.Equal("missing", history[1]);
        var restored = catalog with { Items = [new("hidden", "恢复应用", "group", "fixture", new(LaunchTargetKind.Executable, "unused")), .. catalog.Items] };
        Assert.Equal("hidden", RecentApplicationsPolicy.Project(history, restored)[0].Id);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void ShortcutLabelsRejectUnavailablePositions(int index) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => RecentApplicationsPolicy.ShortcutLabel(index));

    [Fact]
    public void TopInsetIsTransientAndValidatesItsFiniteNonnegativeGeometry()
    {
        new LayoutOptions { TopInset = 0 }.Validate();
        new LayoutOptions { TopInset = 82 }.Validate();
        foreach (var value in new[] { -1d, double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => new LayoutOptions { TopInset = value }.Validate());
    }

    private static CatalogSnapshot Catalog(params string[] ids) => new([new("group", "分类", "#0099CC")],
        ids.Select(id => new LauncherItem(id, id, "group", "fixture", new(LaunchTargetKind.Executable, "unused"))).ToArray());
}
