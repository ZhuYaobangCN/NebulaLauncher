using System.Runtime.InteropServices;
using System.Windows.Interop;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public sealed class WindowsGlobalHotkey : IGlobalHotkey
{
    private static int _nextId;
    private int _hotkeyId;
    private const int WmHotkey = 0x0312;
    private HwndSource? _source;
    private nint _handle;
    private HotkeyGesture? _gesture;
    public event EventHandler? Pressed;

    public bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error)
    {
        try { ShortcutConfiguration.ValidateGlobalGesture(gesture); }
        catch (ArgumentException exception) { error = exception.Message; return false; }
        if (_handle == windowHandle && _gesture is not null && ShortcutConfiguration.Same(_gesture, gesture))
        { error = null; return true; }
        var source = HwndSource.FromHwnd(windowHandle)
            ?? throw new ArgumentException("窗口尚未初始化。", nameof(windowHandle));
        // Never reuse a previous registration ID: Windows may still have its
        // WM_HOTKEY queued when the owning combination is replaced or restored.
        var newId = AllocateId();
        if (!RegisterHotKey(windowHandle, newId, (uint)gesture.Modifiers | 0x4000, gesture.VirtualKey))
        {
            var code = Marshal.GetLastWin32Error();
            error = $"无法注册 {gesture}（错误 {code}），可能已被占用。仍可使用托盘菜单。";
            return false;
        }
        // Keep the current registration intact until Windows accepts its replacement.
        Dispose();
        _hotkeyId = newId; _source = source; _gesture = gesture;
        _handle = windowHandle;
        _source.AddHook(WindowProcedure);
        error = null;
        return true;
    }

    private nint WindowProcedure(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == _hotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return 0;
    }

    public void Dispose()
    {
        if (_handle != 0) UnregisterHotKey(_handle, _hotkeyId);
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowProcedure);
        _source = null;
        _handle = 0;
        _gesture = null;
    }

    private static int AllocateId()
    {
        var id = Interlocked.Increment(ref _nextId);
        return id <= 0xBFFF ? id : throw new InvalidOperationException("快捷键注册标识已耗尽。");
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
