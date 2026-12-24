using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Features;

public sealed class GlobalShortcutBindingsController : IShortcutBindingsController, IDisposable
{
    private readonly IGlobalHotkey _launcher;
    private readonly nint _handle;
    private readonly ScreenFlipFeature _flip;
    private readonly ScreenLockFeature _lock;
    private readonly IGlobalHotkey? _timerWidget;
    private readonly IGlobalHotkey? _dateWidget;
    private readonly IGlobalHotkey? _systemStatusWidget;
    private readonly IGlobalHotkey? _audioSpectrumWidget;
    private readonly IGlobalHotkey? _aiUsageWidget;
    private ShortcutConfiguration _current;
    private bool _timerEnabled, _dateEnabled, _timerHealthy = true, _dateHealthy = true;
    private bool _systemStatusEnabled, _systemStatusHealthy = true;
    private bool _audioSpectrumEnabled, _audioSpectrumHealthy = true;
    private bool _aiUsageEnabled, _aiUsageHealthy = true;
    private string? _timerError, _dateError;
    private string? _systemStatusError;
    private string? _audioSpectrumError;
    private string? _aiUsageError;
    private bool _registrationsHealthy;
    private bool _disposed;
    public bool IsUpdating { get; private set; }
    public Func<bool>? CanHandleWidgetShortcut { get; set; }
    public event Action? TimerWidgetPressed;
    public event Action? DateWidgetPressed;
    public event Action? SystemStatusWidgetPressed;
    public event Action? AudioSpectrumWidgetPressed;
    public event Action? AiUsageWidgetPressed;
    public string? WidgetHotkeyError => new[] { _timerError, _dateError, _systemStatusError, _audioSpectrumError, _aiUsageError }.Any(error => error is not null)
        ? string.Join(" ", new[] { _timerError, _dateError, _systemStatusError, _audioSpectrumError, _aiUsageError }.Where(error => error is not null)) : null;

    public GlobalShortcutBindingsController(IGlobalHotkey launcher, nint handle, ScreenFlipFeature flip, ScreenLockFeature screenLock,
        ShortcutConfiguration current, bool initialBindingsRegistered = true, IGlobalHotkey? timerWidget = null,
        IGlobalHotkey? dateWidget = null, bool timerEnabled = true, bool dateEnabled = true,
        IGlobalHotkey? systemStatusWidget = null, bool systemStatusEnabled = true,
        IGlobalHotkey? audioSpectrumWidget = null, bool audioSpectrumEnabled = true,
        IGlobalHotkey? aiUsageWidget = null, bool aiUsageEnabled = true)
    {
        _launcher = launcher; _handle = handle; _flip = flip; _lock = screenLock; _current = current;
        _timerWidget = timerWidget; _dateWidget = dateWidget; _timerEnabled = timerEnabled; _dateEnabled = dateEnabled;
        _systemStatusWidget = systemStatusWidget; _systemStatusEnabled = systemStatusEnabled;
        _audioSpectrumWidget = audioSpectrumWidget; _audioSpectrumEnabled = audioSpectrumEnabled;
        _aiUsageWidget = aiUsageWidget; _aiUsageEnabled = aiUsageEnabled;
        if (_timerWidget is not null) _timerWidget.Pressed += OnTimerPressed;
        if (_dateWidget is not null) _dateWidget.Pressed += OnDatePressed;
        if (_systemStatusWidget is not null) _systemStatusWidget.Pressed += OnSystemStatusPressed;
        if (_audioSpectrumWidget is not null) _audioSpectrumWidget.Pressed += OnAudioSpectrumPressed;
        if (_aiUsageWidget is not null) _aiUsageWidget.Pressed += OnAiUsagePressed;
        RegisterWidgets(current, out _);
        _registrationsHealthy = initialBindingsRegistered && (!flip.IsEnabled || flip.HotkeyError is null) &&
            (!screenLock.IsEnabled || screenLock.HotkeyError is null) && _timerHealthy && _dateHealthy && _systemStatusHealthy && _audioSpectrumHealthy && _aiUsageHealthy &&
            flip.IsHotkeyEnabled == current.ScreenFlipHotkeyEnabled && screenLock.IsHotkeyEnabled == current.ScreenLockHotkeyEnabled &&
            ShortcutConfiguration.Same(flip.Gesture, current.ScreenFlip) && ShortcutConfiguration.Same(screenLock.Gesture, current.ScreenLock);
    }

    public IDisposable BeginUpdate()
    {
        if (_disposed || IsUpdating || !_lock.CanReconfigureShortcut || !_flip.CanReconfigureShortcut)
            throw new InvalidOperationException("锁定、松键保护或屏幕方向切换期间不能修改快捷键。");
        IsUpdating = true; _flip.IsReconfiguringShortcuts = true; _lock.IsReconfiguringShortcuts = true;
        return new UpdateScope(this);
    }

    public bool TrySetScreenFlipEnabled(bool enabled, out string? error) => TrySetEnabled(_flip, enabled, out error);
    public bool TrySetScreenLockEnabled(bool enabled, out string? error)
    {
        if (!CanChangeFeatures(out error)) return false;
        var applied = _lock.TrySetEnabled(enabled, duringUpdate: true, out error);
        _registrationsHealthy &= !_lock.IsEnabled || _lock.HotkeyError is null;
        return applied;
    }
    private bool TrySetEnabled(ScreenFlipFeature feature, bool enabled, out string? error)
    {
        if (!CanChangeFeatures(out error)) return false;
        var applied = feature.TrySetEnabled(enabled, duringUpdate: true, out error);
        _registrationsHealthy &= !feature.IsEnabled || feature.HotkeyError is null;
        return applied;
    }

    public bool TrySetWidgetEnabled(DesktopWidgetKind kind, bool enabled, out string? error)
    {
        if (!CanChangeFeatures(out error)) return false;
        if (kind is not (DesktopWidgetKind.Timer or DesktopWidgetKind.Date or DesktopWidgetKind.SystemStatus or DesktopWidgetKind.AudioSpectrum or DesktopWidgetKind.AiUsage))
        { error = "不支持的小组件类型。"; return false; }
        if (kind == DesktopWidgetKind.AiUsage)
        {
            if (_aiUsageEnabled == enabled && _aiUsageHealthy) { error = null; return true; }
            if (!TryRegisterWidget(_aiUsageWidget, _current.AiUsageWidget, enabled, out error)) return false;
            _aiUsageEnabled = enabled; _aiUsageHealthy = true; _aiUsageError = null;
            return true;
        }
        if (kind == DesktopWidgetKind.AudioSpectrum)
        {
            if (_audioSpectrumEnabled == enabled && _audioSpectrumHealthy) { error = null; return true; }
            if (!TryRegisterWidget(_audioSpectrumWidget, _current.AudioSpectrumWidget, enabled, out error)) return false;
            _audioSpectrumEnabled = enabled; _audioSpectrumHealthy = true; _audioSpectrumError = null;
            return true;
        }
        if (kind == DesktopWidgetKind.SystemStatus)
        {
            if (_systemStatusEnabled == enabled && _systemStatusHealthy) { error = null; return true; }
            if (!TryRegisterWidget(_systemStatusWidget, _current.SystemStatusWidget, enabled, out error)) return false;
            _systemStatusEnabled = enabled; _systemStatusHealthy = true; _systemStatusError = null;
            return true;
        }
        var isTimer = kind == DesktopWidgetKind.Timer;
        var previous = isTimer ? _timerEnabled : _dateEnabled;
        var healthy = isTimer ? _timerHealthy : _dateHealthy;
        if (previous == enabled && healthy) { error = null; return true; }
        // IGlobalHotkey keeps the current registration if its replacement conflicts.
        if (!TryRegisterWidget(isTimer ? _timerWidget : _dateWidget,
                isTimer ? _current.TimerWidget : _current.DateWidget, enabled, out error)) return false;
        if (isTimer) { _timerEnabled = enabled; _timerHealthy = true; _timerError = null; }
        else { _dateEnabled = enabled; _dateHealthy = true; _dateError = null; }
        return true;
    }

    private bool CanChangeFeatures(out string? error)
    {
        if (_disposed || !IsUpdating || !_lock.CanReconfigureShortcut || !_flip.CanReconfigureShortcut)
        { error = "请等待锁定、松键保护或其他设置操作结束。"; return false; }
        error = null; return true;
    }

    public ShortcutApplyResult TryApply(ShortcutConfiguration configuration)
    {
        if (_disposed || !_lock.CanReconfigureShortcut || !_flip.CanReconfigureShortcut)
            return new(false, "锁定、松键保护或屏幕方向切换期间不能修改快捷键。");
        // Previously saved scene digit bindings remain valid while new drafts reserve them.
        try { configuration.Validate(reserveRecentDigits: false); }
        catch (Exception exception) { return new(false, exception.Message); }
        var previous = _current;
        if (_registrationsHealthy && (!_flip.IsEnabled || _flip.HotkeyError is null) && (!_lock.IsEnabled || _lock.HotkeyError is null) &&
            _timerHealthy && _dateHealthy && _systemStatusHealthy && _audioSpectrumHealthy && _aiUsageHealthy && SameGlobals(previous, configuration))
        { _current = configuration; return new(true); }
        using var scope = IsUpdating ? null : BeginUpdate();
        // Release the changed set together, so exchanging owned combinations is supported.
        string? error;
        try
        {
            Release();
            if (Register(configuration, out error)) { _current = configuration; _registrationsHealthy = true; return new(true); }
        }
        catch (Exception exception) { error = "快捷键接入失败：" + exception.Message; }
        bool restored; string? rollbackError;
        try { Release(); restored = Register(previous, out rollbackError); }
        catch (Exception exception) { restored = false; rollbackError = exception.Message; }
        _registrationsHealthy = restored;
        return new(false, error + (restored ? " 原快捷键已恢复。" : " 原快捷键恢复失败：" + rollbackError), restored);
    }

    private static bool SameGlobals(ShortcutConfiguration first, ShortcutConfiguration second) =>
        ShortcutConfiguration.Same(first.Launcher, second.Launcher) && ShortcutConfiguration.Same(first.ScreenFlip, second.ScreenFlip) &&
        ShortcutConfiguration.Same(first.ScreenLock, second.ScreenLock) && first.ScreenFlipHotkeyEnabled == second.ScreenFlipHotkeyEnabled &&
        first.ScreenLockHotkeyEnabled == second.ScreenLockHotkeyEnabled && SameOptional(first.TimerWidget, second.TimerWidget) &&
        SameOptional(first.DateWidget, second.DateWidget) && SameOptional(first.SystemStatusWidget, second.SystemStatusWidget) &&
        SameOptional(first.AudioSpectrumWidget, second.AudioSpectrumWidget) && SameOptional(first.AiUsageWidget, second.AiUsageWidget);
    private static bool SameOptional(HotkeyGesture? first, HotkeyGesture? second) =>
        first is null ? second is null : second is not null && ShortcutConfiguration.Same(first, second);

    private void Release()
    {
        _registrationsHealthy = false; _launcher.Dispose(); _flip.ReleaseHotkey(); _lock.ReleaseHotkey();
        _timerWidget?.Dispose(); _dateWidget?.Dispose(); _systemStatusWidget?.Dispose(); _audioSpectrumWidget?.Dispose(); _aiUsageWidget?.Dispose();
        _timerHealthy = _dateHealthy = _systemStatusHealthy = _audioSpectrumHealthy = _aiUsageHealthy = false;
    }
    private bool Register(ShortcutConfiguration configuration, out string? error) =>
        _launcher.TryRegister(_handle, configuration.Launcher, out error) &&
        _flip.TryRegisterGesture(configuration.ScreenFlip, out error, configuration.ScreenFlipHotkeyEnabled) &&
        _lock.TryRegisterGesture(configuration.ScreenLock, out error, configuration.ScreenLockHotkeyEnabled) &&
        RegisterWidgets(configuration, out error);

    private bool RegisterWidgets(ShortcutConfiguration configuration, out string? error)
    {
        _timerHealthy = TryRegisterWidget(_timerWidget, configuration.TimerWidget, _timerEnabled, out var timerError);
        _timerError = timerError is null ? null : "时长倒计时：" + timerError;
        _dateHealthy = TryRegisterWidget(_dateWidget, configuration.DateWidget, _dateEnabled, out var dateError);
        _dateError = dateError is null ? null : "日期倒计时：" + dateError;
        _systemStatusHealthy = TryRegisterWidget(_systemStatusWidget, configuration.SystemStatusWidget, _systemStatusEnabled, out var systemStatusError);
        _systemStatusError = systemStatusError is null ? null : "系统状态：" + systemStatusError;
        _audioSpectrumHealthy = TryRegisterWidget(_audioSpectrumWidget, configuration.AudioSpectrumWidget, _audioSpectrumEnabled, out var audioSpectrumError);
        _audioSpectrumError = audioSpectrumError is null ? null : "音频频谱：" + audioSpectrumError;
        _aiUsageHealthy = TryRegisterWidget(_aiUsageWidget, configuration.AiUsageWidget, _aiUsageEnabled, out var aiUsageError);
        _aiUsageError = aiUsageError is null ? null : "AI 额度：" + aiUsageError;
        error = WidgetHotkeyError;
        return _timerHealthy && _dateHealthy && _systemStatusHealthy && _audioSpectrumHealthy && _aiUsageHealthy;
    }
    private bool TryRegisterWidget(IGlobalHotkey? hotkey, HotkeyGesture? gesture, bool enabled, out string? error)
    {
        if (!enabled || gesture is null) { hotkey?.Dispose(); error = null; return true; }
        if (hotkey is null) { error = "快捷键接入尚未就绪。"; return false; }
        return hotkey.TryRegister(_handle, gesture, out error);
    }

    private bool CanDispatchWidget(bool enabled, bool healthy, HotkeyGesture? gesture) =>
        !_disposed && !IsUpdating && enabled && healthy && gesture is not null && _lock.CanReconfigureShortcut &&
        _flip.CanReconfigureShortcut && CanHandleWidgetShortcut?.Invoke() != false;
    private void OnTimerPressed(object? sender, EventArgs e)
    { if (CanDispatchWidget(_timerEnabled, _timerHealthy, _current.TimerWidget)) TimerWidgetPressed?.Invoke(); }
    private void OnDatePressed(object? sender, EventArgs e)
    { if (CanDispatchWidget(_dateEnabled, _dateHealthy, _current.DateWidget)) DateWidgetPressed?.Invoke(); }
    private void OnSystemStatusPressed(object? sender, EventArgs e)
    { if (CanDispatchWidget(_systemStatusEnabled, _systemStatusHealthy, _current.SystemStatusWidget)) SystemStatusWidgetPressed?.Invoke(); }
    private void OnAudioSpectrumPressed(object? sender, EventArgs e)
    { if (CanDispatchWidget(_audioSpectrumEnabled, _audioSpectrumHealthy, _current.AudioSpectrumWidget)) AudioSpectrumWidgetPressed?.Invoke(); }
    private void OnAiUsagePressed(object? sender, EventArgs e)
    { if (CanDispatchWidget(_aiUsageEnabled, _aiUsageHealthy, _current.AiUsageWidget)) AiUsageWidgetPressed?.Invoke(); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_timerWidget is not null) { _timerWidget.Pressed -= OnTimerPressed; _timerWidget.Dispose(); }
        if (_dateWidget is not null) { _dateWidget.Pressed -= OnDatePressed; _dateWidget.Dispose(); }
        if (_systemStatusWidget is not null) { _systemStatusWidget.Pressed -= OnSystemStatusPressed; _systemStatusWidget.Dispose(); }
        if (_audioSpectrumWidget is not null) { _audioSpectrumWidget.Pressed -= OnAudioSpectrumPressed; _audioSpectrumWidget.Dispose(); }
        if (_aiUsageWidget is not null) { _aiUsageWidget.Pressed -= OnAiUsagePressed; _aiUsageWidget.Dispose(); }
    }

    private sealed class UpdateScope(GlobalShortcutBindingsController owner) : IDisposable
    {
        private GlobalShortcutBindingsController? _owner = owner;
        public void Dispose()
        {
            if (_owner is not { } current) return;
            _owner = null; current.IsUpdating = false;
            current._flip.IsReconfiguringShortcuts = false; current._lock.IsReconfiguringShortcuts = false;
        }
    }
}
