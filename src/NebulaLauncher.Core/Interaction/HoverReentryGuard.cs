namespace NebulaLauncher.Core.Interaction;

// Scene reconstruction can raise MouseEnter without any physical pointer movement.
public sealed class HoverReentryGuard
{
    private string? _blockedCategory;

    public void Reset(string? categoryUnderPointer = null) => _blockedCategory = categoryUnderPointer;
    public bool CanEnter(string categoryId) => categoryId != _blockedCategory;

    public void PointerMoved(string? categoryUnderPointer)
    {
        if (categoryUnderPointer != _blockedCategory) _blockedCategory = null;
    }
}
