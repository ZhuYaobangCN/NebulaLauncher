using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

// Pointy-top hexagons in logical coordinates, independent of the renderer.
internal static class HexagonGeometry
{
    private const double Epsilon = 0.000001;

    public static LayoutPoint[] Vertices(TilePlacement tile) => Enumerable.Range(0, 6).Select(i =>
    {
        var angle = -Math.PI / 2 + i * Math.PI / 3;
        return new LayoutPoint(tile.Center.X + tile.Radius * Math.Cos(angle), tile.Center.Y + tile.Radius * Math.Sin(angle));
    }).ToArray();

    public static bool Contains(LayoutPoint p, TilePlacement tile)
    {
        var x = Math.Abs(p.X - tile.Center.X);
        var y = Math.Abs(p.Y - tile.Center.Y);
        return x <= Math.Sqrt(3) * tile.Radius / 2 + Epsilon && y <= tile.Radius - x / Math.Sqrt(3) + Epsilon;
    }

    public static double Separation(TilePlacement a, TilePlacement b)
    {
        if (Contains(a.Center, b) || Contains(b.Center, a)) return 0;
        var vertices = Vertices(a);
        return Enumerable.Range(0, 6).Min(i => SegmentDistance(vertices[i], vertices[(i + 1) % 6], b));
    }

    public static double SegmentDistance(LayoutPoint start, LayoutPoint end, TilePlacement tile)
    {
        if (Contains(start, tile) || Contains(end, tile)) return 0;
        var vertices = Vertices(tile);
        return Enumerable.Range(0, 6).Min(i => SegmentDistance(start, end, vertices[i], vertices[(i + 1) % 6]));
    }

    private static double SegmentDistance(LayoutPoint a, LayoutPoint b, LayoutPoint c, LayoutPoint d)
    {
        var ab = new LayoutPoint(b.X - a.X, b.Y - a.Y);
        var cd = new LayoutPoint(d.X - c.X, d.Y - c.Y);
        var ac = new LayoutPoint(c.X - a.X, c.Y - a.Y);
        var cross = Cross(ab, cd);
        if (Math.Abs(cross) > Epsilon)
        {
            var t = Cross(ac, cd) / cross;
            var u = Cross(ac, ab) / cross;
            if (t is >= 0 and <= 1 && u is >= 0 and <= 1) return 0;
        }
        return Math.Min(Math.Min(PointDistance(a, c, d), PointDistance(b, c, d)),
            Math.Min(PointDistance(c, a, b), PointDistance(d, a, b)));
    }

    private static double PointDistance(LayoutPoint p, LayoutPoint a, LayoutPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = dx * dx + dy * dy;
        if (length == 0) return p.DistanceTo(a);
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        return p.DistanceTo(new(a.X + t * dx, a.Y + t * dy));
    }

    private static double Cross(LayoutPoint a, LayoutPoint b) => a.X * b.Y - a.Y * b.X;
}
