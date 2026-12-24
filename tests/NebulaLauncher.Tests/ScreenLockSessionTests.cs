using System.Windows.Threading;
using NebulaLauncher.App.Features;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Tests;

public sealed class ScreenLockSessionTests
{
    [Fact]
    public void NativeSessionAbortReleasesInputBeforeAnyPresentationWork()
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        Assert.True(service.Lock().Success);
        var generation = service.Generation;
        service.AbortInputForSystemSession();
        Assert.False(input.Active); Assert.False(input.IsReleasing); Assert.Equal(1, input.Aborts);
        Assert.True(presentation.Visible); Assert.True(service.IsLocked); Assert.Equal(generation, service.Generation);
        service.SuspendForSystemSession();
        Assert.False(presentation.Visible); Assert.False(service.IsLocked); Assert.True(service.IsSessionSuspended);
        Assert.True(service.Generation > generation); Assert.Equal(0, input.Releases);
    }

    [Fact]
    public void SessionSuspendBlocksLockingAndResumeNeverAutomaticallyEngagesInput()
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        service.SuspendForSystemSession();
        Assert.False(service.Lock().Success); Assert.False(input.Active); Assert.Equal(0, input.Starts);
        service.ResumeSystemSession(); service.ResumeSystemSession();
        Assert.False(service.IsSessionSuspended); Assert.False(service.IsLocked); Assert.Equal(0, input.Starts);
        Assert.False(presentation.Visible);
        Assert.True(service.Lock().Success); Assert.Equal(1, input.Starts);
    }

    [Fact]
    public async Task SessionSuspendDiscardsUnlockKeyDrainWithoutWaitingForOldReleases()
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        service.Lock(); input.Key(0xA2, true); input.Key(0xA0, true); input.Key(0x4C, true);
        Assert.True((await service.UnlockAsync()).Success); Assert.True(input.IsReleasing);
        Assert.True(input.Key(0x4C, true)); // Ordinary unlock still drains the held chord.
        service.SuspendForSystemSession();
        Assert.False(service.IsReleasingInput); Assert.False(input.Key(0x4C, true));
        Assert.False(input.Key(0xA2, false)); Assert.False(input.Key(0xA0, false));
        Assert.False(input.Key(0x41, true)); Assert.True(service.IsSessionSuspended);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SessionSuspendCancelsOldVerificationAndItsLateDecisionCannotChangeANewLock(bool approved)
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var verifier = new DelayedVerifier();
        using var service = new ScreenLockService(input, presentation, verifier);
        service.Lock(); var oldGeneration = service.Generation; var oldUnlock = service.UnlockAsync(new("fixture credential"));
        Assert.True(service.IsUnlocking); service.AbortInputForSystemSession(); service.SuspendForSystemSession();
        Assert.True(verifier.Token.IsCancellationRequested); Assert.False(service.IsUnlocking);
        Assert.True(service.Generation > oldGeneration); Assert.False(input.Active);
        service.ResumeSystemSession(); service.Lock(); var newGeneration = service.Generation;
        verifier.Completion.SetResult(new(approved)); var oldResult = await oldUnlock;
        Assert.False(oldResult.Success); Assert.True(service.IsLocked); Assert.True(input.Active); Assert.True(presentation.Visible);
        Assert.Equal(newGeneration, service.Generation); Assert.False(service.IsUnlocking);
    }

    [Fact]
    public void ActivityFromTheInterruptedLockDoesNotWarnAfterResumeOrInANewLock()
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        service.Lock(); var oldGeneration = service.Generation;
        service.SuspendForSystemSession(); service.NotifyActivity(oldGeneration); service.ResumeSystemSession();
        service.NotifyActivity(oldGeneration); Assert.Equal(0, presentation.Warnings);
        service.Lock(); service.NotifyActivity(oldGeneration); Assert.Equal(0, presentation.Warnings);
        service.NotifyActivity(service.Generation); Assert.Equal(1, presentation.Warnings);
    }

    [Fact]
    public void RepeatedSessionInterruptionsDoNotReopenPresentationOrEngageInput()
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        service.Lock(); service.SuspendForSystemSession(); service.SuspendForSystemSession();
        Assert.True(service.IsSessionSuspended); Assert.False(input.Active); Assert.False(input.IsReleasing);
        Assert.Equal(1, input.Starts); Assert.Equal(1, presentation.Shows);
        service.ResumeSystemSession(); Assert.Equal(1, input.Starts); Assert.False(service.IsLocked);
    }

    [Fact]
    public void DefaultAbortKeepsLegacyInputFixturesCompatible()
    {
        IScreenInputGuard input = new LegacyInputFixture(); input.Engage(); input.Abort();
        Assert.False(((LegacyInputFixture)input).Active); Assert.Equal(1, ((LegacyInputFixture)input).Releases);
    }

    [Fact]
    public Task FeatureBlocksLockingWhenConstructedInsideAnUnavailableSession() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var monitor = new SessionFixture(new(false, 1, "fixture locked session", true));
        using var feature = new ScreenLockFeature(new HotkeyFixture(), new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), monitor);
        Pump(); Assert.True(feature.IsSessionUnavailable); Assert.True(feature.IsBlocking);
        Assert.False(feature.ToggleAsync().GetAwaiter().GetResult().Success);
        Assert.Equal(0, input.Starts); Assert.False(input.Active); Assert.False(presentation.Visible);
        monitor.Emit(new(true, 2, "fixture unlocked session")); Pump();
        Assert.False(feature.IsSessionUnavailable); Assert.False(feature.IsLocked); Assert.Equal(0, input.Starts);
    });

    [Fact]
    public Task IndependentSessionNotificationAbortsInputBeforeTheUiDispatcherRuns() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var monitor = new SessionFixture();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        using var feature = new ScreenLockFeature(new HotkeyFixture(), service, monitor);
        Assert.True(feature.ToggleAsync().GetAwaiter().GetResult().Success);
        Task.Run(() => monitor.Emit(new(false, 1, "fixture system lock", true))).GetAwaiter().GetResult();
        Assert.False(input.Active); Assert.True(input.Aborts > 0); Assert.True(presentation.Visible); Assert.True(service.IsLocked);
        Pump(); Assert.True(service.IsSessionSuspended); Assert.False(service.IsLocked); Assert.False(presentation.Visible);
        monitor.Emit(new(true, 2, "fixture return")); Pump();
        Assert.False(feature.IsSessionUnavailable); Assert.False(feature.IsLocked); Assert.Equal(1, input.Starts);
    });

    [Fact]
    public Task AQuickSystemLockAndUnlockStillTerminatesTheOldTemporaryLock() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var monitor = new SessionFixture();
        using var feature = new ScreenLockFeature(new HotkeyFixture(), new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), monitor);
        feature.ToggleAsync().GetAwaiter().GetResult();
        Task.Run(() => { monitor.Emit(new(false, 1, "fixture lock", true)); monitor.Emit(new(true, 2, "fixture unlock")); }).GetAwaiter().GetResult();
        Assert.False(input.Active); Pump();
        Assert.False(feature.IsLocked); Assert.False(feature.IsSessionUnavailable); Assert.False(presentation.Visible); Assert.Equal(1, input.Starts);
    });

    [Fact]
    public Task StaleSessionNotificationCannotAbortANewExplicitTemporaryLock() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var monitor = new SessionFixture();
        using var feature = new ScreenLockFeature(new HotkeyFixture(), new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), monitor);
        feature.ToggleAsync().GetAwaiter().GetResult();
        monitor.Emit(new(false, 1, "fixture lock", true)); Pump();
        monitor.Emit(new(true, 2, "fixture return")); Pump();
        Assert.True(feature.ToggleAsync().GetAwaiter().GetResult().Success); var aborts = input.Aborts;
        monitor.Emit(new(false, 1, "stale queued notification"), updateState: false); Pump();
        Assert.True(input.Active); Assert.True(feature.IsLocked); Assert.True(presentation.Visible); Assert.Equal(aborts, input.Aborts);
    });

    [Fact]
    public Task UnavailableMonitoringDisablesSoftLockWithoutBlockingTheOrdinaryLauncher() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture();
        var monitor = new SessionFixture(new(false, 1, "fixture registration failure"));
        using var feature = new ScreenLockFeature(new HotkeyFixture(), new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), monitor);
        Pump(); Assert.True(feature.IsSessionUnavailable); Assert.False(feature.IsBlocking);
        Assert.False(feature.ToggleAsync().GetAwaiter().GetResult().Success);
        Assert.False(input.Active); Assert.Equal(0, input.Starts);
        monitor.Emit(new(true, 2, "fixture monitoring restored")); Pump();
        Assert.False(feature.IsSessionUnavailable); Assert.False(feature.IsBlocking); Assert.Equal(0, input.Starts);
    });

    [Fact]
    public Task DisposedFeatureIgnoresAnAlreadyCapturedSessionCallback() => OnSta(() =>
    {
        var input = new InputFixture(); var presentation = new PresentationFixture(); var monitor = new SessionFixture();
        var feature = new ScreenLockFeature(new HotkeyFixture(), new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), monitor);
        feature.ToggleAsync().GetAwaiter().GetResult(); var callback = monitor.CaptureListeners();
        feature.Dispose(); var aborts = input.Aborts;
        callback?.Invoke(new(false, 1, "late notification")); Pump();
        Assert.Equal(aborts, input.Aborts); Assert.False(input.Active); Assert.False(presentation.Visible); Assert.True(monitor.Disposed);
    });

    private static Task OnSta(Action check)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { check(); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private sealed class HotkeyFixture : IGlobalHotkey
    {
        public event EventHandler? Pressed { add { } remove { } }
        public bool TryRegister(nint window, HotkeyGesture gesture, out string? error) { error = null; return true; }
        public void Dispose() { }
    }
    private sealed class SessionFixture(SystemSessionState? initial = null) : ISystemSessionMonitor, IDisposable
    {
        private SystemSessionState _state = initial ?? new(true, 0, "fixture interactive session");
        public SystemSessionState State => Volatile.Read(ref _state);
        public event Action<SystemSessionState>? Changed;
        public bool Disposed;
        public void Emit(SystemSessionState state, bool updateState = true) { if (updateState) Volatile.Write(ref _state, state); Changed?.Invoke(state); }
        public Action<SystemSessionState>? CaptureListeners() => Changed;
        public void Dispose() => Disposed = true;
    }
    private sealed class DelayedVerifier : IUnlockVerifier
    {
        public CancellationToken Token;
        public TaskCompletionSource<UnlockDecision> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<UnlockDecision> VerifyAsync(UnlockAttempt attempt, CancellationToken cancellationToken = default)
        { Token = cancellationToken; return Completion.Task; }
    }
    private sealed class InputFixture : IScreenInputGuard
    {
        private ScreenLockInputFilter? _filter;
        public bool Active;
        public bool IsReleasing { get; private set; }
        public int Starts, Releases, Aborts;
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void Engage() { Active = true; IsReleasing = false; Starts++; _filter = new(); }
        public void Release() { Active = false; Releases++; IsReleasing = _filter?.HasBlockedKeys == true; }
        public void Abort() { Active = false; IsReleasing = false; _filter = null; Aborts++; }
        public bool Key(uint key, bool down) => Active ? _filter!.Keyboard(key, down).Suppress : IsReleasing && _filter!.SuppressDuringRelease(key, down);
        public void Dispose() { Active = false; IsReleasing = false; _filter = null; }
    }
    private sealed class LegacyInputFixture : IScreenInputGuard
    {
        public bool Active; public int Releases;
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void Engage() => Active = true;
        public void Release() { Active = false; Releases++; }
        public void Dispose() => Active = false;
    }
    private sealed class PresentationFixture : IScreenLockPresentation
    {
        public bool Visible; public int Shows, Warnings;
        public event Action<string>? Faulted { add { } remove { } }
        public void Show() { Visible = true; Shows++; }
        public void Hide() => Visible = false;
        public void NotifyActivity() => Warnings++;
        public void Dispose() => Visible = false;
    }
}
