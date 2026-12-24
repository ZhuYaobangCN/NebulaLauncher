namespace NebulaLauncher.Application.Widgets;

/// <summary>Validated desktop parents. Display pixels and mouse input use different owned child windows.</summary>
public readonly record struct WidgetDesktopTargets(nint DisplayParent, nint IconView, nint InputParent);

public readonly record struct WidgetDesktopBounds(int X, int Y, int Width, int Height, int CutSize);

public interface IWidgetDesktopPlatform
{
    WidgetDesktopTargets GetTargets();
    IWidgetDesktopAttachment Attach(nint inputWindow, nint displayWindow, WidgetDesktopTargets targets);
}

/// <summary>Borrows the two application-created windows; owns composition and desktop icon exclusion resources.</summary>
public interface IWidgetDesktopAttachment : IDisposable
{
    bool IsAlive { get; }
    event Action<string>? Failed;
    void SetBounds(WidgetDesktopBounds bounds);
    void SetVisible(bool visible);
    void RefreshDesktop();
    /// <summary>Retries only a pending failed input snapshot; healthy input is left untouched.</summary>
    void RetryPendingInput() { }
}
