using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Interaction;

public enum TileDirection { Left, Right, Up, Down }

public static class KeyboardTileNavigation
{
    private const double RowTolerance = 0.5;

    public static string? Cycle(IReadOnlyList<TilePlacement> tiles, string? selectedId, bool reverse)
    {
        var ordered = tiles.OrderBy(t => t.Center.Y).ThenBy(t => t.Center.X).ToArray();
        if (ordered.Length == 0) return null;
        var index = Array.FindIndex(ordered, t => t.Id == selectedId);
        if (index < 0) return ordered[reverse ? ordered.Length - 1 : 0].Id;
        return ordered[(index + (reverse ? -1 : 1) + ordered.Length) % ordered.Length].Id;
    }

    public static TilePlacement? Move(IReadOnlyList<TilePlacement> tiles, string? selectedId,
        TileDirection direction, bool rows, double? preferredX, LayoutPoint origin)
    {
        var selected = tiles.FirstOrDefault(t => t.Id == selectedId);
        if (selected is null) return Spatial(tiles, origin, direction) ?? tiles.OrderBy(t => t.Center.DistanceTo(origin)).FirstOrDefault();
        if (!rows) return Spatial(tiles.Where(t => t.Id != selectedId), selected.Center, direction) ?? selected;

        if (direction is TileDirection.Left or TileDirection.Right)
        {
            var sign = direction == TileDirection.Right ? 1 : -1;
            return tiles.Where(t => Math.Abs(t.Center.Y - selected.Center.Y) < RowTolerance &&
                (t.Center.X - selected.Center.X) * sign > RowTolerance)
                .OrderBy(t => Math.Abs(t.Center.X - selected.Center.X)).FirstOrDefault() ?? selected;
        }
        var verticalSign = direction == TileDirection.Down ? 1 : -1;
        var candidates = tiles.Where(t => (t.Center.Y - selected.Center.Y) * verticalSign > RowTolerance).ToArray();
        if (candidates.Length == 0) return selected;
        var nextY = candidates.OrderBy(t => Math.Abs(t.Center.Y - selected.Center.Y)).First().Center.Y;
        return candidates.Where(t => Math.Abs(t.Center.Y - nextY) < RowTolerance)
            .OrderBy(t => Math.Abs(t.Center.X - (preferredX ?? selected.Center.X))).ThenBy(t => t.Center.X).First();
    }

    private static TilePlacement? Spatial(IEnumerable<TilePlacement> tiles, LayoutPoint origin, TileDirection direction)
    {
        var horizontal = direction is TileDirection.Left or TileDirection.Right;
        var sign = direction is TileDirection.Right or TileDirection.Down ? 1 : -1;
        return tiles.Select(t => (Tile: t,
                Forward: (horizontal ? t.Center.X - origin.X : t.Center.Y - origin.Y) * sign,
                Across: Math.Abs(horizontal ? t.Center.Y - origin.Y : t.Center.X - origin.X)))
            .Where(p => p.Forward > RowTolerance)
            .OrderBy(p => p.Forward + p.Across * 2).ThenBy(p => p.Tile.Id, StringComparer.Ordinal)
            .Select(p => p.Tile).FirstOrDefault();
    }
}
