using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

public sealed record SearchGroup(string CategoryId, IReadOnlyList<string> ItemIds);
public sealed record SearchGroupPlacement(string CategoryId, LayoutPoint Heading, IReadOnlyList<TilePlacement> Tiles);
public sealed record SearchLayoutResult(IReadOnlyList<SearchGroupPlacement> Groups, Viewport Extent);

public static class InitialSearchLayout
{
    public static SearchLayoutResult Arrange(IReadOnlyList<SearchGroup> groups, Viewport viewport, LayoutOptions options)
    {
        options.Validate();
        var padding = Math.Min(options.Padding, viewport.Width / 8);
        var availableWidth = Math.Max(64, viewport.Width - options.LeftInset);
        var radius = Math.Min(options.ApplicationRadius, Math.Max(16, (availableWidth - padding * 2) / 2));
        var step = Math.Sqrt(3) * radius + options.Gap;
        var columns = Math.Max(1, (int)Math.Floor((availableWidth - padding * 2 - radius * 2) / step) + 1);
        var y = options.TopInset + padding;
        var result = new List<SearchGroupPlacement>();
        foreach (var group in groups.Where(g => g.ItemIds.Count > 0))
        {
            var heading = new LayoutPoint(options.LeftInset + padding, y);
            y += 32;
            var tiles = group.ItemIds.Select((id, index) => new TilePlacement(id,
                new(options.LeftInset + padding + radius + index % columns * step, y + radius + index / columns * (radius * 2 + options.Gap)), radius)).ToArray();
            result.Add(new(group.CategoryId, heading, tiles));
            y += Math.Ceiling((double)tiles.Length / columns) * (radius * 2 + options.Gap) + 16;
        }
        return new(result, new(viewport.Width, Math.Max(viewport.Height, y + padding)));
    }
}
