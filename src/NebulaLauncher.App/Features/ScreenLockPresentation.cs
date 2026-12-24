using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NebulaLauncher.App.Controls;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.App.Features;

public sealed class ScreenLockPresentation : IScreenLockPresentation
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<string, Window> _windows = [];
    private bool _active, _closing;
    private HotkeyGesture _unlockGesture = HotkeyGesture.ScreenLock;
    public event Action<string>? Faulted;
    public void ConfigureUnlockGesture(HotkeyGesture gesture)
    {
        if (_active) throw new InvalidOperationException("锁定显示期间不能修改解锁快捷键。");
        _unlockGesture = gesture;
    }

    public void Show()
    {
        _active = true;
        try { UpdateScreens(); SystemEvents.DisplaySettingsChanged += DisplayChanged; }
        catch (Exception) { Hide(); throw; }
    }

    private void UpdateScreens()
    {
        var screens = Forms.Screen.AllScreens;
        if (screens.Length == 0) throw new InvalidOperationException("没有可显示锁定提示的屏幕。");
        foreach (var screen in screens)
        {
            if (!_windows.TryGetValue(screen.DeviceName, out var window))
            {
                window = new Window { Title = "星云启动器 · 临时屏幕锁定", WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
                    Topmost = true, ShowInTaskbar = false, ShowActivated = false, Width = 1, Height = 1,
                    Content = new LockBarrierBorder() };
                AutomationProperties.SetName(window, $"屏幕已临时锁定；{_unlockGesture} 解锁");
                window.PreviewKeyDown += (_, e) => e.Handled = true;
                window.PreviewMouseDown += (_, e) => e.Handled = true;
                window.Closed += (_, _) => { if (_active && !_closing) Faulted?.Invoke("锁定遮罩已关闭，已恢复输入。"); };
                _windows.Add(screen.DeviceName, window);
            }
            var handle = new WindowInteropHelper(window).EnsureHandle();
            var bounds = screen.Bounds;
            if (!SetWindowPos(handle, new(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010))
                throw new InvalidOperationException("无法覆盖显示器。");
            window.Show();
            // Reapply after Show, which can update initial WPF size and DPI.
            if (!SetWindowPos(handle, new(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010))
                throw new InvalidOperationException("无法定位锁定遮罩。");
        }
        _closing = true;
        try
        {
            foreach (var device in _windows.Keys.Where(k => !screens.Any(s => s.DeviceName == k)).ToArray())
            { _windows[device].Close(); _windows.Remove(device); }
        }
        finally { _closing = false; }
    }

    private void DisplayChanged(object? sender, EventArgs e)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_active) return;
            try { UpdateScreens(); }
            catch (Exception) { Faulted?.Invoke("显示器更新失败，已恢复输入。"); }
        }));
    }

    public void Hide()
    {
        _active = false; SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        foreach (var window in _windows.Values.ToArray()) window.Close();
        _windows.Clear();
    }
    public void NotifyActivity()
    {
        if (!_active) return;
        foreach (var window in _windows.Values)
            if (window.Content is LockBarrierBorder border) border.NotifyActivity();
    }
    public void Dispose() => Hide();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
