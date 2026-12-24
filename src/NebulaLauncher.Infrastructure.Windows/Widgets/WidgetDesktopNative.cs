using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

internal sealed class WidgetDesktopNative : IWidgetDesktopNative
{
    private const string CompanionClass = "NebulaLauncher.DesktopComposition.1";
    private static readonly WindowProcedure CompanionProcedure = CompanionMessage;
    private static readonly object ClassGate = new();
    private static ushort _classAtom;
    private static long _nextCompanion;
    // Opaque negative leases prevent an old attachment from destroying a reused native HWND.
    private readonly Dictionary<nint, OwnedCompanion> _companions = [];
    private readonly WidgetDesktopTargetDiscovery _targets = new(new WidgetDesktopTargetNative());
    private readonly WindowsDesktopLayerInitialization _layer = WindowsDesktopLayerInitialization.Shared;

    public WidgetDesktopTargets GetTargets() => _targets.GetTargets();
    public WidgetDesktopTargets PrepareTargets() => _layer.Prepare(GetTargets()).Targets;

    public bool TargetsCurrent(WidgetDesktopTargets targets)
    { try { return targets == GetTargets() && _layer.IsReady(targets); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return false; } }

    public bool IsOwnedChild(nint window, nint parent) => IsWindow(window) && BelongsTo(window, (uint)Environment.ProcessId) &&
        GetParent(window) == parent && (ReadStyle(window) & 0x40000000L) != 0;

    public bool SameDpiContext(nint window, nint parent)
    {
        var source = GetWindowDpiAwarenessContext(window); var target = GetWindowDpiAwarenessContext(parent);
        return source != 0 && target != 0 && AreDpiAwarenessContextsEqual(source, target);
    }

    public nint CreateCompanion(nint parent)
    {
        var targets = GetTargets();
        if (targets.DisplayParent != parent) throw Unavailable();
        var layer = _layer.Capture(targets);
        EnsureCompanionClass();
        var hwnd = CreateWindowEx(0x08200080, CompanionClass, "", 0x48000000, 0, 0, 1, 1, parent, 0, GetModuleHandle(null), 0);
        if (hwnd == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var serial = Interlocked.Increment(ref _nextCompanion); var lease = new nint(-serial - 16); var token = new nint(serial);
        try
        {
            WriteLong(hwnd, -21, token);
            if (!_layer.IsCurrent(layer)) throw Unavailable();
            _companions.Add(lease, new(hwnd, token, parent, layer)); return lease;
        }
        catch { _ = DestroyWindow(hwnd); throw; }
    }

    public bool IsCompanion(nint window) => _companions.TryGetValue(window, out var owned) && CompanionMatches(owned) && _layer.IsCurrent(owned.Layer);

    public IWidgetDesktopComposition Compose(nint companion, nint displayWindow)
    {
        if (!IsCompanion(companion) || !BelongsTo(displayWindow, (uint)Environment.ProcessId)) throw new InvalidOperationException("组件显示窗口不属于当前程序。");
        return new WidgetDesktopComposition(Resolve(companion), displayWindow);
    }

    public void Move(nint window, nint parent, WidgetDesktopBounds bounds, nint insertAfter)
    {
        var hwnd = Resolve(window);
        if (!IsOwnedChild(hwnd, parent)) throw new InvalidOperationException("组件窗口的桌面宿主已改变。");
        var point = new Point(bounds.X, bounds.Y);
        Marshal.SetLastPInvokeError(0);
        if (MapWindowPoints(0, parent, ref point, 1) == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var style = ReadStyle(hwnd);
        if ((style & 0x04000000L) != 0) WriteLong(hwnd, -16, new nint(style & ~0x04000000L));
        if (!SetWindowPos(hwnd, insertAfter, point.X, point.Y, bounds.Width, bounds.Height, 0x10 | 0x20)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public void Show(nint window, bool visible)
    {
        var hwnd = Resolve(window);
        _ = ShowWindow(hwnd, visible ? 8 : 0); // SW_SHOWNA / SW_HIDE, never activation.
    }

    public void SetInputRegion(nint inputWindow, WidgetDesktopBounds? bounds, IReadOnlyList<DesktopIconBounds> icons)
    {
        RequireOwned(inputWindow);
        nint region = 0;
        try
        {
            if (bounds is not { } size) region = CreateRectRgn(0, 0, 0, 0);
            else
            {
                var cut = Math.Clamp(size.CutSize, 0, Math.Min(size.Width, size.Height) / 4);
                Point[] outline = [new(cut, 0), new(size.Width, 0), new(size.Width, size.Height - cut), new(size.Width - cut, size.Height), new(0, size.Height), new(0, cut)];
                region = CreatePolygonRgn(outline, outline.Length, 2);
                if (region == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                foreach (var icon in icons)
                {
                    var left = (int)Math.Clamp((long)icon.Left - size.X, 0L, size.Width);
                    var top = (int)Math.Clamp((long)icon.Top - size.Y, 0L, size.Height);
                    var right = (int)Math.Clamp((long)icon.Right - size.X, 0L, size.Width);
                    var bottom = (int)Math.Clamp((long)icon.Bottom - size.Y, 0L, size.Height);
                    if (right <= left || bottom <= top) continue;
                    var exclusion = CreateRectRgn(left, top, right, bottom);
                    if (exclusion == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    try { if (CombineRgn(region, region, exclusion, 4) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError()); }
                    finally { _ = DeleteObject(exclusion); }
                }
            }
            if (region == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (SetWindowRgn(inputWindow, region, true) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            region = 0; // Windows owns the region after a successful SetWindowRgn.
        }
        finally { if (region != 0) _ = DeleteObject(region); }
    }

    public void DestroyCompanion(nint window)
    {
        if (!_companions.TryGetValue(window, out var owned)) return;
        if (CompanionMatches(owned) && !DestroyWindow(owned.Window)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        _companions.Remove(window);
    }

    private nint Resolve(nint window)
    {
        if (_companions.TryGetValue(window, out var companion))
        {
            if (!CompanionMatches(companion)) throw new InvalidOperationException("组件显示图层已失效。");
            return companion.Window;
        }
        RequireOwned(window); return window;
    }
    private static bool CompanionMatches(OwnedCompanion owned) => IsWindow(owned.Window) && BelongsTo(owned.Window, (uint)Environment.ProcessId) &&
        GetParent(owned.Window) == owned.Parent && ClassName(owned.Window) == CompanionClass && GetWindowLongPtr(owned.Window, -21) == owned.Token;
    private static void RequireOwned(nint window)
    { if (!IsWindow(window) || !BelongsTo(window, (uint)Environment.ProcessId)) throw new InvalidOperationException("组件窗口不属于当前程序。"); }
    private static bool BelongsTo(nint window, uint process) { _ = GetWindowThreadProcessId(window, out var owner); return owner == process; }
    private static string ClassName(nint window) { var name = new StringBuilder(256); _ = GetClassName(window, name, name.Capacity); return name.ToString(); }
    private static long ReadStyle(nint window) => GetWindowLongPtr(window, -16).ToInt64();
    private static void WriteLong(nint window, int index, nint value)
    { Marshal.SetLastPInvokeError(0); if (SetWindowLongPtr(window, index, value) == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError()); }
    private static InvalidOperationException Unavailable() => new("未找到可用的 Windows 桌面图标宿主。");
    private static void EnsureCompanionClass()
    {
        lock (ClassGate)
        {
            if (_classAtom != 0) return;
            var windowClass = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = CompanionProcedure, Instance = GetModuleHandle(null), Name = CompanionClass };
            _classAtom = RegisterClassEx(ref windowClass);
            if (_classAtom == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
    private static nint CompanionMessage(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == 0x14) return 1;
        if (message == 0x21) return 3;
        if (message == 0x84) return -1;
        if (message == 0xF) { _ = BeginPaint(window, out var paint); _ = EndPaint(window, ref paint); return 0; }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private sealed record OwnedCompanion(nint Window, nint Token, nint Parent, DesktopLayerState Layer);
    [StructLayout(LayoutKind.Sequential)] private struct Point(int x, int y) { public int X = x, Y = y; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
    {
        public uint Size, Style; public WindowProcedure Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background;
        public string? Menu; public string Name; public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Paint
    {
        public nint Dc; public int Erase, Left, Top, Right, Bottom, Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern int MapWindowPoints(nint from, nint to, ref Point point, uint count);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint window, out Paint paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint window, ref Paint paint);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreatePolygonRgn([In] Point[] points, int count, int fillMode);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int CombineRgn(nint destination, nint source1, nint source2, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
