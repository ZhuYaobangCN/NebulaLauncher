using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

public sealed class HoneycombLayoutEngine(CategoryOrbitOptions? orbit = null) : ILayoutEngine
{
    public LayoutResult ArrangeCategories(IReadOnlyList<string> ids, Viewport viewport, LayoutOptions options)
    {
        Validate(viewport, options);
        var sectors = orbit ?? new CategoryOrbitOptions();
        sectors.Validate();
        if (ids.Count == 0) return new([], viewport);
        var center = new LayoutPoint(viewport.Width / 2, viewport.Height / 2);
        var orbitX = (center.X - options.Padding) * options.RingRadiusRatio;
        var leftOrbitX = Math.Max(1, center.X - options.Padding - options.LeftInset) * options.RingRadiusRatio;
        var orbitY = (center.Y - options.Padding) * options.RingRadiusRatio;
        var upperOrbitY = Math.Max(1, center.Y - options.Padding - options.TopInset) * options.RingRadiusRatio;
        var span = Math.Min(sectors.MaximumSectorSpanDegrees,
            sectors.SectorSpanDegrees + Math.Max(0, (ids.Count + 1) / 2 - 2) * 14);
        var direction = Math.Clamp(sectors.UpperLeftDirectionDegrees, 181 + span / 2, 269 - span / 2);
        var points = ids.Select((_, index) =>
        {
            var side = index % 2;
            var count = (ids.Count + (side == 0 ? 1 : 0)) / 2;
            var offset = count == 1 ? 0 : -span / 2 + (index / 2) * span / (count - 1);
            var angle = (direction + side * 180 + offset) * Math.PI / 180;
            return new LayoutPoint(center.X + (side == 0 ? leftOrbitX : orbitX) * Math.Cos(angle),
                center.Y + (side == 0 && options.TopInset > 0 ? upperOrbitY : orbitY) * Math.Sin(angle));
        }).ToArray();
        var radius = CategoryRadius(points, center, viewport, options);
        if (options.TopInset > 0 && radius < options.CategoryRadius)
            (points, radius) = CompactUpperSector(points, center, viewport, options, radius);
        var tiles = ids.Select((id, index) => new TilePlacement(id, points[index], Math.Max(1, radius))).ToArray();
        return new(tiles, viewport);
    }

    private static double CategoryRadius(IReadOnlyList<LayoutPoint> points, LayoutPoint center,
        Viewport viewport, LayoutOptions options)
    {
        var radius = options.CategoryRadius;
        foreach (var point in points)
        {
            radius = Math.Min(radius, Math.Min(Math.Min(point.X - options.LeftInset, viewport.Width - point.X),
                Math.Min(point.Y - options.TopInset, viewport.Height - point.Y)) - options.Padding);
            radius = Math.Min(radius, center.DistanceTo(point) - options.Padding);
            foreach (var other in points.Where(p => p != point))
            {
                radius = Math.Min(radius, point.DistanceTo(other) / 2 - options.Gap / 2);
                // On an ellipse, non-overlap alone does not guarantee an unobstructed radial path.
                radius = Math.Min(radius, DistanceToSegment(other, center, point) - options.Gap / 2);
            }
        }
        return radius;
    }

    private static (LayoutPoint[] Points, double Radius) CompactUpperSector(LayoutPoint[] original,
        LayoutPoint center, Viewport viewport, LayoutOptions options, double originalRadius)
    {
        // A shallow upper sector leaves elliptical samples crowded near its left edge.
        // Keep the sector's angular limits and physical center, but use more of the available boundary.
        var upperCount = (original.Length + 1) / 2;
        var first = original[0];
        var last = original[(upperCount - 1) * 2];
        var startAngle = Math.Atan2(center.Y - first.Y, center.X - first.X);
        var endAngle = Math.Atan2(center.Y - last.Y, center.X - last.X);
        var best = original;
        var bestRadius = originalRadius;
        // Prefer the category's own configured size before accepting a smaller label. A taller
        // recent-app row may require wider spacing, but does not change the category size itself.
        var fullSize = TryPackUpperSector(options.CategoryRadius);
        if (fullSize is not null && CategoryRadius(fullSize, center, viewport, options) >= options.CategoryRadius - .001)
            return (fullSize, options.CategoryRadius);
        var low = Math.Max(0, originalRadius);
        var high = options.CategoryRadius;
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var radius = (low + high) / 2;
            var candidate = TryPackUpperSector(radius);
            if (candidate is null) { high = radius; continue; }
            var actualRadius = CategoryRadius(candidate, center, viewport, options);
            if (actualRadius < radius - .001) { high = radius; continue; }
            low = radius;
            if (actualRadius > bestRadius) { best = candidate; bestRadius = actualRadius; }
        }
        return (best, bestRadius);

        LayoutPoint[]? TryPackUpperSector(double radius)
        {
            var availableX = center.X - options.LeftInset - options.Padding - radius;
            var availableY = center.Y - options.TopInset - options.Padding - radius;
            if (availableX <= 0 || availableY <= 0) return null;
            var candidate = original.ToArray();
            var nextAngle = startAngle;
            for (var index = 0; index < upperCount; index++)
            {
                var accepted = false;
                for (var sample = 0; sample <= 512; sample++)
                {
                    var angle = nextAngle + (endAngle - nextAngle) * sample / 512;
                    var distance = Math.Min(availableX / Math.Cos(angle), availableY / Math.Sin(angle));
                    if (distance < radius + options.Padding) break;
                    var point = new LayoutPoint(center.X - distance * Math.Cos(angle), center.Y - distance * Math.Sin(angle));
                    var fits = true;
                    for (var previous = 0; previous < index; previous++)
                    {
                        var other = candidate[previous * 2];
                        if (point.DistanceTo(other) < radius * 2 + options.Gap ||
                            DistanceToSegment(point, center, other) < radius + options.Gap / 2 ||
                            DistanceToSegment(other, center, point) < radius + options.Gap / 2)
                        { fits = false; break; }
                    }
                    if (!fits) continue;
                    candidate[index * 2] = point;
                    nextAngle = angle;
                    accepted = true;
                    break;
                }
                if (!accepted) return null;
            }
            return candidate;
        }
    }

    private static double DistanceToSegment(LayoutPoint point, LayoutPoint start, LayoutPoint end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var projection = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return point.DistanceTo(new(start.X + projection * dx, start.Y + projection * dy));
    }

    public LayoutResult ArrangeApplications(
        IReadOnlyList<string> ids, LayoutPoint anchor, Viewport viewport, LayoutOptions options)
    {
        Validate(viewport, options);
        if (!double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y))
            throw new ArgumentOutOfRangeException(nameof(anchor));
        if (ids.Count == 0) return new([], viewport);

        var radius = options.ApplicationRadius;
        var margin = radius + options.Padding;
        var width = Math.Max(viewport.Width, options.LeftInset + margin * 2 + radius * 2);
        var height = Math.Max(viewport.Height, options.TopInset + margin * 2 + radius * 2);
        var pitchRadius = radius + options.Gap / Math.Sqrt(3);
        var dx = Math.Sqrt(3) * pitchRadius;
        var dy = 1.5 * pitchRadius;
        List<LayoutPoint> candidates;
        do
        {
            candidates = [];
            var rMin = (int)Math.Ceiling((options.TopInset + margin - anchor.Y) / dy);
            var rMax = (int)Math.Floor((height - margin - anchor.Y) / dy);
            for (var r = rMin; r <= rMax; r++)
            {
                var qMin = (int)Math.Ceiling((options.LeftInset + margin - anchor.X) / dx - r / 2.0);
                var qMax = (int)Math.Floor((width - margin - anchor.X) / dx - r / 2.0);
                for (var q = qMin; q <= qMax; q++)
                {
                    if (q == 0 && r == 0) continue; // The selected category retains this cell.
                    candidates.Add(new(anchor.X + dx * (q + r / 2.0), anchor.Y + dy * r));
                }
            }
            if (candidates.Count < ids.Count)
                height += Math.Max(dy * 3, (ids.Count - candidates.Count) * dx * dy / Math.Max(dx, width - margin * 2));
        } while (candidates.Count < ids.Count);

        var ordered = candidates.OrderBy(p => Math.Round(p.DistanceTo(anchor), 6))
            .ThenBy(p => p.Y).ThenBy(p => p.X).Take(ids.Count).ToArray();
        var tiles = ids.Select((id, index) => new TilePlacement(id, ordered[index], radius)).ToArray();
        // All entries are retained; overflow extends the scrollable scene vertically.
        var extentHeight = Math.Max(viewport.Height, ordered.Max(p => p.Y) + margin);
        return new(tiles, new(width, extentHeight));
    }

    private static void Validate(Viewport viewport, LayoutOptions options)
    {
        options.Validate();
        if (!double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) ||
            viewport.Width < 200 || viewport.Height < 200)
            throw new ArgumentOutOfRangeException(nameof(viewport), "The scene must be at least 200 × 200 logical pixels.");
    }
}
