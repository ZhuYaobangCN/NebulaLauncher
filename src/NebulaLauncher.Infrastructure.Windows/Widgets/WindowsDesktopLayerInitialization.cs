using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Prepares Explorer's raised wallpaper layer only before new widget sources are created.</summary>
internal sealed class WindowsDesktopLayerInitialization
{
    internal const uint DesktopLayerMessage = 0x052C;
    internal const uint SendFlags = 0x0002 | 0x0020; // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    internal const uint SendTimeoutMilliseconds = 1000;
    internal static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(5);
    internal static WindowsDesktopLayerInitialization Shared { get; } = new(new DesktopLayerInitializationNative());
    private readonly object _gate = new();
    private readonly IDesktopLayerInitializationNative _native;
    private readonly TimeProvider _time;
    private DesktopLayerState? _failureGeneration;
    private Exception? _lastFailure;
    private long _failureTimestamp;

    internal WindowsDesktopLayerInitialization(IDesktopLayerInitializationNative native, TimeProvider? time = null)
    { _native = native; _time = time ?? TimeProvider.System; }

    internal DesktopLayerState Prepare(WidgetDesktopTargets targets)
    {
        lock (_gate)
        {
            var before = Read(targets);
            if (!before.RequiresLayer || before.WallpaperWorker != 0)
            { _lastFailure = null; _failureGeneration = null; return before; }
            if (_lastFailure is not null && _failureGeneration is { } failed && SameGeneration(failed, before) &&
                _time.GetElapsedTime(_failureTimestamp) < FailureRetryDelay)
                throw new InvalidOperationException("桌面图层暂未就绪，请稍后重试。", _lastFailure);
            try
            {
                Send(before, 0xA, 0, "检查桌面图层");
                var current = Recheck(before);
                if (current.WallpaperWorker == 0)
                {
                    Send(before, 0xD, 1, "准备桌面图层");
                    current = Recheck(before);
                }
                if (current.WallpaperWorker == 0)
                    throw new InvalidOperationException("Windows 桌面壁纸图层尚未建立，请稍后重新启用组件。");
                _lastFailure = null; _failureGeneration = null;
                return current;
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                _failureGeneration = before; _lastFailure = error; _failureTimestamp = _time.GetTimestamp();
                throw;
            }
        }
    }

    /// <summary>Reads a capability lease; never sends a Shell request or changes shared state.</summary>
    internal DesktopLayerState Capture(WidgetDesktopTargets targets)
    {
        var state = Read(targets);
        if (state.RequiresLayer && state.WallpaperWorker == 0)
            throw new InvalidOperationException("Windows 桌面壁纸图层已改变，需要重新建立组件。");
        return state;
    }

    internal bool IsReady(WidgetDesktopTargets targets)
    {
        try { _ = Capture(targets); return true; }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ArgumentException) { return false; }
    }

    internal bool IsCurrent(DesktopLayerState lease)
    {
        try
        {
            var current = Capture(lease.Targets);
            return SameGeneration(lease, current) && (!lease.RequiresLayer || lease.WallpaperWorker == current.WallpaperWorker);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ArgumentException) { return false; }
    }

    private DesktopLayerState Read(WidgetDesktopTargets targets)
    {
        var state = _native.Read(targets);
        if (state.Shell == 0 || state.ProcessId == 0 || state.Targets != targets ||
            targets.DisplayParent == 0 || targets.IconView == 0 || targets.InputParent == 0)
            throw Changed();
        return state;
    }

    private DesktopLayerState Recheck(DesktopLayerState before)
    {
        var current = Read(before.Targets);
        return SameGeneration(before, current) ? current : throw Changed();
    }

    private void Send(DesktopLayerState before, nuint operation, nint value, string action)
    {
        _ = Recheck(before);
        if (!_native.IsShellProcessCurrent(before)) throw Changed();
        var result = _native.Send(before.Shell, DesktopLayerMessage, operation, value, SendFlags, SendTimeoutMilliseconds);
        if (!result.Completed)
        {
            var reason = result.ErrorCode == 0 ? "桌面进程未及时响应。" : new Win32Exception(result.ErrorCode).Message;
            throw new InvalidOperationException(action + "失败：" + reason);
        }
        if (result.Result != 0) throw new InvalidOperationException($"{action}未完成（0x{result.Result:X8}）。");
    }

    private static bool SameGeneration(DesktopLayerState left, DesktopLayerState right) => left.Shell == right.Shell &&
        left.ProcessId == right.ProcessId && left.Targets == right.Targets && left.RequiresLayer == right.RequiresLayer;
    private static InvalidOperationException Changed() => new("Windows 桌面宿主已改变，请重新启用组件。");
}

internal readonly record struct DesktopLayerState(nint Shell, uint ProcessId, WidgetDesktopTargets Targets, bool RequiresLayer, nint WallpaperWorker);
internal readonly record struct DesktopLayerMessageResult(bool Completed, nuint Result, int ErrorCode = 0);

internal interface IDesktopLayerInitializationNative
{
    DesktopLayerState Read(WidgetDesktopTargets expected);
    bool IsShellProcessCurrent(DesktopLayerState expected);
    DesktopLayerMessageResult Send(nint shell, uint message, nuint operation, nint value, uint flags, uint timeoutMilliseconds);
}

internal sealed class DesktopLayerInitializationNative : IDesktopLayerInitializationNative
{
    private readonly WidgetDesktopTargetDiscovery _targets = new(new WidgetDesktopTargetNative());

    public DesktopLayerState Read(WidgetDesktopTargets expected)
    {
        var shell = GetShellWindow();
        _ = GetWindowThreadProcessId(shell, out var process);
        if (shell == 0 || process == 0 || ClassName(shell) != "Progman" || _targets.GetTargets() != expected) throw Changed();
        var raised = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && expected.DisplayParent == shell &&
            (GetWindowLongPtr(shell, -20).ToInt64() & 0x00200000) != 0 &&
            (GetWindowLongPtr(expected.IconView, -20).ToInt64() & 0x00080000) != 0;
        var worker = raised ? FindWallpaperWorker(shell, expected.IconView, process) : 0;
        _ = GetWindowThreadProcessId(shell, out var afterProcess);
        if (GetShellWindow() != shell || afterProcess != process || _targets.GetTargets() != expected) throw Changed();
        return new(shell, process, expected, raised, worker);
    }

    public bool IsShellProcessCurrent(DesktopLayerState expected)
    {
        try
        {
            if (GetShellWindow() != expected.Shell) return false;
            _ = GetWindowThreadProcessId(expected.Shell, out var processId);
            if (processId != expected.ProcessId) return false;
            using var process = Process.GetProcessById((int)processId);
            using var current = Process.GetCurrentProcess();
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return process.SessionId == current.SessionId && !process.HasExited &&
                string.Equals(process.MainModule?.FileName, explorer, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException) { return false; }
    }

    private static nint FindWallpaperWorker(nint shell, nint icons, uint process)
    {
        // Search only behind the icon view. A wallpaper WorkerW is normally disabled;
        // it is borrowed as evidence of Shell readiness, never enabled, moved or owned.
        var child = GetWindow(icons, 2);
        for (var index = 0; child != 0 && index < 4096; index++, child = GetWindow(child, 2))
        {
            if (GetParent(child) != shell || ClassName(child) != "WorkerW" || !IsWindowVisible(child) ||
                (GetWindowLongPtr(child, -16).ToInt64() & 0x40000000) == 0) continue;
            _ = GetWindowThreadProcessId(child, out var owner);
            if (owner == process && FindWindowEx(child, 0, "SHELLDLL_DefView", null) == 0) return child;
        }
        return 0;
    }

    public DesktopLayerMessageResult Send(nint shell, uint message, nuint operation, nint value, uint flags, uint timeoutMilliseconds)
    {
        Marshal.SetLastPInvokeError(0);
        var completed = SendMessageTimeout(shell, message, operation, value, flags, timeoutMilliseconds, out var result) != 0;
        return new(completed, result, completed ? 0 : Marshal.GetLastPInvokeError());
    }

    private static string ClassName(nint window)
    { var name = new StringBuilder(256); _ = GetClassName(window, name, name.Capacity); return name.ToString(); }
    private static InvalidOperationException Changed() => new("Windows 桌面宿主已改变，请重新启用组件。");
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint operation, nint value, uint flags, uint timeoutMilliseconds, out nuint result);
}
