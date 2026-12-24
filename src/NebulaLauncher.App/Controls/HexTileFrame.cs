using System.Windows;
using System.Windows.Media;

namespace NebulaLauncher.App.Controls;

// Frozen geometry is shared by equally sized tiles. Decoration never changes layout or hit bounds.
internal sealed record HexTileFrame(Geometry Outline, Geometry InnerFrame, Geometry EdgeRails,
    Geometry CornerBrackets, Geometry IndexMarks)
{
    private static readonly Dictionary<double, HexTileFrame> Cache = [];

    public static HexTileFrame ForDiameter(double diameter)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(diameter, out var frame)) return frame;
            // Layout sizes are normally shared; cap the cache for unusually many custom sizes.
            if (Cache.Count >= 96) Cache.Clear();
            frame = Create(diameter);
            Cache.Add(diameter, frame);
            return frame;
        }
    }

    private static HexTileFrame Create(double diameter)
    {
        var radius = Math.Max(1, diameter / 2 - 2);
        var inset = Math.Clamp(diameter * 0.048, 3, 6);
        var outer = Vertices(diameter, radius);
        var inner = Vertices(diameter, Math.Max(1, radius - inset));
        var rails = Vertices(diameter, Math.Max(1, radius - inset * 0.45));
        return new(Polygon(outer), Polygon(inner), Lines(context =>
        {
            // Asymmetric pairs read as hardware rails without crowding the native application icon.
            Segment(context, Between(rails[0], rails[1], 0.25), Between(rails[0], rails[1], 0.67));
            Segment(context, Between(rails[3], rails[4], 0.25), Between(rails[3], rails[4], 0.67));
            Segment(context, Between(rails[2], rails[3], 0.14), Between(rails[2], rails[3], 0.32));
            Segment(context, Between(rails[5], rails[0], 0.14), Between(rails[5], rails[0], 0.32));
        }), Lines(context =>
        {
            for (var index = 0; index < 6; index++)
            {
                context.BeginFigure(Between(inner[index], inner[(index + 5) % 6], 0.15), false, false);
                context.LineTo(inner[index], true, false);
                context.LineTo(Between(inner[index], inner[(index + 1) % 6], 0.15), true, false);
            }
        }), Lines(context =>
        {
            // Compact three-line markers sit inside the upper/lower tips, clear of the centered icon.
            var width = Math.Clamp(diameter * 0.035, 2, 4);
            for (var index = 0; index < 3; index++)
            {
                var x = diameter / 2 + (index - 1) * width * 1.45;
                Segment(context, new(x, inner[0].Y + inset * 0.95), new(x, inner[0].Y + inset * 1.50));
                Segment(context, new(x, inner[3].Y - inset * 0.95), new(x, inner[3].Y - inset * 1.50));
            }
        }));
    }

    private static Point[] Vertices(double diameter, double radius) => Enumerable.Range(0, 6).Select(index =>
    {
        var angle = -Math.PI / 2 + index * Math.PI / 3;
        return new Point(diameter / 2 + radius * Math.Cos(angle), diameter / 2 + radius * Math.Sin(angle));
    }).ToArray();

    private static Geometry Polygon(Point[] points) => Lines(context =>
    {
        context.BeginFigure(points[0], true, true);
        foreach (var point in points.Skip(1)) context.LineTo(point, true, false);
    });

    private static Geometry Lines(Action<StreamGeometryContext> draw)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open()) draw(context);
        geometry.Freeze();
        return geometry;
    }

    private static Point Between(Point first, Point last, double fraction) =>
        new(first.X + (last.X - first.X) * fraction, first.Y + (last.Y - first.Y) * fraction);

    private static void Segment(StreamGeometryContext context, Point first, Point last)
    {
        context.BeginFigure(first, false, false);
        context.LineTo(last, true, false);
    }
}
