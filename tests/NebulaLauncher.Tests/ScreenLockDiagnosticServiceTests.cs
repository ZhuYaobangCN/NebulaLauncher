using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;

namespace NebulaLauncher.Tests;

public sealed class ScreenLockDiagnosticServiceTests
{
    [Fact]
    public async Task DiagnosticFailuresCannotBlockLockUnlockOrSystemTakeover()
    {
        var input = new Input(); var overlay = new Overlay();
        using var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier(), new FailingDiagnostics());
        Assert.True(service.Lock().Success); Assert.True(input.Active);
        Assert.True((await service.UnlockAsync()).Success); Assert.False(input.Active); Assert.False(overlay.Visible);
        service.Lock(); service.AbortInputForSystemSession(); service.SuspendForSystemSession();
        Assert.False(input.Active); Assert.False(service.IsLocked); Assert.False(overlay.Visible);
        service.ResumeSystemSession(); Assert.True(service.Lock().Success);
    }

    [Fact]
    public void AbortStopsInputBeforeDiagnosticAndUiWork()
    {
        var input = new Input(); var overlay = new Overlay(); var diagnostics = new RecordingDiagnostics();
        using var service = new ScreenLockService(input, overlay, new ShortcutUnlockVerifier(), diagnostics);
        service.Lock();
        bool? releasedBeforeRecord = null, visibleBeforeUiCleanup = null;
        diagnostics.Check = name => { if (name == "session_input_aborted") { releasedBeforeRecord = !input.Active; visibleBeforeUiCleanup = overlay.Visible; } };
        service.AbortInputForSystemSession(); service.SuspendForSystemSession();
        Assert.True(releasedBeforeRecord); Assert.True(visibleBeforeUiCleanup);
        Assert.Contains("session_input_aborted", diagnostics.Events); Assert.Contains("session_lock_ended", diagnostics.Events);
        Assert.False(overlay.Visible);
    }

    [Fact]
    public async Task DiagnosticLifecycleDoesNotRecordCredentialContents()
    {
        var diagnostics = new RecordingDiagnostics();
        using var service = new ScreenLockService(new Input(), new Overlay(), new ShortcutUnlockVerifier(), diagnostics);
        service.Lock(); await service.UnlockAsync(new("private fixture credential"));
        Assert.Contains("lock_enabled", diagnostics.Events); Assert.Contains("unlock_requested", diagnostics.Events);
        Assert.DoesNotContain(diagnostics.Events, e => e.Contains("private", StringComparison.Ordinal));
    }

    private sealed class Input : IScreenInputGuard
    {
        public bool Active;
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void Engage() => Active = true;
        public void Release() => Active = false;
        public void Abort() => Active = false;
        public void Dispose() => Active = false;
    }
    private sealed class Overlay : IScreenLockPresentation
    {
        public bool Visible;
        public event Action<string>? Faulted { add { } remove { } }
        public void Show() => Visible = true;
        public void Hide() => Visible = false;
        public void NotifyActivity() { }
        public void Dispose() => Visible = false;
    }
    private sealed class FailingDiagnostics : IScreenLockDiagnostics
    {
        public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
            ScreenLockDiagnosticOrigin? origin = null)
            => throw new IOException("fixture log unavailable");
    }
    private sealed class RecordingDiagnostics : IScreenLockDiagnostics
    {
        public List<string> Events = [];
        public Action<string>? Check;
        public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
            ScreenLockDiagnosticOrigin? origin = null)
        { Check?.Invoke(eventName); Events.Add(eventName + (reason is null ? "" : ":" + reason)); }
    }
}
