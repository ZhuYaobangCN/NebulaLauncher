using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Layout;

public sealed record ContextMenuBounds(double Left, double Top, bool OpensLeft, bool OpensUp);

public static class ContextMenuPlacement
{
    public const double DefaultMargin = 12;

    public static ContextMenuBounds Place(
        LayoutPoint anchor,
        double menuWidth,
        double menuHeight,
        Viewport viewport,
        double margin = DefaultMargin)
    {
        var width = SanitizePositive(menuWidth);
        var height = SanitizePositive(menuHeight);
        var viewWidth = SanitizePositive(viewport.Width);
        var viewHeight = SanitizePositive(viewport.Height);
        var safeMargin = double.IsFinite(margin) && margin > 0 ? margin : 0;
        var anchorX = double.IsFinite(anchor.X) ? anchor.X : viewWidth / 2;
        var anchorY = double.IsFinite(anchor.Y) ? anchor.Y : viewHeight / 2;

        var (left, opensLeft) = PlaceAxis(anchorX, width, viewWidth, safeMargin);
        var (top, opensUp) = PlaceAxis(anchorY, height, viewHeight, safeMargin);
        return new ContextMenuBounds(left, top, opensLeft, opensUp);
    }

    private static (double Position, bool Flipped) PlaceAxis(double anchor, double size, double viewport, double margin)
    {
        if (viewport <= 0) return (0, false);
        var maxWithMargin = viewport - margin - size;
        if (maxWithMargin < margin)
        {
            var centered = (viewport - size) / 2;
            return (Math.Max(0, centered), anchor > viewport / 2);
        }

        if (anchor >= margin && anchor + size <= viewport - margin)
            return (anchor, false);

        if (anchor - size >= margin && anchor <= viewport - margin)
            return (anchor - size, true);

        if (anchor > viewport / 2)
            return (Math.Clamp(anchor - size, margin, maxWithMargin), true);

        return (Math.Clamp(anchor, margin, maxWithMargin), false);
    }

    private static double SanitizePositive(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}
