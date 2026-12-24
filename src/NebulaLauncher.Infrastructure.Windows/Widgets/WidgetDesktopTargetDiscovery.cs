using System.Runtime.InteropServices;
using System.Text;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Finds the existing icon host without asking Explorer to create or rearrange desktop layers.</summary>
internal sealed class WidgetDesktopTargetDiscovery(IWidgetDesktopTargetNative native)
{
    public WidgetDesktopTargets GetTargets()
    {
        var shell = native.ShellWindow();
        var process = shell == 0 ? 0 : native.Process(shell);
        if (process == 0 || native.ClassName(shell) != "Progman") throw Unavailable();
        // Preserve the direct Progman path on current Windows 11 desktops. Other Explorer layouts
        // move the same DefView/ListView pair into a visible, shell-owned top-level WorkerW.
        if (TryHost(shell, shell, process) is { } direct) return ValidateShell(direct, shell, process);
        foreach (var window in native.TopLevelWindows())
            if (window != shell && native.ClassName(window) == "WorkerW" && TryHost(window, shell, process) is { } worker)
                return ValidateShell(worker, shell, process);
        throw Unavailable();
    }

    private WidgetDesktopTargets? TryHost(nint host, nint shell, uint process)
    {
        if (host == 0 || !native.Visible(host) || native.Process(host) != process ||
            (host != shell && native.ClassName(host) != "WorkerW")) return null;
        var icons = native.FindChild(host, "SHELLDLL_DefView");
        var input = icons == 0 ? 0 : native.FindChild(icons, "SysListView32");
        if (icons == 0 || input == 0 || native.Parent(icons) != host || native.Parent(input) != icons ||
            native.ClassName(icons) != "SHELLDLL_DefView" || native.ClassName(input) != "SysListView32" ||
            native.Process(icons) != process || native.Process(input) != process ||
            !native.Visible(icons) || !native.Visible(input) || !native.Enabled(input)) return null;
        return new(host, icons, input);
    }

    private WidgetDesktopTargets ValidateShell(WidgetDesktopTargets targets, nint shell, uint process)
    {
        if (native.ShellWindow() != shell || native.Process(shell) != process) throw Unavailable();
        return targets;
    }
    private static InvalidOperationException Unavailable() => new("未找到可用的 Windows 桌面图标宿主。");
}

internal interface IWidgetDesktopTargetNative
{
    nint ShellWindow();
    uint Process(nint window);
    string ClassName(nint window);
    bool Visible(nint window);
    bool Enabled(nint window);
    nint Parent(nint window);
    nint FindChild(nint parent, string className);
    IReadOnlyList<nint> TopLevelWindows();
}

internal sealed class WidgetDesktopTargetNative : IWidgetDesktopTargetNative
{
    public nint ShellWindow() => GetShellWindow();
    public uint Process(nint window) { _ = GetWindowThreadProcessId(window, out var process); return process; }
    public string ClassName(nint window) { var name = new StringBuilder(256); _ = GetClassName(window, name, name.Capacity); return name.ToString(); }
    public bool Visible(nint window) => IsWindowVisible(window);
    public bool Enabled(nint window) => IsWindowEnabled(window);
    public nint Parent(nint window) => GetParent(window);
    public nint FindChild(nint parent, string className) => FindWindowEx(parent, 0, className, null);
    public IReadOnlyList<nint> TopLevelWindows()
    {
        var windows = new List<nint>();
        _ = EnumWindows((window, _) => { windows.Add(window); return true; }, 0);
        return windows;
    }
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
}
