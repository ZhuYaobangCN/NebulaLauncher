using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

public enum CategoryPlacementIssue { None, OutsideBounds, CenterReserved, Overlap }
public sealed record CategoryPlacementCheck(CategoryPlacementIssue Issue, string? CategoryId = null, string? OtherId = null);

// Categories use viewport fractions; applications use integer axial honeycomb coordinates.
public static class EditableLayout
{
    public static LayoutResult ApplyCategories(LayoutResult automatic, IReadOnlyDictionary<string, LayoutPoint> positions,
        LayoutOptions options)
    {
        var viewport = automatic.Extent;
        var proposed = automatic.Tiles.Select(t => positions.TryGetValue(t.Id, out var p) && IsFraction(p)
            ? t with { Center = new(p.X * viewport.Width, p.Y * viewport.Height) } : t).ToArray();
        if (CategoriesFit(proposed, viewport, options)) return automatic with { Tiles = proposed };
        // A smaller screen may not accommodate every saved position. Keep the stored values intact.
        var accepted = automatic.Tiles.ToArray();
        for (var i = 0; i < accepted.Length; i++)
        {
            var candidate = accepted.ToArray();
            candidate[i] = proposed[i];
            if (CategoriesFit(candidate, viewport, options)) accepted = candidate;
        }
        return automatic with { Tiles = accepted };
    }

    public static bool CategoriesFit(IReadOnlyList<TilePlacement> tiles, Viewport viewport, LayoutOptions options) =>
        CheckCategories(tiles, viewport, options).Issue == CategoryPlacementIssue.None;

    public static CategoryPlacementCheck CheckCategories(IReadOnlyList<TilePlacement> tiles, Viewport viewport, LayoutOptions options)
    {
        const double tolerance = 0.001;
        var center = new LayoutPoint(viewport.Width / 2, viewport.Height / 2);
        foreach (var tile in tiles)
        {
            var p = tile.Center;
            var marginX = Math.Sqrt(3) * tile.Radius / 2 + options.Padding;
            var marginY = tile.Radius + options.Padding;
            if (!Finite(p) || !double.IsFinite(tile.Radius) || tile.Radius <= 0 ||
                p.X < options.LeftInset + marginX - tolerance || p.Y < options.TopInset + marginY - tolerance ||
                p.X > viewport.Width - marginX + tolerance || p.Y > viewport.Height - marginY + tolerance)
                return new(CategoryPlacementIssue.OutsideBounds, tile.Id);
            if (HexagonGeometry.SegmentDistance(center, center, tile) <= options.Padding + tolerance)
                return new(CategoryPlacementIssue.CenterReserved, tile.Id);
        }
        for (var i = 0; i < tiles.Count; i++)
        for (var j = i + 1; j < tiles.Count; j++)
        {
            var separation = HexagonGeometry.Separation(tiles[i], tiles[j]);
            if (separation <= tolerance || separation < options.Gap - tolerance)
                return new(CategoryPlacementIssue.Overlap, tiles[i].Id, tiles[j].Id);
        }
        // Manual placement may block another category's route; users can rearrange it later.
        return new(CategoryPlacementIssue.None);
    }

    public static LayoutPoint ToCell(LayoutPoint point, LayoutPoint anchor, LayoutOptions options)
    {
        var pitch = options.ApplicationRadius + options.Gap / Math.Sqrt(3);
        var r = (point.Y - anchor.Y) / (1.5 * pitch);
        var q = (point.X - anchor.X) / (Math.Sqrt(3) * pitch) - r / 2;
        // Cube rounding selects the nearest hexagon, including near diagonal cell boundaries.
        var x = Math.Round(q);
        var z = Math.Round(r);
        var y = Math.Round(-q - r);
        var dx = Math.Abs(x - q);
        var dz = Math.Abs(z - r);
        if (dx > Math.Abs(y + q + r) && dx > dz) x = -y - z;
        else if (dz > Math.Abs(y + q + r)) z = -x - y;
        return new(x, z);
    }

    public static LayoutPoint FromCell(LayoutPoint cell, LayoutPoint anchor, LayoutOptions options)
    {
        var pitch = options.ApplicationRadius + options.Gap / Math.Sqrt(3);
        return new(anchor.X + Math.Sqrt(3) * pitch * (cell.X + cell.Y / 2), anchor.Y + 1.5 * pitch * cell.Y);
    }

    public static bool CellFits(LayoutPoint cell, LayoutPoint anchor, double width, LayoutOptions options)
    {
        if (!Finite(cell) || cell == default || cell.X != Math.Round(cell.X) || cell.Y != Math.Round(cell.Y) ||
            Math.Abs(cell.X) > 10000 || Math.Abs(cell.Y) > 10000) return false;
        var point = FromCell(cell, anchor, options);
        var margin = options.ApplicationRadius + options.Padding;
        return point.X >= options.LeftInset + margin - 0.001 && point.X <= width - margin + 0.001 &&
            point.Y >= options.TopInset + margin - 0.001;
    }

    public static LayoutResult ArrangeApplications(ILayoutEngine engine, IReadOnlyList<string> ids, LayoutPoint anchor,
        Viewport viewport, LayoutOptions options, IReadOnlyDictionary<string, LayoutPoint> positions)
    {
        var automatic = engine.ArrangeApplications(ids, anchor, viewport, options);
        if (positions.Count == 0) return automatic;
        // At most one extra candidate per pinned item is needed to fill all remaining items.
        var candidates = engine.ArrangeApplications(Enumerable.Range(0, ids.Count * 2)
            .Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray(), anchor, viewport, options);
        var used = new HashSet<LayoutPoint>();
        var placed = new Dictionary<string, LayoutPoint>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (positions.TryGetValue(id, out var cell) && CellFits(cell, anchor, candidates.Extent.Width, options) && used.Add(cell))
                placed[id] = cell;
        foreach (var tile in automatic.Tiles.Where(t => !placed.ContainsKey(t.Id)))
        {
            var cell = ToCell(tile.Center, anchor, options);
            if (used.Add(cell)) placed[tile.Id] = cell;
        }
        using var available = candidates.Tiles.Select(t => ToCell(t.Center, anchor, options)).GetEnumerator();
        foreach (var id in ids.Where(id => !placed.ContainsKey(id)))
        {
            while (available.MoveNext())
                if (used.Add(available.Current)) { placed[id] = available.Current; break; }
        }
        var tiles = ids.Select(id => new TilePlacement(id, FromCell(placed[id], anchor, options), options.ApplicationRadius)).ToArray();
        return new(tiles, new(candidates.Extent.Width, Math.Max(viewport.Height,
            tiles.Length == 0 ? 0 : tiles.Max(t => t.Center.Y) + options.ApplicationRadius + options.Padding)));
    }

    private static bool Finite(LayoutPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    private static bool IsFraction(LayoutPoint p) => Finite(p) && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;

}
