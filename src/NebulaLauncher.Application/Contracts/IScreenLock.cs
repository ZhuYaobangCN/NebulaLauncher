using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface IScreenInputGuard : IDisposable
{
    event Action? UnlockRequested;
    event Action? ActivityDetected;
    event Action<string>? Faulted;
    void Engage();
    void Release();
    // System takeover cannot wait for key-up events on a desktop that is no longer receiving input.
    void Abort() => Release();
    void KeepAlive() { }
    bool IsReleasing => false;
    void ConfigureUnlockGesture(HotkeyGesture gesture) { }
}

public interface IScreenLockPresentation : IDisposable
{
    event Action<string>? Faulted;
    void Show();
    void NotifyActivity();
    void Hide();
    void ConfigureUnlockGesture(HotkeyGesture gesture) { }
}

// A future verifier can require credentials without changing the lock lifecycle.
public interface IUnlockVerifier
{
    Task<UnlockDecision> VerifyAsync(UnlockAttempt attempt, CancellationToken cancellationToken = default);
}

public sealed class ShortcutUnlockVerifier : IUnlockVerifier
{
    public Task<UnlockDecision> VerifyAsync(UnlockAttempt attempt, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UnlockDecision(true));
}
