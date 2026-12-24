using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class LayoutTests
{
    private readonly HoneycombLayoutEngine _engine = new();
    private readonly LayoutOptions _options = new();

    [Theory]
    [InlineData(1, 1280, 632)]
    [InlineData(3, 1280, 632)]
    [InlineData(4, 1280, 632)]
    [InlineData(6, 1280, 632)]
    [InlineData(12, 1280, 632)]
    [InlineData(8, 800, 432)]
    [InlineData(8, 1920, 912)]
    [InlineData(8, 800, 832)]
    [InlineData(6, 2560, 912)]
    public void CategoriesHaveClearDirectPathsFromCenter(int count, double width, double height)
    {
        var viewport = new Viewport(width, height);
        var result = _engine.ArrangeCategories(Ids(count), viewport, _options);
        var center = new LayoutPoint(width / 2, height / 2);
        Assert.Equal(Ids(count), result.Tiles.Select(x => x.Id));
        Assert.Equal((count + 1) / 2, result.Tiles.Count(x => x.Center.X < center.X && x.Center.Y < center.Y));
        Assert.Equal(count / 2, result.Tiles.Count(x => x.Center.X > center.X && x.Center.Y > center.Y));
        foreach (var tile in result.Tiles)
        {
            AssertInside(tile, viewport);
            Assert.True(center.DistanceTo(tile.Center) > tile.Radius + 10);
            foreach (var other in result.Tiles.Where(x => x.Id != tile.Id))
            {
                Assert.True(tile.Center.DistanceTo(other.Center) >= tile.Radius + other.Radius + _options.Gap - 0.001);
                Assert.True(DistanceToSegment(other.Center, center, tile.Center) > other.Radius + 4);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(36)]
    [InlineData(250)]
    public void ExpandedLayoutKeepsEveryApplicationAndReservesTheSelectedCell(int count)
    {
        var viewport = new Viewport(1280, 632);
        var anchor = new LayoutPoint(640, 120);
        var ids = Ids(count);
        var result = _engine.ArrangeApplications(ids, anchor, viewport, _options);
        Assert.Equal(ids, result.Tiles.Select(x => x.Id));
        var minimumDistance = Math.Sqrt(3) * _options.ApplicationRadius + _options.Gap;
        foreach (var tile in result.Tiles)
        {
            AssertInside(tile, result.Extent);
            Assert.True(anchor.DistanceTo(tile.Center) >= minimumDistance - 0.001);
            foreach (var other in result.Tiles.Where(x => string.CompareOrdinal(x.Id, tile.Id) > 0))
                Assert.True(tile.Center.DistanceTo(other.Center) >= minimumDistance - 0.001);
        }
        if (count == 250) Assert.True(result.Extent.Height > viewport.Height);
        Assert.Equal(result.Tiles, _engine.ArrangeApplications(ids, anchor, viewport, _options).Tiles);
    }

    [Fact]
    public void InvalidSizesAreRejectedInsteadOfEnteringAnUnboundedLayoutLoop()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _engine.ArrangeCategories(Ids(4), new(1280, 632), _options with { Gap = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _engine.ArrangeApplications(Ids(4), new(double.NaN, 20), new(1280, 632), _options));
        Assert.Throws<ArgumentOutOfRangeException>(() => _engine.ArrangeCategories(Ids(4), new(0, 0), _options));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HoneycombLayoutEngine(new() { SectorSpanDegrees = double.NaN })
            .ArrangeCategories(Ids(4), new(1280, 632), _options));
    }

    private static string[] Ids(int count) => Enumerable.Range(0, count).Select(x => $"item:{x}").ToArray();
    private static void AssertInside(TilePlacement tile, Viewport viewport)
    {
        Assert.InRange(tile.Center.X - tile.Radius, 0, viewport.Width);
        Assert.InRange(tile.Center.X + tile.Radius, 0, viewport.Width);
        Assert.InRange(tile.Center.Y - tile.Radius, 0, viewport.Height);
        Assert.InRange(tile.Center.Y + tile.Radius, 0, viewport.Height);
    }

    private static double DistanceToSegment(LayoutPoint point, LayoutPoint start, LayoutPoint end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var projection = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return point.DistanceTo(new(start.X + projection * dx, start.Y + projection * dy));
    }
}
