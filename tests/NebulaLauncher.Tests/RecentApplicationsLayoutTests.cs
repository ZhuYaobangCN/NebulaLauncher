using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class RecentApplicationsLayoutTests
{
    [Theory]
    [InlineData(640, 312, 120, 56)]
    [InlineData(1280, 552, 192, 76)]
    [InlineData(1920, 912, 192, 76)]
    [InlineData(900, 1032, 144, 76)]
    [InlineData(640, 384, 84, 104)]
    [InlineData(1280, 632, 84, 104)]
    [InlineData(1920, 912, 84, 104)]
    public void CategoriesAvoidBothRailsAndKeepPathsFromThePhysicalCenter(int width, int height, int left, int top)
    {
        var engine = new HoneycombLayoutEngine();
        var options = new LayoutOptions { LeftInset = left, TopInset = top };
        var viewport = new Viewport(width, height);
        var center = new LayoutPoint(width / 2d, height / 2d);
        foreach (var count in new[] { 3, 4, 6, 8 })
        {
            var layout = engine.ArrangeCategories(Ids(count), viewport, options);
            Assert.Equal(viewport, layout.Extent);
            Assert.Equal(Ids(count), layout.Tiles.Select(tile => tile.Id));
            Assert.True(EditableLayout.CategoriesFit(layout.Tiles, viewport, options));
            Assert.Equal((count + 1) / 2, layout.Tiles.Count(tile => tile.Center.X < center.X && tile.Center.Y < center.Y));
            Assert.Equal(count / 2, layout.Tiles.Count(tile => tile.Center.X > center.X && tile.Center.Y > center.Y));
            foreach (var tile in layout.Tiles)
            {
                Assert.True(tile.Center.X - tile.Radius >= left + options.Padding - .001);
                Assert.True(tile.Center.Y - tile.Radius >= top + options.Padding - .001);
                foreach (var other in layout.Tiles.Where(other => other.Id != tile.Id))
                    Assert.True(RouteDistance(center, tile.Center, other.Center) >= other.Radius + options.Gap / 2 - .001);
            }
            Assert.Equal(layout.Tiles, engine.ArrangeCategories(Ids(count), viewport, options).Tiles);
        }
        var atCenter = new TilePlacement("center", center, 16);
        Assert.Equal(CategoryPlacementIssue.CenterReserved, EditableLayout.CheckCategories([atCenter], viewport, options).Issue);
    }

    [Theory]
    [InlineData(48, 4, 29)]
    [InlineData(56, 4, 28)]
    [InlineData(56, 6, 21)]
    [InlineData(56, 8, 15)]
    [InlineData(76, 8, 13)]
    public void CompactScreenUsesAvailableSectorSpace(int top, int count, double minimumRadius)
    {
        var result = new HoneycombLayoutEngine().ArrangeCategories(Ids(count), new(640, 312),
            new() { LeftInset = 120, TopInset = top });
        Assert.All(result.Tiles, tile => Assert.True(tile.Radius >= minimumRadius));
    }

    [Theory]
    [InlineData(1920, 912, 4)]
    [InlineData(1920, 912, 6)]
    [InlineData(1600, 832, 6)]
    public void TallerRecentTilesDoNotShrinkCategoriesThatFitAtTheirConfiguredSize(int width, int height, int count)
    {
        var viewport = new Viewport(width, height);
        foreach (var applicationRadius in new[] { 32d, 48d, 72d })
        {
            var options = new LayoutOptions { LeftInset = 84, TopInset = applicationRadius * 2 + 8,
                ApplicationRadius = applicationRadius };
            var result = new HoneycombLayoutEngine().ArrangeCategories(Ids(count), viewport, options);
            Assert.All(result.Tiles, tile => Assert.Equal(options.CategoryRadius, tile.Radius));
            Assert.True(EditableLayout.CategoriesFit(result.Tiles, viewport, options));
            var center = new LayoutPoint(width / 2d, height / 2d);
            foreach (var tile in result.Tiles)
            foreach (var other in result.Tiles.Where(other => other.Id != tile.Id))
                Assert.True(RouteDistance(center, tile.Center, other.Center) >= other.Radius + options.Gap / 2 - .001);
        }
    }

    [Theory]
    [InlineData(1920, 912, 8)]
    [InlineData(1920, 912, 9)]
    [InlineData(1600, 832, 8)]
    public void DenseCategoriesUseAvailableSectorSpaceBeforeReducingTheirSizeForTheRecentRow(int width, int height, int count)
    {
        var engine = new HoneycombLayoutEngine();
        var viewport = new Viewport(width, height);
        var options = new LayoutOptions { LeftInset = 84, TopInset = 72 };
        var initial = engine.ArrangeCategories(Ids(count), viewport, options);
        foreach (var topInset in new[] { 104d, 152d })
        {
            var enlarged = engine.ArrangeCategories(Ids(count), viewport, options with { TopInset = topInset });
            Assert.All(enlarged.Tiles, tile => Assert.InRange(Math.Abs(tile.Radius - initial.Tiles[0].Radius), 0, .002));
            Assert.True(EditableLayout.CategoriesFit(enlarged.Tiles, viewport, options with { TopInset = topInset }));
        }
    }

    [Theory]
    [InlineData(8, 800, 432, 56)]
    [InlineData(9, 1280, 552, 76)]
    [InlineData(9, 1920, 912, 76)]
    [InlineData(4, 640, 384, 104)]
    [InlineData(8, 800, 504, 104)]
    [InlineData(9, 1280, 632, 104)]
    [InlineData(9, 1920, 912, 104)]
    public void DenseOverviewRetainsTheMinimumRadiusNeededForExpansion(int count, int width, int height, int top)
    {
        var options = new LayoutOptions { TopInset = top };
        var viewport = new Viewport(width, height);
        var center = new LayoutPoint(width / 2d, height / 2d);
        var result = new HoneycombLayoutEngine().ArrangeCategories(Ids(count), viewport, options);
        Assert.All(result.Tiles, tile => Assert.True(tile.Radius >= 24));
        Assert.True(EditableLayout.CategoriesFit(result.Tiles, viewport, options));
        foreach (var tile in result.Tiles)
        foreach (var other in result.Tiles.Where(other => other.Id != tile.Id))
            Assert.True(RouteDistance(center, tile.Center, other.Center) >= other.Radius + options.Gap / 2 - .001);
    }

    [Fact]
    public void OverflowApplicationsAndGroupedSearchStayBelowTheTopRail()
    {
        var engine = new HoneycombLayoutEngine();
        var options = new LayoutOptions { LeftInset = 120, TopInset = 56 };
        var viewport = new Viewport(640, 312);
        var anchor = engine.ArrangeCategories(["one", "two", "three", "four"], viewport, options).Tiles[0].Center;
        var ids = Ids(180);
        var applications = engine.ArrangeApplications(ids, anchor, viewport, options);
        Assert.Equal(ids, applications.Tiles.Select(tile => tile.Id));
        Assert.True(applications.Extent.Height > viewport.Height);
        Assert.All(applications.Tiles, tile =>
        {
            Assert.True(tile.Center.X - tile.Radius >= options.LeftInset + options.Padding - .001);
            Assert.True(tile.Center.Y - tile.Radius >= options.TopInset + options.Padding - .001);
        });
        var search = InitialSearchLayout.Arrange([new("one", ids[..120]), new("two", ids[120..])], viewport, options);
        Assert.Equal(ids.Length, search.Groups.Sum(group => group.Tiles.Count));
        Assert.True(search.Extent.Height > viewport.Height);
        Assert.All(search.Groups, group => Assert.True(group.Heading.Y >= options.TopInset + options.Padding));
        Assert.All(search.Groups.SelectMany(group => group.Tiles), tile =>
        {
            Assert.True(tile.Center.X - tile.Radius >= options.LeftInset + options.Padding - .001);
            Assert.True(tile.Center.Y - tile.Radius >= options.TopInset + options.Padding - .001);
        });
    }

    [Fact]
    public void ReservedTopTemporarilyRejectsOldPositionsAndRestoresThemWhenRemoved()
    {
        var engine = new HoneycombLayoutEngine();
        var viewport = new Viewport(1280, 552);
        var ordinary = new LayoutOptions { LeftInset = 120 };
        var reserved = ordinary with { TopInset = 76 };
        var categories = new Dictionary<string, LayoutPoint> { ["one"] = new(.25, .2) };
        var oldCategories = engine.ArrangeCategories(["one", "two"], viewport, ordinary);
        var before = EditableLayout.ApplyCategories(oldCategories, categories, ordinary);
        var savedCenter = before.Tiles[0].Center;
        Assert.Equal(new(320, 110.4), savedCenter);
        var withRail = EditableLayout.ApplyCategories(engine.ArrangeCategories(["one", "two"], viewport, reserved), categories, reserved);
        Assert.NotEqual(savedCenter, withRail.Tiles[0].Center);
        Assert.True(EditableLayout.CategoriesFit(withRail.Tiles, viewport, reserved));
        Assert.Equal(new(.25, .2), categories["one"]);
        Assert.Equal(savedCenter, EditableLayout.ApplyCategories(oldCategories, categories, ordinary).Tiles[0].Center);

        var anchor = new LayoutPoint(320, 200);
        var applications = new Dictionary<string, LayoutPoint> { ["app:0"] = new(1, -1) };
        Assert.True(EditableLayout.CellFits(applications["app:0"], anchor, viewport.Width, ordinary));
        Assert.False(EditableLayout.CellFits(applications["app:0"], anchor, viewport.Width, reserved));
        var beforeApplications = EditableLayout.ArrangeApplications(engine, Ids(6), anchor, viewport, ordinary, applications);
        var reservedApplications = EditableLayout.ArrangeApplications(engine, Ids(6), anchor, viewport, reserved, applications);
        Assert.NotEqual(beforeApplications.Tiles[0].Center, reservedApplications.Tiles[0].Center);
        Assert.Equal(new(1, -1), applications["app:0"]);
        Assert.Equal(beforeApplications.Tiles,
            EditableLayout.ArrangeApplications(engine, Ids(6), anchor, viewport, ordinary, applications).Tiles);
    }

    [Fact]
    public void ZeroTopInsetKeepsTheExistingEllipticalOverviewAndApplicationGrid()
    {
        var engine = new HoneycombLayoutEngine();
        var options = new LayoutOptions();
        var viewport = new Viewport(1280, 632);
        var layout = engine.ArrangeCategories(["left", "right"], viewport, options with { TopInset = 0 });
        Assert.Equal(299.10168524869306, layout.Tiles[0].Center.X, 12);
        Assert.Equal(203.6707907050112, layout.Tiles[0].Center.Y, 12);
        Assert.Equal(options.CategoryRadius, layout.Tiles[0].Radius);
        var anchor = new LayoutPoint(640, 120);
        var applications = engine.ArrangeApplications(Ids(36), anchor, viewport, options with { TopInset = 0 });
        Assert.Equal(36, applications.Tiles.Count);
        Assert.Equal(540.8615612366939, applications.Tiles[0].Center.X, 12);
        Assert.Equal(120, applications.Tiles[0].Center.Y);
        Assert.Equal(739.1384387633061, applications.Tiles[1].Center.X, 12);
        Assert.Equal(120, applications.Tiles[1].Center.Y);
        Assert.All(applications.Tiles, tile => Assert.True(EditableLayout.CellFits(EditableLayout.ToCell(tile.Center, anchor, options),
            anchor, viewport.Width, options)));
        var search = InitialSearchLayout.Arrange([new("left", Ids(6))], viewport, options with { TopInset = 0 });
        Assert.Equal(new(options.Padding, options.Padding), search.Groups[0].Heading);
    }

    private static string[] Ids(int count) => Enumerable.Range(0, count).Select(index => "app:" + index).ToArray();

    private static double RouteDistance(LayoutPoint start, LayoutPoint end, LayoutPoint point)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var ratio = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return point.DistanceTo(new(start.X + ratio * dx, start.Y + ratio * dy));
    }
}
