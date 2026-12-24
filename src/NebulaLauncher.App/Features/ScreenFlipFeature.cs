using System.Windows.Interop;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Features;

public sealed class ScreenFlipFeature : IDisposable
{
    private readonly IGlobalHotkey _hotkey;
    private readonly ScreenFlipService _service;
    private readonly HwndSource _messages;
    private bool _busy;
    private bool _disposed;
    public string? HotkeyError { get; private set; }
    public HotkeyGesture Gesture { get; private set; } = HotkeyGesture.ScreenFlip;
    public bool IsEnabled { get; private set; }
    public bool IsHotkeyEnabled { get; private set; } = true;
    public bool IsReconfiguringShortcuts { get; set; }
    public bool CanReconfigureShortcut => !_busy && !_disposed;
    public bool HasPendingRestore => _service.HasPendingRestore;
    public Func<bool>? CanExecute { get; set; }
    public Func<bool>? CanHandleShortcut { get; set; }
    public event Action<ScreenFlipResult>? Completed;

    public ScreenFlipFeature(IGlobalHotkey hotkey, ScreenFlipService service, HotkeyGesture? gesture = null, bool enabled = true,
        bool hotkeyEnabled = true)
    {
        _hotkey = hotkey;
        _service = service;
        _messages = new HwndSource(new HwndSourceParameters("Nebula screen flip") { Width = 0, Height = 0, WindowStyle = 0 });
        Gesture = gesture ?? HotkeyGesture.ScreenFlip;
        IsEnabled = enabled;
        IsHotkeyEnabled = hotkeyEnabled;
        if (enabled && hotkeyEnabled && !_hotkey.TryRegister(_messages.Handle, Gesture, out var error)) HotkeyError = error;
        _hotkey.Pressed += OnPressed;
    }

    private void OnPressed(object? sender, EventArgs e)
    { if (IsEnabled && IsHotkeyEnabled && HotkeyError is null && CanHandleShortcut?.Invoke() != false) Toggle(); }
    public ScreenFlipResult Toggle() => Execute(_service.Toggle);
    public ScreenFlipResult Restore() => Execute(_service.Restore);
    internal bool RestoreForExit()
    {
        if (_disposed) return !_service.HasPendingRestore;
        if (_busy || IsReconfiguringShortcuts) return false;
        // Maintenance has suspended normal actions. Restoration must still run
        // while CanExecute correctly rejects new user operations.
        var result = _service.HasPendingRestore ? _service.Restore() : new ScreenFlipResult(true, "没有需要恢复的屏幕。");
        if (!result.Success) Completed?.Invoke(result);
        return result.Success && !_service.HasPendingRestore;
    }
    public void ReleaseHotkey()
    {
        if (!CanReconfigureShortcut) throw new InvalidOperationException("屏幕方向正在切换。");
        _hotkey.Dispose();
        HotkeyError = IsEnabled && IsHotkeyEnabled ? "屏幕翻转快捷键尚未注册，仍可通过托盘操作。" : null;
    }
    public bool TryRegisterGesture(HotkeyGesture gesture, out string? error, bool hotkeyEnabled = true)
    {
        if (!CanReconfigureShortcut) { error = "屏幕方向正在切换。"; return false; }
        try { ShortcutConfiguration.ValidateGlobalGesture(gesture); }
        catch (Exception exception) { error = exception.Message; return false; }
        if (!IsEnabled || !hotkeyEnabled)
        { _hotkey.Dispose(); Gesture = gesture; IsHotkeyEnabled = hotkeyEnabled; HotkeyError = null; error = null; return true; }
        if (!_hotkey.TryRegister(_messages.Handle, gesture, out error)) { HotkeyError = error; return false; }
        Gesture = gesture; IsHotkeyEnabled = true; HotkeyError = null; return true;
    }

    public bool TrySetEnabled(bool enabled, out string? error) => TrySetEnabled(enabled, false, out error);

    // The controller owns the suspension scope through persistence and rollback.
    internal bool TrySetEnabled(bool enabled, bool duringUpdate, out string? error)
    {
        if (!CanReconfigureShortcut || IsReconfiguringShortcuts && !duringUpdate)
        { error = "屏幕方向正在切换或保存设置。"; return false; }
        if (IsEnabled == enabled && (!enabled || HotkeyError is null)) { error = null; return true; }
        if (!enabled)
        {
            if (_service.HasPendingRestore)
            {
                var restored = Execute(_service.Restore, duringUpdate);
                if (!restored.Success) { error = restored.Message; return false; }
            }
            _hotkey.Dispose(); IsEnabled = false; HotkeyError = null;
            error = null; return true;
        }
        if (IsHotkeyEnabled && !_hotkey.TryRegister(_messages.Handle, Gesture, out error)) return false;
        error = null;
        IsEnabled = true; HotkeyError = null; return true;
    }

    private ScreenFlipResult Execute(Func<ScreenFlipResult> operation, bool duringUpdate = false)
    {
        if (_disposed || _busy || IsReconfiguringShortcuts && !duringUpdate) return new(false, "屏幕方向正在切换或保存设置。");
        if (!IsEnabled) return new(false, "屏幕翻转已关闭。");
        if (CanExecute?.Invoke() == false) return new(false, "屏幕锁定时暂不可切换方向。");
        _busy = true;
        try
        {
            var result = operation();
            Completed?.Invoke(result);
            return result;
        }
        finally { _busy = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        // Exit has already disabled new actions. Cleanup still restores a rotation
        // owned by this service, whose identity/external-change checks remain active.
        if (_service.HasPendingRestore) _service.Restore();
        _disposed = true;
        _hotkey.Pressed -= OnPressed;
        _hotkey.Dispose();
        _messages.Dispose();
    }
}
