using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Input;

public sealed class WindowsForegroundMonitor : IForegroundApplicationMonitor
{
    private readonly WinEventCallback _callback;
    private nint _hook;
    public WindowsForegroundMonitor() => _callback = (_, _, _, _, _, _, _) => Report();
    public event Action<ForegroundApplication>? Changed;
    public ForegroundApplication? Current => ReadCurrent();
    public void Start()
    {
        if (_hook != 0) return;
        _hook = SetWinEventHook(3, 3, 0, _callback, 0, 0, 0); // Out-of-context foreground notifications only.
        if (_hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    private void Report() { if (_hook != 0 && ReadCurrent() is { } foreground) Changed?.Invoke(foreground); }
    private static ForegroundApplication? ReadCurrent()
    {
        var window = GetForegroundWindow(); if (window == 0) return null;
        GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId) return new(window.ToInt64(), "");
        var handle = OpenProcess(0x1000, false, process);
        if (handle == 0) return new(window.ToInt64(), "");
        try
        {
            var buffer = new StringBuilder(32768); var length = buffer.Capacity;
            return new(window.ToInt64(), QueryFullProcessImageName(handle, 0, buffer, ref length) ? buffer.ToString() : "");
        }
        finally { CloseHandle(handle); }
    }
    public void Dispose() { var hook = _hook; _hook = 0; if (hook != 0) UnhookWinEvent(hook); }
    private delegate void WinEventCallback(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref int length);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
}
