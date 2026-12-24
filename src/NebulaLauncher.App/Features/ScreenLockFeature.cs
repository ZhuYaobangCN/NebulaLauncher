using System.Windows.Interop;
using System.Windows.Threading;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Features;

public sealed class ScreenLockFeature : IDisposable
{
    private readonly IGlobalHotkey _hotkey;
    private readonly ScreenLockService _service;
    private readonly HwndSource _messages;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _heartbeat = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ISystemSessionMonitor? _systemSession;
    private readonly IScreenLockDiagnostics? _diagnostics;
    private readonly object _sessionGate = new();
    private long _observedSessionVersion = -1, _interruptedSessionVersion = -1, _appliedInterruption = -1;
    private long _publishedSessionVersion = -1;
    private bool _disposed;
    public string? HotkeyError { get; private set; }
    public HotkeyGesture Gesture { get; private set; } = HotkeyGesture.ScreenLock;
    public bool IsEnabled { get; private set; }
    public bool IsHotkeyEnabled { get; private set; } = true;
    public bool IsReconfiguringShortcuts { get; set; }
    public Func<bool>? CanHandleShortcut { get; set; }
    public bool CanReconfigureShortcut => !_disposed && !IsLocked && !_service.IsUnlocking && !_service.IsReleasingInput;
    public bool IsLocked => _service.IsLocked;
    public bool IsSessionUnavailable => _systemSession?.State.IsInteractive == false || _service.IsSessionSuspended;
    public bool IsBlocking => IsLocked || _systemSession?.State.IsSessionBlocked == true;
    public event Action? Locking;
    public event Action<ScreenLockResult>? Completed;

    public ScreenLockFeature(IGlobalHotkey hotkey, ScreenLockService service, ISystemSessionMonitor? sessionMonitor = null,
        IScreenLockDiagnostics? diagnostics = null, HotkeyGesture? gesture = null, bool enabled = true, bool hotkeyEnabled = true)
    {
        _hotkey = hotkey; _service = service; _systemSession = sessionMonitor; _diagnostics = diagnostics;
        _messages = new HwndSource(new HwndSourceParameters("Nebula screen lock") { Width = 0, Height = 0, WindowStyle = 0 });
        Gesture = gesture ?? HotkeyGesture.ScreenLock;
        IsEnabled = enabled;
        IsHotkeyEnabled = hotkeyEnabled;
        if (!_service.TryConfigureShortcut(Gesture, out var configurationError)) HotkeyError = configurationError;
        else if (enabled && hotkeyEnabled && !_hotkey.TryRegister(_messages.Handle, Gesture, out var error)) HotkeyError = error;
        _diagnostics.RecordSafely(!enabled ? "lock_feature_disabled" : hotkeyEnabled ? "unlock_hotkey_registered" : "lock_activation_hotkey_disabled", success: HotkeyError is null);
        _hotkey.Pressed += OnPressed; _service.UnlockRequested += OnUnlockRequested; _service.Faulted += OnFaulted;
        _service.ActivityDetected += OnActivityDetected;
        _heartbeat.Tick += (_, _) => _service.KeepAlive();
        if (_systemSession is not null)
        {
            _systemSession.Changed += OnSystemSessionChanged;
            OnSystemSessionChanged(_systemSession.State);
            SynchronizeSystemSession();
        }
    }

    private async void OnPressed(object? sender, EventArgs e)
    { if (IsEnabled && IsHotkeyEnabled && HotkeyError is null && CanHandleShortcut?.Invoke() != false) await ToggleAsync(); }
    public void ReleaseHotkey()
    {
        if (!CanReconfigureShortcut) throw new InvalidOperationException("锁定或松键保护期间不能修改快捷键。");
        _hotkey.Dispose();
        // Even a tray-only lock needs its mandatory guard profile confirmed after a transaction.
        HotkeyError = IsEnabled ? "临时锁定解锁按键尚未确认，锁定功能暂不可用。" : null;
    }
    public bool TryRegisterGesture(HotkeyGesture gesture, out string? error, bool hotkeyEnabled = true)
    {
        if (!CanReconfigureShortcut) { error = "锁定或松键保护期间不能修改快捷键。"; return false; }
        if (!_service.TryConfigureShortcut(gesture, out error)) { HotkeyError = error; return false; }
        if (!IsEnabled || !hotkeyEnabled)
        { _hotkey.Dispose(); Gesture = gesture; IsHotkeyEnabled = hotkeyEnabled; HotkeyError = null; error = null; return true; }
        if (!_hotkey.TryRegister(_messages.Handle, gesture, out error)) { HotkeyError = error; return false; }
        Gesture = gesture; IsHotkeyEnabled = true; HotkeyError = null; return true;
    }

    public bool TrySetEnabled(bool enabled, out string? error) => TrySetEnabled(enabled, false, out error);

    internal bool TrySetEnabled(bool enabled, bool duringUpdate, out string? error)
    {
        if (!CanReconfigureShortcut || IsReconfiguringShortcuts && !duringUpdate)
        { error = "锁定、松键保护或保存设置期间不能开关临时锁定。"; return false; }
        if (IsEnabled == enabled && (!enabled || HotkeyError is null)) { error = null; return true; }
        if (!enabled)
        {
            _hotkey.Dispose(); IsEnabled = false; HotkeyError = null;
            _diagnostics.RecordSafely("lock_feature_disabled", success: true);
            error = null; return true;
        }
        if (!_service.TryConfigureShortcut(Gesture, out error)) return false;
        if (IsHotkeyEnabled && !_hotkey.TryRegister(_messages.Handle, Gesture, out error)) return false;
        error = null;
        IsEnabled = true; HotkeyError = null;
        _diagnostics.RecordSafely(IsHotkeyEnabled ? "unlock_hotkey_registered" : "lock_activation_hotkey_disabled", success: true);
        return true;
    }
    public async Task<ScreenLockResult> ToggleAsync()
    {
        if (_disposed) return new(false, false, "屏幕锁定模块已关闭。");
        if (!IsEnabled) return new(false, false, "临时锁定已关闭。");
        if (IsReconfiguringShortcuts) return new(false, false, "正在保存快捷键，请稍后再锁定。");
        SynchronizeSystemSession();
        if (IsSessionUnavailable)
        {
            _diagnostics.RecordSafely("lock_request_rejected", "session_unavailable");
            return new(false, false, _systemSession?.State.Message ?? "Windows 会话不可用，临时锁定已暂停。");
        }
        if (!IsLocked && _service.IsReleasingInput) return new(false, false, "请先松开锁定快捷键。");
        var sessionVersion = _systemSession?.State.Version;
        ScreenLockResult result;
        if (IsLocked) result = await _service.UnlockAsync();
        else if (HotkeyError is not null) result = new(false, false, $"{Gesture} 被占用，屏幕锁定暂不可用。");
        else { Locking?.Invoke(); result = _service.Lock(); }
        SynchronizeSystemSession();
        if (_disposed || sessionVersion != _systemSession?.State.Version) return new(false, IsLocked, "Windows 会话已变化，本次锁定操作已取消。");
        if (result.IsLocked) _heartbeat.Start(); else _heartbeat.Stop();
        if (!_disposed) Completed?.Invoke(result);
        return result;
    }

    private void OnUnlockRequested(long generation)
    {
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(new Action(async () =>
        {
            // A delayed key event must never create a new lock after cancellation or disposal.
            if (!_disposed && IsLocked && _service.Generation == generation)
            {
                var sessionVersion = _systemSession?.State.Version;
                var result = await _service.UnlockAsync();
                SynchronizeSystemSession();
                if (_disposed || sessionVersion != _systemSession?.State.Version || _service.Generation != generation && IsLocked || IsSessionUnavailable) return;
                if (!result.IsLocked) _heartbeat.Stop();
                if (!_disposed) Completed?.Invoke(result);
            }
        }));
    }

    private void OnSystemSessionChanged(SystemSessionState state)
    {
        lock (_sessionGate)
        {
            if (_disposed || state.Version <= _observedSessionVersion) return;
            _observedSessionVersion = state.Version;
            if (!state.IsInteractive)
            {
                _interruptedSessionVersion = state.Version;
                // Stop hooks before posting to WPF. The UI may be busy or waiting for a verifier.
                _service.AbortInputForSystemSession();
            }
        }
        if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(new Action(SynchronizeSystemSession));
    }

    private void SynchronizeSystemSession()
    {
        if (_disposed || _systemSession is null) return;
        long interrupted;
        lock (_sessionGate) interrupted = _interruptedSessionVersion;
        var terminated = interrupted > _appliedInterruption;
        if (terminated)
        {
            _appliedInterruption = interrupted; _heartbeat.Stop(); _service.SuspendForSystemSession();
        }
        var state = _systemSession.State;
        if (state.IsInteractive) _service.ResumeSystemSession();
        if (state.Version <= _publishedSessionVersion && !terminated) return;
        _publishedSessionVersion = state.Version;
        Completed?.Invoke(new(true, IsLocked, state.IsInteractive
            ? IsHotkeyEnabled ? $"Windows 会话已恢复；临时锁定保持关闭，可重新按 {Gesture} 启用。"
                : "Windows 会话已恢复；临时锁定保持关闭，可从托盘再次启用。"
            : state.Message));
    }

    private void OnFaulted(string message)
    {
        if (_dispatcher.HasShutdownStarted) return;
        var generation = _service.Generation;
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || _service.Generation != generation) return;
            _heartbeat.Stop(); _service.Release(); Completed?.Invoke(new(false, false, message));
            _diagnostics.RecordSafely("lock_fault_released", message, generation);
        }));
    }

    private void OnActivityDetected(long generation)
    {
        if (_dispatcher.HasShutdownStarted || _disposed) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_disposed) _service.NotifyActivity(generation);
        }));
    }

    internal void ReleaseForExit()
    {
        if (_disposed) return;
        _heartbeat.Stop();
        _service.AbortInputForSystemSession();
        _service.Release();
        if (_service.IsLocked || _service.IsReleasingInput)
            throw new InvalidOperationException("临时输入保护尚未确认解除。");
    }

    public void Dispose()
    {
        lock (_sessionGate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _heartbeat.Stop();
        if (_systemSession is not null) _systemSession.Changed -= OnSystemSessionChanged;
        _hotkey.Pressed -= OnPressed; _service.UnlockRequested -= OnUnlockRequested; _service.Faulted -= OnFaulted;
        _service.ActivityDetected -= OnActivityDetected;
        try { _service.AbortInputForSystemSession(); _service.Dispose(); }
        finally { _systemSession?.Dispose(); _hotkey.Dispose(); _messages.Dispose(); }
    }
}
