using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Widgets;

public enum WidgetWindowLayer { Desktop, Topmost }

/// <summary>Transient window behavior. Adjustment never changes the stored widget configuration.</summary>
public readonly record struct WidgetWindowPresentation(WidgetWindowLayer Layer, bool ClickThrough, bool AllowActivation);

public static class WidgetWindowPolicy
{
    public static WidgetWindowPresentation ForKind(DesktopWidgetKind kind) => kind switch
    {
        DesktopWidgetKind.Timer or DesktopWidgetKind.Date => new(WidgetWindowLayer.Topmost, true, false),
        DesktopWidgetKind.SystemStatus or DesktopWidgetKind.AudioSpectrum or DesktopWidgetKind.AiUsage => new(WidgetWindowLayer.Desktop, false, false),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public interface IWidgetWindowPresentation
{
    void Apply(nint window, WidgetWindowPresentation presentation);
    void MoveWindowScreen(nint window, int x, int y) { }
    void Release(nint window) { }
    bool IsDragModifierDown();
    bool IsPrimaryButtonDown() => false;
    nint CaptureForegroundWindow() => 0;
    void RestoreForegroundWindow(nint ownedWindow, nint previousWindow) { }
    nint ProcessMessage(nint window, int message, nint wParam, nint lParam, WidgetWindowPresentation presentation, ref bool handled) =>
        ProcessMessage(window, message, lParam, presentation, ref handled);
    nint ProcessMessage(nint window, int message, nint lParam, WidgetWindowPresentation presentation, ref bool handled) => 0;
}
