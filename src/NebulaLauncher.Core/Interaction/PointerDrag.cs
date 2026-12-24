using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Interaction;

public sealed class PointerDrag(LayoutPoint pointerStart, LayoutPoint centerStart)
{
    private readonly LayoutPoint _centerStart = centerStart;
    public bool HasMoved { get; private set; }
    public LayoutPoint Center { get; private set; } = centerStart;

    public void Update(LayoutPoint pointer, double minimumHorizontal, double minimumVertical)
    {
        var dx = pointer.X - pointerStart.X;
        var dy = pointer.Y - pointerStart.Y;
        HasMoved |= Math.Abs(dx) >= minimumHorizontal || Math.Abs(dy) >= minimumVertical;
        if (HasMoved) Center = new(_centerStart.X + dx, _centerStart.Y + dy);
    }
}
