using System.Windows.Threading;
using NebulaLauncher.App.Features;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetShortcutRuntimeChecks
{
    public static void Run()
    {
        CheckTrayOnlyScreenFeatures();
        CheckWidgetEnableAndInputGuards();
        CheckCompleteTransactionRollback();
        CheckStartupConflictRepair();
        CheckMeasuredWidgetLifecycle(DesktopWidgetKind.SystemStatus);
        CheckMeasuredWidgetLifecycle(DesktopWidgetKind.AudioSpectrum);
        CheckMeasuredWidgetLifecycle(DesktopWidgetKind.AiUsage);
        Console.WriteLine("PASS: optional widget hotkeys, tray-only screen actions with a mandatory unlock profile, module enable rollback, complete binding exchanges/conflict repair, recording/lock/drain guards and disposal; all native actions use fixtures.");
    }

    private static readonly HotkeyGesture TimerKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x74);
    private static readonly HotkeyGesture DateKey = TimerKey with { VirtualKey = 0x75 };

    private static void CheckTrayOnlyScreenFeatures()
    {
        var registry = new Registry(); var flipKey = new Hotkey(registry); var lockKey = new Hotkey(registry);
        var display = new Display(); var input = new Input(); var presentation = new Presentation();
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(display), hotkeyEnabled: false);
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), hotkeyEnabled: false);
        Require(registry.Count == 0 && flip.IsEnabled && screenLock.IsEnabled && !flip.IsHotkeyEnabled && !screenLock.IsHotkeyEnabled &&
            flip.HotkeyError is null && screenLock.HotkeyError is null, "Clearing activation keys disabled the feature or left a native registration.");
        flipKey.Press(); lockKey.Press();
        Require(display.Applies == 0 && !input.Active, "A stale activation event executed a shortcut configured as empty.");
        Require(flip.Toggle().Success && display.State.QuarterTurns == 2 && flip.Restore().Success, "Tray-only screen rotation stopped working.");
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().IsLocked && input.Active &&
            input.Gesture == HotkeyGesture.ScreenLock && presentation.Gesture == HotkeyGesture.ScreenLock,
            "Tray-only locking did not retain its required unlock gesture.");
        input.RequestUnlock(); Until(() => !screenLock.IsLocked);
        Require(!input.Active && !presentation.Visible, "The guard unlock path failed after clearing activation.");
        var changed = HotkeyGesture.ScreenLock with { VirtualKey = 0x76 };
        Require(screenLock.TryRegisterGesture(changed, out _, hotkeyEnabled: false) && registry.Count == 0 && input.Gesture == changed,
            "Editing a tray-only unlock profile incorrectly registered its activation key.");
        Require(screenLock.TrySetEnabled(false, out _) && screenLock.TrySetEnabled(true, out _) && registry.Count == 0,
            "Re-enabling a tray-only feature recreated a native activation key.");
    }

    private static void CheckWidgetEnableAndInputGuards()
    {
        var registry = new Registry(); using var launcher = new Hotkey(registry);
        var timer = new Hotkey(registry); var date = new Hotkey(registry); var input = new Input();
        using var flip = new ScreenFlipFeature(new Hotkey(registry), new ScreenFlipService(new Display()));
        using var screenLock = new ScreenLockFeature(new Hotkey(registry), new ScreenLockService(input, new Presentation(), new ShortcutUnlockVerifier()));
        var config = ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, DateWidget = DateKey };
        Require(launcher.TryRegister(1, config.Launcher, out _), "Launcher fixture did not register.");
        using var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, config, timerWidget: timer, dateWidget: date);
        var timerPresses = 0; var datePresses = 0;
        controller.TimerWidgetPressed += () => timerPresses++; controller.DateWidgetPressed += () => datePresses++;
        Require(registry.Count == 5 && controller.WidgetHotkeyError is null, "Optional widget bindings were not initialized.");
        timer.Press(); date.Press(); Require(timerPresses == 1 && datePresses == 1, "Widget native events did not dispatch.");
        controller.CanHandleWidgetShortcut = () => false;
        timer.Press(); date.Press(); Require(timerPresses == 1 && datePresses == 1, "Widget callbacks escaped the recording/shutdown guard.");
        controller.CanHandleWidgetShortcut = () => true;
        Require(!controller.TrySetWidgetEnabled(DesktopWidgetKind.Timer, false, out _), "A widget switch escaped the update scope.");
        using (controller.BeginUpdate())
        {
            timer.Press(); date.Press();
            Require(timerPresses == 1 && datePresses == 1, "Widget actions ran during a settings transaction.");
            Require(controller.TrySetWidgetEnabled(DesktopWidgetKind.Timer, false, out _) && registry.Count == 4, "Disabling a widget retained its shortcut.");
            Require(controller.TrySetWidgetEnabled(DesktopWidgetKind.Timer, true, out _) && registry.Count == 5,
                "Persistence rollback could not restore a module shortcut.");
        }
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().IsLocked, "Fixture lock did not engage.");
        timer.Press(); date.Press(); Require(timerPresses == 1 && datePresses == 1, "Widget actions ran while locked.");
        screenLock.ToggleAsync().GetAwaiter().GetResult(); input.Releasing = true;
        timer.Press(); Require(timerPresses == 1, "Widget action escaped unlock-key draining."); input.Releasing = false;
        timer.Press(); Require(timerPresses == 2, "Widget shortcut did not recover after draining.");
        controller.Dispose(); timer.Press(); date.Press();
        Require(registry.Count == 3 && timerPresses == 2 && datePresses == 1, "Widget shortcut disposal retained registrations or event subscriptions.");
    }

    private static void CheckCompleteTransactionRollback()
    {
        var registry = new Registry(); using var launcher = new Hotkey(registry);
        var timer = new Hotkey(registry); var date = new Hotkey(registry); var input = new Input();
        using var flip = new ScreenFlipFeature(new Hotkey(registry), new ScreenFlipService(new Display()));
        using var screenLock = new ScreenLockFeature(new Hotkey(registry), new ScreenLockService(input, new Presentation(), new ShortcutUnlockVerifier()));
        var original = ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, DateWidget = DateKey };
        Require(launcher.TryRegister(1, original.Launcher, out _), "Launcher fixture did not register.");
        using var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, original, timerWidget: timer, dateWidget: date);
        var exchanged = original with { ScreenFlip = TimerKey, TimerWidget = original.ScreenFlip, ScreenLockHotkeyEnabled = false };
        using (controller.BeginUpdate()) Require(controller.TryApply(exchanged).Success, "Owned widget/rotation combinations could not exchange.");
        Require(registry.Count == 4 && flip.Gesture == TimerKey && timer.Gesture == original.ScreenFlip && !screenLock.IsHotkeyEnabled &&
            input.Gesture == original.ScreenLock, "Exchange failed to preserve optional activation and mandatory unlock state.");
        using var blocker = new Hotkey(registry);
        var occupied = TimerKey with { VirtualKey = 0x77 };
        Require(blocker.TryRegister(1, occupied, out _), "Conflict fixture did not register.");
        using (controller.BeginUpdate())
        {
            var failure = controller.TryApply(exchanged with { DateWidget = occupied });
            Require(!failure.Success && failure.RollbackSucceeded && timer.Gesture == exchanged.TimerWidget && date.Gesture == DateKey &&
                !screenLock.IsHotkeyEnabled && input.Gesture == exchanged.ScreenLock, "Conflict did not restore every optional binding and unlock profile.");
            var persisted = ShortcutSettingsPolicy.ApplyAsync(exchanged,
                exchanged with { TimerWidget = null, DateWidget = null, ScreenLockHotkeyEnabled = true }, controller.TryApply,
                _ => throw new IOException("fixture save failure")).GetAwaiter().GetResult();
            Require(!persisted.Success && persisted.RollbackSucceeded && timer.Gesture == exchanged.TimerWidget && date.Gesture == DateKey &&
                !screenLock.IsHotkeyEnabled, "Persistence failure did not restore cleared widget keys and activation flags.");
        }
        launcher.Reject = exchanged.Launcher;
        using (controller.BeginUpdate())
        {
            var unavailable = controller.TryApply(exchanged with
            { Launcher = TimerKey with { VirtualKey = 0x78 }, ScreenLock = original.ScreenLock with { VirtualKey = 0x79 }, DateWidget = occupied });
            Require(!unavailable.Success && !unavailable.RollbackSucceeded && screenLock.HotkeyError is not null &&
                !screenLock.ToggleAsync().GetAwaiter().GetResult().Success && !input.Active,
                "A failed rollback enabled tray locking with an unconfirmed unlock profile.");
        }
        Require(!screenLock.ToggleAsync().GetAwaiter().GetResult().Success && !input.Active,
            "Ending the update scope enabled a lock with an unconfirmed unlock profile.");
        launcher.Reject = null;
        using (controller.BeginUpdate()) Require(controller.TryApply(exchanged).Success, "Unchanged settings could not repair failed registrations.");
        Require(input.Gesture == exchanged.ScreenLock && screenLock.HotkeyError is null && controller.WidgetHotkeyError is null,
            "Repair retained a stale unlock profile or optional binding error.");
    }

    private static void CheckStartupConflictRepair()
    {
        var registry = new Registry(); using var launcher = new Hotkey(registry); using var blocker = new Hotkey(registry);
        var timer = new Hotkey(registry); var date = new Hotkey(registry);
        using var flip = new ScreenFlipFeature(new Hotkey(registry), new ScreenFlipService(new Display()));
        using var screenLock = new ScreenLockFeature(new Hotkey(registry), new ScreenLockService(new Input(), new Presentation(), new ShortcutUnlockVerifier()));
        var config = ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, DateWidget = DateKey };
        Require(launcher.TryRegister(1, config.Launcher, out _) && blocker.TryRegister(1, TimerKey, out _), "Startup fixture registration failed.");
        using var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, config, timerWidget: timer, dateWidget: date);
        Require(controller.WidgetHotkeyError is not null && timer.Gesture is null && date.Gesture == DateKey, "Startup conflict hid its failure or discarded a working sibling key.");
        blocker.Dispose();
        using (controller.BeginUpdate()) Require(controller.TryApply(config).Success, "The same saved configuration could not repair a startup conflict.");
        Require(timer.Gesture == TimerKey && controller.WidgetHotkeyError is null, "Startup conflict repair did not restore the requested key.");
    }

    private static void CheckMeasuredWidgetLifecycle(DesktopWidgetKind kind)
    {
        var spectrum = kind == DesktopWidgetKind.AudioSpectrum;
        var aiUsage = kind == DesktopWidgetKind.AiUsage;
        var registry = new Registry(); using var launcher = new Hotkey(registry); using var blocker = new Hotkey(registry);
        var timer = new Hotkey(registry); var status = new Hotkey(registry); var input = new Input();
        using var flip = new ScreenFlipFeature(new Hotkey(registry), new ScreenFlipService(new Display()));
        using var screenLock = new ScreenLockFeature(new Hotkey(registry), new ScreenLockService(input, new Presentation(), new ShortcutUnlockVerifier()));
        var key = TimerKey with { VirtualKey = 0x76 };
        var config = ShortcutConfiguration.Defaults with { TimerWidget = TimerKey,
            SystemStatusWidget = !spectrum && !aiUsage ? key : null,
            AudioSpectrumWidget = spectrum ? key : null,
            AiUsageWidget = aiUsage ? key : null };
        Require(launcher.TryRegister(1, config.Launcher, out _) && blocker.TryRegister(1, key, out _), "Measured widget fixture registration failed.");
        using var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, config,
            timerWidget: timer, systemStatusWidget: !spectrum && !aiUsage ? status : null, systemStatusEnabled: false,
            audioSpectrumWidget: spectrum ? status : null, audioSpectrumEnabled: false,
            aiUsageWidget: aiUsage ? status : null, aiUsageEnabled: false);
        var presses = 0;
        if (spectrum) controller.AudioSpectrumWidgetPressed += () => presses++;
        else if (aiUsage) controller.AiUsageWidgetPressed += () => presses++;
        else controller.SystemStatusWidgetPressed += () => presses++;
        status.Press(); Require(presses == 0 && status.Gesture is null && controller.WidgetHotkeyError is null,
            "Disabled measured widget claimed its assigned key or dispatched a stale event.");
        using (controller.BeginUpdate())
        {
            Require(!controller.TrySetWidgetEnabled(kind, true, out _) && status.Gesture is null,
                "A conflicting measured widget enable reported success.");
            blocker.Dispose();
            Require(controller.TrySetWidgetEnabled(kind, true, out _) && status.Gesture == key,
                "Measured widget could not register after the conflict was removed.");
            status.Press(); Require(presses == 0, "Measured widget dispatched during a settings transaction.");
        }
        status.Press(); Require(presses == 1, "Measured widget did not dispatch its independent reveal event.");
        controller.CanHandleWidgetShortcut = () => false; status.Press(); Require(presses == 1, "Measured widget escaped the recording guard.");
        controller.CanHandleWidgetShortcut = () => true;
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().IsLocked, "Status fixture lock did not engage.");
        status.Press(); Require(presses == 1, "Measured widget opened while input was locked.");
        screenLock.ToggleAsync().GetAwaiter().GetResult(); input.Releasing = true;
        status.Press(); Require(presses == 1, "Measured widget escaped unlock-key draining."); input.Releasing = false;
        var exchanged = spectrum ? config with { TimerWidget = key, AudioSpectrumWidget = TimerKey }
            : aiUsage ? config with { TimerWidget = key, AiUsageWidget = TimerKey }
            : config with { TimerWidget = key, SystemStatusWidget = TimerKey };
        var cleared = spectrum ? exchanged with { AudioSpectrumWidget = null }
            : aiUsage ? exchanged with { AiUsageWidget = null }
            : exchanged with { SystemStatusWidget = null };
        using (controller.BeginUpdate())
        {
            Require(controller.TryApply(exchanged).Success && timer.Gesture == key && status.Gesture == TimerKey,
                "Owned timer and measured widget shortcuts could not be exchanged.");
            var failed = ShortcutSettingsPolicy.ApplyAsync(exchanged, cleared,
                controller.TryApply, _ => throw new IOException("fixture save failure")).GetAwaiter().GetResult();
            Require(!failed.Success && failed.RollbackSucceeded && status.Gesture == TimerKey && timer.Gesture == key,
                "Measured widget save failure failed to restore its registration and sibling key.");
            Require(controller.TrySetWidgetEnabled(kind, false, out _) && status.Gesture is null,
                "Disabled measured widget retained its native registration.");
        }
        status.Press(); Require(presses == 1, "A disabled measured widget received a queued native event.");
        using (controller.BeginUpdate())
        {
            Require(controller.TrySetWidgetEnabled(kind, true, out _), "Status re-enable failed.");
            Require(controller.TryApply(cleared).Success && status.Gesture is null,
                "Clearing the status shortcut did not release the native key.");
        }
        status.Press(); Require(presses == 1, "A cleared status key still dispatched.");
        using (controller.BeginUpdate()) Require(controller.TryApply(exchanged).Success, "Status shortcut could not be restored.");
        controller.Dispose(); status.Press();
        Require(status.Gesture is null && timer.Gesture is null && presses == 1,
            "Measured widget disposal leaked a native registration or event subscription.");
    }

    private static void Until(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < timeout)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Require(condition(), "Fixture asynchronous unlock timed out.");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class Registry
    {
        private readonly Dictionary<(HotkeyModifiers, uint), Hotkey> _owners = [];
        public int Count => _owners.Count;
        public bool Register(Hotkey owner, HotkeyGesture gesture)
        {
            var key = (gesture.Modifiers, gesture.VirtualKey);
            if (_owners.TryGetValue(key, out var current) && !ReferenceEquals(current, owner)) return false;
            Release(owner); _owners[key] = owner; return true;
        }
        public void Release(Hotkey owner)
        { foreach (var pair in _owners.Where(pair => ReferenceEquals(pair.Value, owner)).ToArray()) _owners.Remove(pair.Key); }
    }
    private sealed class Hotkey(Registry registry) : IGlobalHotkey
    {
        public HotkeyGesture? Gesture { get; private set; }
        public HotkeyGesture? Reject { get; set; }
        public event EventHandler? Pressed;
        public void Press() => Pressed?.Invoke(this, EventArgs.Empty);
        public bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error)
        {
            if (Reject is not null && ShortcutConfiguration.Same(Reject, gesture) || !registry.Register(this, gesture))
            { error = "fixture occupied combination"; return false; }
            Gesture = gesture; error = null; return true;
        }
        public void Dispose() { registry.Release(this); Gesture = null; }
    }
    private sealed class Display : IDisplayOrientationController
    {
        public DisplayOrientation State = new("fixture", "fixture", 0);
        public int Applies;
        public DisplayOrientation GetAtPointer() => State;
        public DisplayOrientation Read(string deviceName) => State;
        public void Apply(DisplayOrientation expected, uint quarterTurns) { State = expected with { QuarterTurns = quarterTurns }; Applies++; }
    }
    private sealed class Input : IScreenInputGuard
    {
        public bool Active, Releasing;
        public HotkeyGesture? Gesture;
        public bool IsReleasing => Releasing;
        public event Action? UnlockRequested;
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void RequestUnlock() => UnlockRequested?.Invoke();
        public void ConfigureUnlockGesture(HotkeyGesture gesture) => Gesture = gesture;
        public void Engage() => Active = true;
        public void Release() => Active = false;
        public void Abort() { Active = false; Releasing = false; }
        public void Dispose() => Abort();
    }
    private sealed class Presentation : IScreenLockPresentation
    {
        public bool Visible;
        public HotkeyGesture? Gesture;
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture) => Gesture = gesture;
        public void Show() => Visible = true;
        public void NotifyActivity() { }
        public void Hide() => Visible = false;
        public void Dispose() => Hide();
    }
}
