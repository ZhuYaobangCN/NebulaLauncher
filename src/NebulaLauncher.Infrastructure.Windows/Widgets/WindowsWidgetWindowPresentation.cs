using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Changes only the owned widget HWND, including its parent; never changes an Explorer HWND.</summary>
public sealed class WindowsWidgetWindowPresentation : IWidgetWindowPresentation
{
    private const long Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    private const long ClipSiblings = 0x04000000, AttachmentStyleMask = 0xC4000000;
    private const uint NoSize = 0x1, NoMove = 0x2, NoZOrder = 0x4, NoActivation = 0x10, FrameChanged = 0x20;
    private static readonly nint HwndTopmost = -1;
    private readonly IWidgetWindowNative _native;
    private readonly Dictionary<nint, DesktopAttachment> _attachments = [];

    public WindowsWidgetWindowPresentation() : this(new WidgetWindowNative()) { }
    internal WindowsWidgetWindowPresentation(IWidgetWindowNative native) => _native = native;

    public void Apply(nint window, WidgetWindowPresentation presentation)
    {
        if (window == 0) return;
        if (presentation.Layer == WidgetWindowLayer.Desktop) AttachDesktop(window);
        else DetachDesktop(window);
        var original = _native.ReadExtendedStyle(window);
        var desired = original | ToolWindow;
        if (presentation.Layer == WidgetWindowLayer.Desktop) desired &= ~0x8L;
        desired = presentation.ClickThrough ? desired | Transparent : desired & ~Transparent;
        desired = presentation.AllowActivation ? desired & ~NoActivate : desired | NoActivate;
        if (desired != original) _native.WriteExtendedStyle(window, desired);

        const uint flags = NoSize | NoMove | NoActivation | FrameChanged;
        if (presentation.Layer == WidgetWindowLayer.Topmost)
            _native.Position(window, HwndTopmost, flags);
        else
        {
            _native.Position(window, _attachments[window].Host.IconView, flags);
        }
    }

    public void MoveWindowScreen(nint window, int x, int y)
    {
        if (window == 0) return;
        var parent = _attachments.TryGetValue(window, out var attachment) ? attachment.Host.Parent : 0;
        var point = parent == 0 ? new WidgetWindowPoint(x, y) : _native.ScreenToClient(parent, x, y);
        _native.Move(window, point.X, point.Y);
    }

    public void Release(nint window)
    {
        if (window == 0) return;
        if (!_native.Exists(window)) { _attachments.Remove(window); return; }
        DetachDesktop(window);
    }

    private void AttachDesktop(nint window)
    {
        var host = _native.DesktopHost() ?? throw new InvalidOperationException("未找到可用的桌面图标层，组件暂不显示。");
        if (_attachments.TryGetValue(window, out var existing) && existing.Host == host && _native.Parent(window) == host.Parent)
        {
            var currentStyle = _native.ReadStyle(window);
            if ((currentStyle & ClipSiblings) != 0) _native.WriteStyle(window, currentStyle & ~ClipSiblings);
            return;
        }
        if (!_native.SameDpiContext(window, host.Parent))
            throw new InvalidOperationException("桌面与组件的显示缩放环境不兼容，无法安全挂载组件。");
        if (_attachments.ContainsKey(window)) DetachDesktop(window);
        var bounds = _native.Bounds(window);
        var style = _native.ReadStyle(window);
        var previousParent = (style & 0x40000000) != 0 ? _native.Parent(window) : 0;
        var attachment = new DesktopAttachment(host, previousParent, style & AttachmentStyleMask);
        // SetParent does not update these style bits itself. The DPI guard must precede both mutations.
        // DefView covers the whole parent, so clipping against that sibling can erase the widget's entire surface.
        _native.WriteStyle(window, (style | 0x40000000) & ~(0x80000000L | ClipSiblings));
        try
        {
            _native.ChangeParent(window, host.Parent);
            _attachments[window] = attachment;
            // WPF may restore its default sibling-clipping style while processing SetParent.
            var attachedStyle = _native.ReadStyle(window);
            if ((attachedStyle & ClipSiblings) != 0) _native.WriteStyle(window, attachedStyle & ~ClipSiblings);
            MoveWindowScreen(window, bounds.Left, bounds.Top);
        }
        catch
        {
            // A failed attachment must not leave WPF with mismatched top-level/child styles.
            var restored = false;
            try { _native.ChangeParent(window, previousParent); restored = true; } catch { }
            try { _native.WriteStyle(window, restored ? style : (style | 0x40000000) & ~0x80000000L); } catch { }
            if (restored) _attachments.Remove(window); else _attachments[window] = attachment;
            if (restored)
                try
                {
                    var point = previousParent == 0 ? new WidgetWindowPoint(bounds.Left, bounds.Top) : _native.ScreenToClient(previousParent, bounds.Left, bounds.Top);
                    _native.Move(window, point.X, point.Y);
                }
                catch { /* The original native failure remains the actionable failure. */ }
            throw;
        }
    }

    private void DetachDesktop(nint window)
    {
        if (!_attachments.TryGetValue(window, out var attachment)) return;
        var bounds = _native.Bounds(window);
        var previousParent = attachment.PreviousParent != 0 && _native.Exists(attachment.PreviousParent) ? attachment.PreviousParent : 0;
        var style = _native.ReadStyle(window);
        _native.ChangeParent(window, previousParent);
        var originalBits = previousParent == 0 ? attachment.OriginalStyleBits & ~0x40000000L : attachment.OriginalStyleBits;
        _native.WriteStyle(window, (style & ~AttachmentStyleMask) | originalBits);
        _attachments.Remove(window);
        var point = previousParent == 0 ? new WidgetWindowPoint(bounds.Left, bounds.Top) : _native.ScreenToClient(previousParent, bounds.Left, bounds.Top);
        _native.Move(window, point.X, point.Y);
    }

    public bool IsDragModifierDown() => _native.IsKeyDown(0x11) && _native.IsKeyDown(0x12) &&
        !_native.IsKeyDown(0x5B) && !_native.IsKeyDown(0x5C);

    public bool IsPrimaryButtonDown() => _native.IsPrimaryButtonDown();

    public nint CaptureForegroundWindow() => _native.ForegroundWindow();

    public void RestoreForegroundWindow(nint ownedWindow, nint previousWindow)
    {
        if (ownedWindow == 0 || _native.ForegroundWindow() != ownedWindow) return;
        if (previousWindow != 0 && previousWindow != ownedWindow && _native.IsVisibleWindow(previousWindow))
        {
            // Validation can race with a real user switching applications. Never take focus
            // back from the newly selected window just to complete a widget adjustment.
            if (_native.ForegroundWindow() != ownedWindow) return;
            if (_native.RestoreForeground(previousWindow)) return;
        }
        // WS_EX_NOACTIVATE prevents later activation; it does not release keyboard focus
        // from an already-active widget. Clear only this thread's still-foreground widget.
        if (_native.ForegroundWindow() == ownedWindow) _native.ClearActiveWindow();
    }

    public nint ProcessMessage(nint window, int message, nint wParam, nint lParam, WidgetWindowPresentation presentation, ref bool handled)
    {
        if (message == 0x007C && unchecked((int)wParam) == -16 && lParam != 0 && // WM_STYLECHANGING / GWL_STYLE
            presentation.Layer == WidgetWindowLayer.Desktop &&
            _attachments.TryGetValue(window, out var attachment) && _native.Parent(window) == attachment.Host.Parent)
        {
            var styles = Marshal.PtrToStructure<WidgetWindowStyleChange>(lParam);
            styles.NewStyle &= ~(uint)ClipSiblings;
            Marshal.StructureToPtr(styles, lParam, false);
        }
        return ProcessMessage(window, message, lParam, presentation, ref handled);
    }

    public nint ProcessMessage(nint window, int message, nint lParam, WidgetWindowPresentation presentation, ref bool handled)
    {
        if (message == 0x0021 && !presentation.AllowActivation) // WM_MOUSEACTIVATE
        { handled = true; return 3; } // MA_NOACTIVATE: keep the mouse message for chord dragging.
        if (message == 0x0084 && presentation.ClickThrough) // WM_NCHITTEST
        { handled = true; return -1; } // Layered WS_EX_TRANSPARENT also passes between processes.
        if (message == 0x0046 && lParam != 0 && !presentation.AllowActivation) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<WidgetWindowPosition>(lParam);
            position.Flags |= NoActivation;
            if (presentation.Layer == WidgetWindowLayer.Desktop && (position.Flags & NoZOrder) == 0 &&
                _attachments.TryGetValue(window, out var attachment))
                position.InsertAfter = attachment.Host.IconView;
            Marshal.StructureToPtr(position, lParam, false);
        }
        return 0;
    }

    private sealed record DesktopAttachment(DesktopWidgetHost Host, nint PreviousParent, long OriginalStyleBits);
}

[StructLayout(LayoutKind.Sequential)]
internal struct WidgetWindowPosition
{
    public nint Window, InsertAfter;
    public int X, Y, Width, Height;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WidgetWindowStyleChange
{
    public uint OldStyle, NewStyle;
}

internal interface IWidgetWindowNative
{
    long ReadStyle(nint window);
    void WriteStyle(nint window, long style);
    DesktopWidgetHost? DesktopHost();
    bool SameDpiContext(nint window, nint parent);
    nint Parent(nint window);
    void ChangeParent(nint window, nint parent);
    WidgetWindowBounds Bounds(nint window);
    WidgetWindowPoint ScreenToClient(nint parent, int x, int y);
    void Move(nint window, int x, int y);
    bool Exists(nint window);
    long ReadExtendedStyle(nint window);
    void WriteExtendedStyle(nint window, long style);
    void Position(nint window, nint insertAfter, uint flags);
    bool IsKeyDown(int virtualKey);
    bool IsPrimaryButtonDown() => IsKeyDown(0x01);
    nint ForegroundWindow();
    bool IsVisibleWindow(nint window);
    bool RestoreForeground(nint window);
    void ClearActiveWindow();
}

internal sealed class WidgetWindowNative : IWidgetWindowNative
{
    public long ReadStyle(nint window)
    {
        Marshal.SetLastPInvokeError(0);
        var value = GetWindowLongPtr(window, -16);
        if (value == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return value.ToInt64();
    }
    public void WriteStyle(nint window, long style)
    {
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLongPtr(window, -16, new nint(style)) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public DesktopWidgetHost? DesktopHost()
    {
        var shell = GetShellWindow();
        if (shell == 0) return null;
        _ = GetWindowThreadProcessId(shell, out var shellProcess);
        if (shellProcess == 0) return null;
        DesktopWidgetHost? host = null;
        EnumWindows((window, parameter) =>
        {
            if (!IsWindowVisible(window)) return true;
            _ = GetWindowThreadProcessId(window, out var process);
            if (process != shellProcess) return true;
            var name = new StringBuilder(64); _ = GetClassName(window, name, name.Capacity);
            var iconView = FindWindowEx(window, 0, "SHELLDLL_DefView", null);
            if (!new DesktopShellSurface(window, process, true, name.ToString(), iconView != 0).IsDesktopSurface(shellProcess) ||
                !IsWindowVisible(iconView)) return true;
            host = new(window, iconView); return false;
        }, 0);
        return host;
    }
    public bool SameDpiContext(nint window, nint parent)
    {
        var widgetContext = GetWindowDpiAwarenessContext(window);
        var desktopContext = GetWindowDpiAwarenessContext(parent);
        return widgetContext != 0 && desktopContext != 0 && AreDpiAwarenessContextsEqual(widgetContext, desktopContext);
    }
    public nint Parent(nint window) => GetParent(window);
    public void ChangeParent(nint window, nint parent)
    {
        Marshal.SetLastPInvokeError(0);
        if (SetParent(window, parent) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public WidgetWindowBounds Bounds(nint window)
    {
        if (!GetWindowRect(window, out var bounds)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return bounds;
    }
    public WidgetWindowPoint ScreenToClient(nint parent, int x, int y)
    {
        var point = new WidgetWindowPoint(x, y);
        Marshal.SetLastPInvokeError(0);
        if (MapWindowPoints(0, parent, ref point, 1) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return point;
    }
    public void Move(nint window, int x, int y)
    {
        if (!SetWindowPos(window, 0, x, y, 0, 0, 0x15)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public bool Exists(nint window) => IsWindow(window);
    public long ReadExtendedStyle(nint window)
    {
        Marshal.SetLastPInvokeError(0);
        var value = GetWindowLongPtr(window, -20);
        if (value == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return value.ToInt64();
    }
    public void WriteExtendedStyle(nint window, long style)
    {
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLongPtr(window, -20, new nint(style)) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public void Position(nint window, nint insertAfter, uint flags)
    {
        if (!SetWindowPos(window, insertAfter, 0, 0, 0, 0, flags)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public bool IsKeyDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    public bool IsPrimaryButtonDown() => IsKeyDown(GetSystemMetrics(23) != 0 ? 0x02 : 0x01);
    public nint ForegroundWindow() => GetForegroundWindow();
    public bool IsVisibleWindow(nint window) => IsWindow(window) && IsWindowVisible(window);
    public bool RestoreForeground(nint window) => SetForegroundWindow(window);
    public void ClearActiveWindow() => _ = SetActiveWindow(0);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetParent(nint window, nint parent);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WidgetWindowBounds bounds);
    [DllImport("user32.dll", SetLastError = true)] private static extern int MapWindowPoints(nint from, nint to, ref WidgetWindowPoint point, uint count);
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
}

internal readonly record struct DesktopShellSurface(nint Window, uint Process, bool IsVisible, string ClassName, bool HasIconView)
{
    public bool IsDesktopSurface(uint shellProcess) => Window != 0 && Process == shellProcess &&
        IsVisible && HasIconView && ClassName is "Progman" or "WorkerW";
}

internal readonly record struct DesktopWidgetHost(nint Parent, nint IconView);
[StructLayout(LayoutKind.Sequential)]
internal struct WidgetWindowBounds { public int Left, Top, Right, Bottom; }
[StructLayout(LayoutKind.Sequential)]
internal struct WidgetWindowPoint(int x, int y) { public int X = x, Y = y; }
