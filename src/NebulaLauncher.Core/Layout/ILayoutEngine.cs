using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

public sealed record TilePlacement(string Id, LayoutPoint Center, double Radius);
public sealed record LayoutResult(IReadOnlyList<TilePlacement> Tiles, Viewport Extent);

public interface ILayoutEngine
{
    LayoutResult ArrangeCategories(IReadOnlyList<string> ids, Viewport viewport, LayoutOptions options);
    LayoutResult ArrangeApplications(IReadOnlyList<string> ids, LayoutPoint anchor, Viewport viewport, LayoutOptions options);
}
