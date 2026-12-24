using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using NebulaLauncher.App.Features;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.DesktopChecks;

internal static class AuxiliaryFeatureSwitchChecks
{
    public static void Run()
    {
        CheckDisabledActionsAndRestoration();
        CheckExitRestorationWhileActionsAreSuspended();
        CheckIndependentRegistrationsAndTransactions();
        CheckStaleNativeMessages();
        Console.WriteLine("PASS: independent screen feature switches, disabled registration, safe restore, shortcut exchange and stale native-message guards. Display/input actions used fixtures.");
    }

    private static void CheckDisabledActionsAndRestoration()
    {
        var registry = new Registry(); var flipKey = new HotkeyFixture(registry); var lockKey = new HotkeyFixture(registry);
        var display = new DisplayFixture(); var input = new InputFixture(); var presentation = new PresentationFixture();
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(display), enabled: false);
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()), enabled: false);
        Require(!flip.IsEnabled && !screenLock.IsEnabled && registry.Count == 0 && flip.HotkeyError is null && screenLock.HotkeyError is null,
            "Initially disabled features registered global shortcuts.");
        flipKey.Press(); lockKey.Press();
        Require(!flip.Toggle().Success && !flip.Restore().Success && !screenLock.ToggleAsync().GetAwaiter().GetResult().Success &&
            display.Applies == 0 && !input.Active && !presentation.Visible, "Disabled features still handled shortcut or direct actions.");
        var flipGesture = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x78);
        var lockGesture = flipGesture with { VirtualKey = 0x79 };
        Require(flip.TryRegisterGesture(flipGesture, out _) && screenLock.TryRegisterGesture(lockGesture, out _) && registry.Count == 0 &&
            input.Gesture == lockGesture && presentation.Gesture == lockGesture, "Disabled shortcut editing created a registration or stale unlock routing.");
        flip.IsReconfiguringShortcuts = screenLock.IsReconfiguringShortcuts = true;
        Require(!flip.TrySetEnabled(true, out _) && !screenLock.TrySetEnabled(true, out _), "Direct switching escaped shortcut recording/update suspension.");
        flip.IsReconfiguringShortcuts = screenLock.IsReconfiguringShortcuts = false;
        using var blocker = new HotkeyFixture(registry);
        Require(blocker.TryRegister(1, flipGesture, out _), "Could not occupy disabled combination.");
        Require(!flip.TrySetEnabled(true, out var conflict) && conflict is not null && !flip.IsEnabled && registry.Count == 1,
            "An occupied combination falsely enabled screen flipping.");
        blocker.Dispose();
        Require(flip.TrySetEnabled(true, out _) && flip.IsEnabled && registry.Count == 1, "Screen flipping could not be enabled after conflict resolution.");
        Require(flip.Toggle().Success && display.State.QuarterTurns == 2 && flip.HasPendingRestore, "Fixture flip failed.");
        display.FailRestore = true;
        Require(!flip.TrySetEnabled(false, out var restorationError) && restorationError is not null && flip.IsEnabled &&
            flip.HasPendingRestore && registry.Count == 1 && display.State.QuarterTurns == 2,
            "Failed restoration discarded the enabled state, hotkey or original orientation.");
        display.FailRestore = false;
        Require(flip.TrySetEnabled(false, out _) && !flip.IsEnabled && !flip.HasPendingRestore && registry.Count == 0 && display.State.QuarterTurns == 0,
            "Disabling a flipped display failed to restore before releasing its shortcut.");
        Require(screenLock.TrySetEnabled(true, out _) && screenLock.ToggleAsync().GetAwaiter().GetResult().IsLocked, "Fixture lock failed.");
        Require(!screenLock.TrySetEnabled(false, out _) && screenLock.IsEnabled && input.Active && registry.Count == 1,
            "A switch removed the only unlock path while locked.");
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().Success && !input.Active, "Fixture unlock failed.");
        input.Releasing = true;
        Require(!screenLock.TrySetEnabled(false, out _) && registry.Count == 1, "Switching bypassed held-key release protection.");
        input.Releasing = false;
        Require(screenLock.TrySetEnabled(false, out _) && !screenLock.IsEnabled && registry.Count == 0, "Idle lock feature could not be disabled.");
    }

    private static void CheckIndependentRegistrationsAndTransactions()
    {
        var registry = new Registry(); using var launcher = new HotkeyFixture(registry);
        var flipKey = new HotkeyFixture(registry); var lockKey = new HotkeyFixture(registry);
        var display = new DisplayFixture(); var input = new InputFixture();
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(display), enabled: false);
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, new PresentationFixture(), new ShortcutUnlockVerifier()), enabled: false);
        var defaults = ShortcutConfiguration.Defaults;
        Require(launcher.TryRegister(1, defaults.Launcher, out _), "Launcher fixture registration failed.");
        var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, defaults);
        Require(!controller.TrySetScreenFlipEnabled(true, out _) && registry.Count == 1, "Switching lacked transaction suspension.");
        var exchanged = defaults with { Launcher = defaults.ScreenFlip, ScreenFlip = defaults.Launcher };
        using (controller.BeginUpdate())
        {
            Require(controller.TryApply(exchanged).Success && registry.Count == 1 && flip.Gesture == exchanged.ScreenFlip &&
                screenLock.Gesture == defaults.ScreenLock, "Exchanging a disabled feature shortcut registered its action.");
            Require(controller.TrySetScreenFlipEnabled(true, out _) && controller.TrySetScreenLockEnabled(true, out _) && registry.Count == 3,
                "Independent switches did not register exactly their enabled actions.");
            flipKey.Press(); lockKey.Press();
            Require(display.Applies == 0 && !input.Active && !flip.Toggle().Success && !screenLock.ToggleAsync().GetAwaiter().GetResult().Success,
                "Actions escaped suspension before switch persistence completed.");
            // Simulate a failed settings write and restore the original off state in the same scope.
            Require(controller.TrySetScreenLockEnabled(false, out _) && controller.TrySetScreenFlipEnabled(false, out _) && registry.Count == 1,
                "Persistence rollback failed to restore independent switches.");
        }
        Require(!controller.IsUpdating && !flip.IsReconfiguringShortcuts && !screenLock.IsReconfiguringShortcuts, "Feature update scope leaked.");
        using var blocker = new HotkeyFixture(registry);
        Require(blocker.TryRegister(1, exchanged.ScreenLock, out _), "Disabled lock fixture blocker failed.");
        using (controller.BeginUpdate())
        {
            Require(!controller.TrySetScreenLockEnabled(true, out var error) && error is not null && !screenLock.IsEnabled && registry.Count == 2,
                "Enable conflict changed an independent switch.");
            var revised = exchanged with { ScreenLock = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x74) };
            Require(controller.TryApply(revised).Success && !screenLock.IsEnabled && registry.Count == 2 && input.Gesture == revised.ScreenLock,
                "Editing disabled lock binding required registering an occupied prior chord.");
            Require(controller.TrySetScreenLockEnabled(true, out _) && controller.TrySetScreenFlipEnabled(true, out _) && registry.Count == 4,
                "New disabled binding did not register when enabled.");
            var conflicting = revised with { Launcher = exchanged.ScreenLock };
            var failure = controller.TryApply(conflicting);
            Require(!failure.Success && failure.RollbackSucceeded && screenLock.IsEnabled && flip.IsEnabled && registry.Count == 4 &&
                launcher.Gesture == revised.Launcher && input.Gesture == revised.ScreenLock, "Shortcut rollback lost an enabled action or unlock routing.");
        }
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().IsLocked, "Fixture lock after updating failed.");
        var rejected = false;
        try { using var update = controller.BeginUpdate(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && screenLock.IsEnabled && input.Active, "A locked feature allowed a switch transaction.");
        screenLock.ToggleAsync().GetAwaiter().GetResult();
    }

    private static void CheckExitRestorationWhileActionsAreSuspended()
    {
        var registry = new Registry(); var key = new HotkeyFixture(registry); var display = new DisplayFixture();
        var flip = new ScreenFlipFeature(key, new ScreenFlipService(display));
        Require(flip.Toggle().Success && display.State.QuarterTurns == 2, "Exit fixture flip failed.");
        flip.CanExecute = () => false;
        flip.IsReconfiguringShortcuts = true;
        flip.Dispose();
        Require(display.State.QuarterTurns == 0 && !flip.HasPendingRestore && registry.Count == 0,
            "Exit suspension prevented restoration of an owned display rotation.");
    }

    private static void CheckStaleNativeMessages()
    {
        var display = new DisplayFixture(); using var flipKey = new WindowsGlobalHotkey(); using var probe = new WindowsGlobalHotkey();
        var gesture = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x82);
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(display), gesture);
        Require(flip.HotkeyError is null, flip.HotkeyError ?? "Native fixture failed.");
        var messages = Messages(flip); var original = NativeId(flipKey);
        Require(flip.TrySetEnabled(false, out _) && probe.TryRegister(messages.Handle, gesture, out _), "Disabled flip chord remained registered.");
        SendMessage(messages.Handle, 0x0312, original, 0);
        Require(display.Applies == 0 && !flip.TrySetEnabled(true, out _) && !flip.IsEnabled, "Released flip message or occupied enabling executed.");
        probe.Dispose(); Require(flip.TrySetEnabled(true, out _), "Released native chord could not re-enable.");
        var replacement = NativeId(flipKey);
        Require(original != replacement, "Feature enabling reused a stale native registration identity.");
        SendMessage(messages.Handle, 0x0312, original, 0);
        Require(display.Applies == 0, "Old flip message acted after re-enabling.");
        SendMessage(messages.Handle, 0x0312, replacement, 0);
        Require(display.State.QuarterTurns == 2, "Current flip message failed to reach fixture.");
        Require(flip.TrySetEnabled(false, out _) && display.State.QuarterTurns == 0, "Native hotkey fixture did not restore its fake display.");

        var input = new InputFixture(); using var lockKey = new WindowsGlobalHotkey();
        var lockGesture = gesture with { VirtualKey = 0x83 };
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, new PresentationFixture(), new ShortcutUnlockVerifier()), gesture: lockGesture);
        Require(screenLock.HotkeyError is null, screenLock.HotkeyError ?? "Native unlock fixture failed.");
        var lockMessages = Messages(screenLock); var oldLockId = NativeId(lockKey);
        Require(screenLock.TrySetEnabled(false, out _) && probe.TryRegister(lockMessages.Handle, lockGesture, out _), "Disabled lock chord remained registered.");
        SendMessage(lockMessages.Handle, 0x0312, oldLockId, 0);
        Require(!input.Active && !screenLock.TrySetEnabled(true, out _) && !screenLock.IsEnabled, "Disabled lock message or conflict engaged fixture input.");
        probe.Dispose(); Require(screenLock.TrySetEnabled(true, out _), "Lock chord could not re-enable.");
        SendMessage(lockMessages.Handle, 0x0312, oldLockId, 0);
        Require(!input.Active && !screenLock.IsLocked, "Stale lock message locked after re-enabling.");
        SendMessage(lockMessages.Handle, 0x0312, NativeId(lockKey), 0);
        Require(input.Active && screenLock.IsLocked, "Current lock message failed to reach fixture input.");
        Require(screenLock.ToggleAsync().GetAwaiter().GetResult().Success && screenLock.TrySetEnabled(false, out _) && !input.Active,
            "Fake native lock fixture failed to unlock and disable.");
    }

    private static HwndSource Messages(object feature) => (HwndSource)feature.GetType().GetField("_messages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(feature)!;
    private static int NativeId(WindowsGlobalHotkey hotkey) => (int)typeof(WindowsGlobalHotkey).GetField("_hotkeyId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hotkey)!;
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint windowHandle, uint message, nint wParam, nint lParam);
    private sealed class Registry
    {
        private readonly Dictionary<(HotkeyModifiers, uint), HotkeyFixture> _owners = [];
        public int Count => _owners.Count;
        public bool Register(HotkeyFixture owner, HotkeyGesture gesture)
        {
            var key = (gesture.Modifiers, gesture.VirtualKey);
            if (_owners.TryGetValue(key, out var existing) && !ReferenceEquals(owner, existing)) return false;
            Release(owner); _owners[key] = owner; return true;
        }
        public void Release(HotkeyFixture owner)
        { foreach (var key in _owners.Where(pair => ReferenceEquals(pair.Value, owner)).Select(pair => pair.Key).ToArray()) _owners.Remove(key); }
    }
    private sealed class HotkeyFixture(Registry registry) : IGlobalHotkey
    {
        public HotkeyGesture? Gesture { get; private set; }
        public event EventHandler? Pressed;
        public void Press() => Pressed?.Invoke(this, EventArgs.Empty);
        public bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error)
        { if (!registry.Register(this, gesture)) { error = "Fixture occupied combination."; return false; } Gesture = gesture; error = null; return true; }
        public void Dispose() { registry.Release(this); Gesture = null; }
    }
    private sealed class DisplayFixture : IDisplayOrientationController
    {
        public DisplayOrientation State = new("fixture", "fixture", 0);
        public int Applies;
        public bool FailRestore;
        public DisplayOrientation GetAtPointer() => State;
        public DisplayOrientation Read(string deviceName) => State;
        public void Apply(DisplayOrientation expected, uint quarterTurns)
        { if (FailRestore && quarterTurns == 0) throw new IOException("Fixture display temporarily unavailable."); State = expected with { QuarterTurns = quarterTurns }; Applies++; }
    }
    private sealed class InputFixture : IScreenInputGuard
    {
        public bool Active, Releasing;
        public HotkeyGesture? Gesture;
        public bool IsReleasing => Releasing;
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture) => Gesture = gesture;
        public void Engage() => Active = true;
        public void Release() => Active = false;
        public void Abort() { Active = false; Releasing = false; }
        public void Dispose() => Abort();
    }
    private sealed class PresentationFixture : IScreenLockPresentation
    {
        public bool Visible;
        public HotkeyGesture? Gesture;
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture) => Gesture = gesture;
        public void Show() => Visible = true;
        public void Hide() => Visible = false;
        public void NotifyActivity() { }
        public void Dispose() => Visible = false;
    }
}
