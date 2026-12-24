using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class MediaLibraryLayoutTests
{
    [Theory]
    [InlineData(640, 312, 120)]
    [InlineData(1280, 552, 192)]
    [InlineData(1920, 912, 192)]
    [InlineData(900, 1032, 144)]
    public void AutomaticCategoriesAvoidRailAndKeepCentralPaths(int width, int height, int inset)
    {
        var engine = new HoneycombLayoutEngine();
        var options = new LayoutOptions { LeftInset = inset };
        var viewport = new Viewport(width, height);
        var center = new LayoutPoint(width / 2d, height / 2d);
        foreach (var count in new[] { 3, 4, 6, 8 })
        {
            var layout = engine.ArrangeCategories(Enumerable.Range(0, count).Select(i => i.ToString()).ToArray(), viewport, options);
            Assert.Equal(viewport, layout.Extent);
            Assert.True(EditableLayout.CategoriesFit(layout.Tiles, viewport, options));
            foreach (var tile in layout.Tiles)
            foreach (var other in layout.Tiles.Where(other => other.Id != tile.Id))
                Assert.True(RouteDistance(center, tile.Center, other.Center) >= other.Radius + options.Gap / 2 - .001);
        }
    }

    [Fact]
    public void RailDoesNotDiscardOverflowOrRewriteSavedPositions()
    {
        var engine = new HoneycombLayoutEngine();
        var viewport = new Viewport(640, 360);
        var options = new LayoutOptions { LeftInset = 120 };
        var automatic = engine.ArrangeCategories(["left", "right"], viewport, options);
        var saved = new Dictionary<string, LayoutPoint> { ["left"] = new(.05, .5) };
        var categories = EditableLayout.ApplyCategories(automatic, saved, options);
        Assert.Equal(new(.05, .5), saved["left"]);
        Assert.True(EditableLayout.CategoriesFit(categories.Tiles, viewport, options));
        var ids = Enumerable.Range(0, 180).Select(i => "app:" + i).ToArray();
        var applications = engine.ArrangeApplications(ids, categories.Tiles[0].Center, viewport, options);
        Assert.Equal(ids.Length, applications.Tiles.Count);
        Assert.True(applications.Extent.Height > viewport.Height);
        Assert.All(applications.Tiles, tile => Assert.True(tile.Center.X - tile.Radius >= options.LeftInset));
        var search = InitialSearchLayout.Arrange([new("left", ids)], viewport, options);
        Assert.Equal(ids.Length, search.Groups.Single().Tiles.Count);
        Assert.All(search.Groups.Single().Tiles, tile => Assert.True(tile.Center.X - tile.Radius >= options.LeftInset));
    }

    private static double RouteDistance(LayoutPoint start, LayoutPoint end, LayoutPoint point)
    {
        var dx = end.X - start.X; var dy = end.Y - start.Y;
        var ratio = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return point.DistanceTo(new(start.X + ratio * dx, start.Y + ratio * dy));
    }
}
