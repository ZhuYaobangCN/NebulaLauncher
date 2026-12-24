using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.Features;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.DesktopChecks;

internal static class ShortcutCustomizationChecks
{
    public static void Run(string output)
    {
        CheckAtomicNativeReplacement(); CheckGlobalTransaction(); CheckSceneCommands(output); CheckRecordingSuppression();
        Console.WriteLine("PASS: customized shortcut settings, global exchange/conflict rollback, persistence rollback and fixture unlock routing.");
    }

    private static void CheckAtomicNativeReplacement()
    {
        using var source = new HwndSource(new HwndSourceParameters("Nebula shortcut replacement checks") { Width = 0, Height = 0, WindowStyle = 0 });
        using var current = new WindowsGlobalHotkey(); using var blocker = new WindowsGlobalHotkey(); using var probe = new WindowsGlobalHotkey();
        var original = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x76);
        var conflicting = original with { VirtualKey = 0x77 };
        Require(current.TryRegister(source.Handle, original, out var error), error ?? "Initial shortcut registration failed.");
        var idField = typeof(WindowsGlobalHotkey).GetField("_hotkeyId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalId = (int)idField.GetValue(current)!;
        Require(blocker.TryRegister(source.Handle, conflicting, out error), error ?? "Conflict fixture failed.");
        Require(!current.TryRegister(source.Handle, conflicting, out _), "Occupied replacement was accepted.");
        Require(!probe.TryRegister(source.Handle, original, out _), "Failed replacement discarded the original registration.");
        current.Dispose(); Require(probe.TryRegister(source.Handle, original, out error), error ?? "Original registration did not release.");
        probe.Dispose();
        Require(current.TryRegister(source.Handle, original, out error), error ?? "Disposed shortcut instance could not re-register.");
        var replacementId = (int)idField.GetValue(current)!;
        Require(replacementId != originalId, "Re-registering reused a stale Windows message identity.");
        var presses = 0; current.Pressed += (_, _) => presses++;
        SendMessage(source.Handle, 0x0312, originalId, 0);
        Require(presses == 0, "A queued message from the released registration executed the current shortcut.");
        SendMessage(source.Handle, 0x0312, replacementId, 0);
        Require(presses == 1, "The current hidden-window hotkey message did not route.");
    }

    private static void CheckGlobalTransaction()
    {
        var registry = new Registry(); using var launcher = new HotkeyFixture(registry);
        var flipKey = new HotkeyFixture(registry); var lockKey = new HotkeyFixture(registry);
        var input = new InputFixture(); var presentation = new PresentationFixture();
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(new DisplayFixture()));
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()));
        var defaults = ShortcutConfiguration.Defaults;
        Require(launcher.TryRegister(1, defaults.Launcher, out _), "Fixture launcher registration failed.");
        var controller = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, defaults);
        var proposed = defaults with { Launcher = defaults.ScreenFlip, ScreenFlip = defaults.Launcher,
            ScreenLock = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x71) };
        using (controller.BeginUpdate())
        {
            Require(!screenLock.ToggleAsync().GetAwaiter().GetResult().Success && !input.Active, "Saving enabled fixture locking.");
            Require(!flip.Toggle().Success, "Saving allowed screen rotation.");
            Require(controller.TryApply(proposed).Success, "Exchange of owned shortcuts failed.");
            Require(input.Gesture == proposed.ScreenLock && presentation.Gesture == proposed.ScreenLock, "Global lock and input unlock routing diverged.");
        }
        Require(launcher.Gesture == proposed.Launcher && flip.Gesture == proposed.ScreenFlip && screenLock.Gesture == proposed.ScreenLock, "Gesture exchange did not apply.");
        var locked = screenLock.ToggleAsync().GetAwaiter().GetResult();
        Require(locked.IsLocked && locked.Message.Contains(proposed.ScreenLock.ToString()), "Lock feedback retained the old combination.");
        Require(!controller.TryApply(defaults).Success, "Locked feature allowed shortcut replacement.");
        screenLock.ToggleAsync().GetAwaiter().GetResult(); input.Releasing = true;
        Require(!controller.TryApply(defaults).Success, "Release drain allowed shortcut replacement."); input.Releasing = false;
        using var blocker = new HotkeyFixture(registry);
        var occupied = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x72);
        Require(blocker.TryRegister(1, occupied, out _), "Fixture blocker registration failed.");
        using (controller.BeginUpdate())
        {
            var failure = controller.TryApply(proposed with { ScreenFlip = occupied });
            Require(!failure.Success && failure.RollbackSucceeded, "Conflict did not restore the complete original set.");
            Require(launcher.Gesture == proposed.Launcher && flip.Gesture == proposed.ScreenFlip && screenLock.Gesture == proposed.ScreenLock, "Conflict rollback lost a binding.");
            var persistence = ShortcutSettingsPolicy.ApplyAsync(proposed, defaults, controller.TryApply,
                _ => throw new IOException("Fixture persistence failure")).GetAwaiter().GetResult();
            Require(!persistence.Success && persistence.RollbackSucceeded, "Persistence failure did not roll back native bindings.");
        }
        Require(!controller.IsUpdating && !screenLock.IsReconfiguringShortcuts && !flip.IsReconfiguringShortcuts, "Update scope leaked suspension.");
        Require(input.Gesture == proposed.ScreenLock && registry.Count == 4, "Rollback left native/guard state inconsistent.");
        lockKey.Reject = proposed.ScreenLock;
        using (controller.BeginUpdate())
        {
            var failedRollback = controller.TryApply(proposed with { ScreenFlip = occupied });
            Require(!failedRollback.Success && !failedRollback.RollbackSucceeded && screenLock.HotkeyError is not null,
                "Incomplete rollback incorrectly enabled locking.");
            Require(!screenLock.ToggleAsync().GetAwaiter().GetResult().Success && !input.Active,
                "Failed rollback enabled a lock without a working unlock registration.");
        }
        lockKey.Reject = null;
        using (controller.BeginUpdate()) Require(controller.TryApply(proposed).Success, "The same configuration could not repair a failed rollback.");
        Require(screenLock.HotkeyError is null && registry.Count == 4, "Retry skipped an unavailable native binding.");

        launcher.Dispose();
        var initiallyMissing = new GlobalShortcutBindingsController(launcher, 1, flip, screenLock, proposed, initialBindingsRegistered: false);
        using (initiallyMissing.BeginUpdate()) Require(initiallyMissing.TryApply(proposed).Success, "Initially missing launcher shortcut was not re-registered.");
        Require(launcher.Gesture == proposed.Launcher && registry.Count == 4, "Initial registration repair was reported without restoring the launcher.");
    }

    private static void CheckSceneCommands(string output)
    {
        var settings = new LauncherSettings { SceneShortcuts = new() { Activate = new(0, 0x77), Back = new(0, 0x78), Hide = new(0, 0x79),
            Right = new(0, 0x7A), Left = new(0, 0x7B), Up = new(0, 0x7C), Down = new(0, 0x7D), PageUp = new(0, 0x7E), PageDown = new(0, 0x7F) } };
        var model = new MainViewModel(DemoCatalog.Create(), settings, new HoneycombLayoutEngine(), new NoLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointer(), animationsEnabled: false); model.Open();
        using var source = new HwndSource(new HwndSourceParameters("Nebula scene shortcut checks") { Width = 0, Height = 0, WindowStyle = 0 });
        KeyEventArgs Event(Key key) => new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        Require(window.MatchSceneShortcut(Event(Key.F8)) == SceneShortcutCommand.Activate, "Customized activation key did not match.");
        Require(window.MatchSceneShortcut(Event(Key.Enter)) is null, "Old activation key remained configured.");
        var held = Event(Key.F8); window.BeginSceneActivationHold(held);
        Require(window.IsHeldSceneActivationKey(held) && !window.IsHeldSceneActivationKey(Event(Key.Enter)), "Held custom key was not drained.");
        window.ReleaseSceneActivationHold(held); Require(!window.IsHeldSceneActivationKey(held), "Held-key drain did not release.");
        model.OpenSettings();
        var control = new ShortcutSettingsControl { DataContext = model, Width = 570, Margin = new(18) };
        ((ComboBox)control.FindName("ActionChoices")).SelectedValue = "launcher";
        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(13, 25, 43)), Child = control };
        Capture(host, 610, 440, Path.Combine(output, "shortcut-customization.png"));
        Require(model.ShortcutRows.Count == 18 && model.ShortcutRows.Any(row => row.Id == "audio-spectrum-widget") && model.ShortcutRows.Any(row => row.Id == "ai-usage-widget"), "Shortcut editor omitted a configured action.");
        ((RadioButton)window.FindName("ShortcutsTab")).IsChecked = true;
        PumpIdle();
        var section = (StackPanel)window.FindName("ShortcutsSection");
        var composed = section.Children.OfType<Border>().Select(border => border.Child).OfType<ShortcutSettingsControl>().Single();
        Require(((ComboBox)composed.FindName("ActionChoices")).SelectedItem is ShortcutSettingRow,
            "Opening shortcut settings did not select an action to record.");
        Require(model.Subheading.Contains("F8") && model.KeyboardInstructions.Contains("F9"), "Scene hints did not reflect customized bindings.");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "shortcut-settings.png"));
        Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "shortcut-settings-compact.png"));
        window.Quit();
    }

    private static void CheckRecordingSuppression()
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
        model.Open(); model.OpenSettings();
        var registry = new Registry(); var flipKey = new HotkeyFixture(registry); var lockKey = new HotkeyFixture(registry);
        var input = new InputFixture();
        using var flip = new ScreenFlipFeature(flipKey, new ScreenFlipService(new DisplayFixture()));
        using var screenLock = new ScreenLockFeature(lockKey, new ScreenLockService(input, new PresentationFixture(), new ShortcutUnlockVerifier()));
        flip.CanHandleShortcut = screenLock.CanHandleShortcut = () => !model.IsRecordingShortcut;
        var control = new ShortcutSettingsControl { DataContext = model, Width = 570 };
        control.Measure(new(570, 440)); control.Arrange(new(0, 0, 570, 440)); control.UpdateLayout();
        var choices = (ComboBox)control.FindName("ActionChoices"); choices.SelectedValue = "Activate";
        var record = (Button)control.FindName("RecordButton");
        using var source = new HwndSource(new HwndSourceParameters("Nebula shortcut recording checks") { Width = 0, Height = 0, WindowStyle = 0 });
        void Key(Key key, RoutedEvent routedEvent) => control.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routedEvent });
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(control.Focusable && control.IsRecording && model.IsRecordingShortcut, "Recorder did not own keyboard input.");
        flipKey.Press(); lockKey.Press();
        Require(!flip.HasPendingRestore && !input.Active, "Recording an existing global shortcut executed its action.");
        Key(System.Windows.Input.Key.F8, Keyboard.PreviewKeyDownEvent);
        Require(model.ShortcutRows.Single(row => row.Id == "Activate").Gesture!.VirtualKey == 0x77 && model.IsRecordingShortcut,
            "Recorded key was lost or global suppression ended before key-up.");
        Key(System.Windows.Input.Key.F8, Keyboard.PreviewKeyUpEvent);
        Require(model.IsRecordingShortcut, "Key-up did not retain suppression for queued native hotkey messages.");
        flipKey.Press(); lockKey.Press();
        Require(!flip.HasPendingRestore && !input.Active, "Queued global hotkey escaped recording suppression.");
        PumpIdle(); Require(!control.IsRecording && !model.IsRecordingShortcut, "Recorder leaked suppression after input drained.");

        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Key(System.Windows.Input.Key.Escape, Keyboard.PreviewKeyDownEvent); PumpIdle();
        Require(!model.IsRecordingShortcut && model.ShortcutRows.Single(row => row.Id == "Activate").Gesture!.VirtualKey == 0x77,
            "Esc cancellation modified the previous draft or left recording active.");
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        model.CloseSettings();
        flipKey.Press(); lockKey.Press();
        Require(!input.Active, "Closing settings released queued lock messages too early.");
        PumpIdle(); Require(!model.IsRecordingShortcut, "Closing settings did not clear recording ownership.");
        model.Hide();
    }

    private static void PumpIdle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.SystemIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Capture(FrameworkElement element, double width, double height, string file)
    {
        element.Measure(new(width, height)); element.Arrange(new(0, 0, width, height)); element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(file); encoder.Save(stream);
    }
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
            if (_owners.TryGetValue(key, out var other) && !ReferenceEquals(other, owner)) return false;
            Release(owner); _owners[key] = owner; return true;
        }
        public void Release(HotkeyFixture owner)
        { foreach (var key in _owners.Where(pair => ReferenceEquals(pair.Value, owner)).Select(pair => pair.Key).ToArray()) _owners.Remove(key); }
    }
    private sealed class HotkeyFixture(Registry registry) : IGlobalHotkey
    {
        public HotkeyGesture? Gesture { get; private set; }
        public HotkeyGesture? Reject { get; set; }
        public event EventHandler? Pressed;
        public void Press() => Pressed?.Invoke(this, EventArgs.Empty);
        public bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error)
        { if (Reject is not null && ShortcutConfiguration.Same(Reject, gesture) || !registry.Register(this, gesture))
            { error = "Fixture occupied combination."; return false; } Gesture = gesture; error = null; return true; }
        public void Dispose() { registry.Release(this); Gesture = null; }
    }
    private sealed class InputFixture : IScreenInputGuard
    {
        public bool Active, Releasing; public HotkeyGesture? Gesture;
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
        public HotkeyGesture? Gesture;
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture) => Gesture = gesture;
        public void Show() { } public void Hide() { } public void NotifyActivity() { } public void Dispose() { }
    }
    private sealed class DisplayFixture : IDisplayOrientationController
    {
        private DisplayOrientation _state = new("fixture", "fixture", 0);
        public DisplayOrientation GetAtPointer() => _state;
        public DisplayOrientation Read(string deviceName) => _state;
        public void Apply(DisplayOrientation expected, uint quarterTurns) => _state = expected with { QuarterTurns = quarterTurns };
    }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("No actual cursor movement."); }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("No actual application launch."); }
}
