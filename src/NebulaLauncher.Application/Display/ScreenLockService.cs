using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Display;

public sealed class ScreenLockService : IDisposable
{
    private readonly IScreenInputGuard _input;
    private readonly IScreenLockPresentation _presentation;
    private readonly IUnlockVerifier _verifier;
    private readonly IScreenLockDiagnostics? _diagnostics;
    private CancellationTokenSource? _verification;
    private bool _disposed;
    private HotkeyGesture _unlockGesture = HotkeyGesture.ScreenLock;
    private string? _shortcutConfigurationError;
    public bool IsLocked { get; private set; }
    public bool IsUnlocking => _verification is not null;
    public bool IsReleasingInput => _input.IsReleasing;
    public bool IsSessionSuspended { get; private set; }
    public long Generation { get; private set; }
    public event Action<long>? UnlockRequested;
    public event Action<long>? ActivityDetected;
    public event Action<string>? Faulted;

    public bool TryConfigureShortcut(HotkeyGesture gesture, out string? error)
    {
        if (_disposed || IsLocked || IsUnlocking || IsReleasingInput)
        { error = "锁定或松键保护期间不能修改快捷键。"; return false; }
        try { ShortcutConfiguration.ValidateGlobalGesture(gesture); }
        catch (Exception exception) { error = exception.Message; return false; }
        try
        {
            _input.ConfigureUnlockGesture(gesture);
            _presentation.ConfigureUnlockGesture(gesture);
            _unlockGesture = gesture;
            _shortcutConfigurationError = null;
            error = null; return true;
        }
        catch (Exception exception)
        {
            // A partial guard/presentation update must never enable a lock whose actual
            // unlock chord differs from the registered shortcut or the displayed hint.
            string? rollbackError = null;
            try { _input.ConfigureUnlockGesture(_unlockGesture); }
            catch (Exception restoreException) { rollbackError = restoreException.Message; }
            try { _presentation.ConfigureUnlockGesture(_unlockGesture); }
            catch (Exception restoreException) { rollbackError ??= restoreException.Message; }
            _shortcutConfigurationError = rollbackError;
            error = "无法更新解锁快捷键：" + exception.Message +
                (rollbackError is null ? " 原解锁组合已恢复。" : " 原解锁组合恢复失败，临时锁定已停用：" + rollbackError);
            return false;
        }
    }

    public ScreenLockService(IScreenInputGuard input, IScreenLockPresentation presentation, IUnlockVerifier verifier,
        IScreenLockDiagnostics? diagnostics = null)
    {
        _input = input; _presentation = presentation; _verifier = verifier; _diagnostics = diagnostics;
        _input.UnlockRequested += OnUnlockRequested;
        _input.ActivityDetected += OnActivityDetected;
        _input.Faulted += OnFaulted; _presentation.Faulted += OnFaulted;
    }

    public ScreenLockResult Lock()
    {
        if (_disposed) return new(false, false, "屏幕锁定模块已关闭。");
        if (_shortcutConfigurationError is not null) return new(false, false, "解锁快捷键尚未恢复，临时锁定已停用。" + _shortcutConfigurationError);
        if (IsSessionSuspended) return new(false, false, "Windows 会话不可用，不能启用临时锁定。");
        if (IsLocked) return new(true, true, "屏幕已经锁定。");
        if (IsReleasingInput) return new(false, false, "请先松开锁定快捷键，再次按下可重新锁定。");
        Generation++;
        _diagnostics.RecordSafely("lock_requested", generation: Generation);
        try
        {
            _input.Engage();
            _presentation.Show();
            IsLocked = true;
            _diagnostics.RecordSafely("lock_enabled", generation: Generation, success: true);
            return new(true, true, $"屏幕已临时锁定；再次按 {_unlockGesture} 解锁。");
        }
        catch (Exception)
        {
            _diagnostics.RecordSafely("lock_failed", generation: Generation, success: false);
            Release();
            return new(false, false, "无法启用屏幕锁定，已恢复输入；请检查显示器或输入保护状态。");
        }
    }

    public async Task<ScreenLockResult> UnlockAsync(UnlockAttempt? attempt = null)
    {
        if (!IsLocked) return new(true, false, "屏幕未锁定。");
        if (IsUnlocking) return new(false, true, "正在验证解锁。");
        using var cancellation = new CancellationTokenSource();
        _verification = cancellation;
        _diagnostics.RecordSafely("unlock_requested", generation: Generation);
        try
        {
            var decision = await _verifier.VerifyAsync(attempt ?? new(), cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_verification, cancellation))
            {
                _diagnostics.RecordSafely("unlock_cancelled", generation: Generation);
                return new(false, IsLocked, "本次解锁验证已取消。");
            }
            if (!decision.Approved) return new(false, true, decision.Message ?? "解锁验证未通过。");
            Release();
            return new(true, false, "屏幕已解锁。");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return new(false, IsLocked, "本次解锁验证已取消。"); }
        catch (Exception) { return new(false, IsLocked, "解锁验证失败，请再次尝试。"); }
        finally { if (ReferenceEquals(_verification, cancellation)) _verification = null; }
    }

    public void Release()
    {
        Generation++; _verification?.Cancel(); _verification = null; IsLocked = false;
        _diagnostics.RecordSafely("release_requested", generation: Generation);
        try { _input.Release(); }
        finally { _presentation.Hide(); _diagnostics.RecordSafely("overlay_hidden", generation: Generation); }
    }

    // This part is safe for the independent session-notification thread: no UI access or credential verification.
    public void AbortInputForSystemSession()
    {
        _input.Abort();
        _diagnostics.RecordSafely("session_input_aborted");
    }

    // Complete the lifecycle on the UI owner after native input interception has already stopped.
    public void SuspendForSystemSession()
    {
        IsSessionSuspended = true;
        Generation++; _verification?.Cancel(); _verification = null; IsLocked = false;
        try { _input.Abort(); }
        finally { _presentation.Hide(); _diagnostics.RecordSafely("session_lock_ended", generation: Generation); }
    }

    public void ResumeSystemSession()
    {
        if (IsSessionSuspended) _diagnostics.RecordSafely("session_available_lock_not_restored", generation: Generation);
        IsSessionSuspended = false;
    }

    private void OnUnlockRequested() => UnlockRequested?.Invoke(Generation);
    private void OnActivityDetected() { if (IsLocked && !_disposed) ActivityDetected?.Invoke(Generation); }
    public void NotifyActivity(long generation)
    {
        if (_disposed || !IsLocked || Generation != generation) return;
        try { _presentation.NotifyActivity(); }
        catch (Exception)
        {
            Release();
            OnFaulted("无法显示锁定警告，已恢复输入。");
        }
    }
    public void KeepAlive() { if (IsLocked) _input.KeepAlive(); }
    private void OnFaulted(string message) => Faulted?.Invoke(message);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _input.UnlockRequested -= OnUnlockRequested;
        _input.ActivityDetected -= OnActivityDetected;
        _input.Faulted -= OnFaulted; _presentation.Faulted -= OnFaulted;
        try { Release(); }
        finally { try { _input.Dispose(); } finally { _presentation.Dispose(); } }
    }
}
