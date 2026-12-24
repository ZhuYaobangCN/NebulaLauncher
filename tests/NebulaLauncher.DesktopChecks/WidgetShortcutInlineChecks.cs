using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetShortcutInlineChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckInlineEditing(output); CheckNarrowLibrary(output); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: seven per-widget shortcut entries, stable inline recording/release, isolated local drafts, clear/save, failed-save rollback, lock unlock-key retention, cancelled/switched editors and compact reachability; off-screen input and persistence fixtures only.");
    }

    private static void CheckInlineEditing(string output)
    {
        var timerKey = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x76);
        var dateKey = timerKey with { VirtualKey = 0x77 };
        var statusKey = timerKey with { VirtualKey = 0x78 };
        var settings = new LauncherSettings { TimerWidgetHotkey = timerKey, DateWidgetHotkey = dateKey, SystemStatusWidgetHotkey = statusKey };
        var model = new MainViewModel(DemoCatalog.Create(), settings, new HoneycombLayoutEngine(), new NeverLaunch(), true);
        var window = new MainWindow(model, new NeverMove(), animationsEnabled: false);
        using var keys = new HwndSource(new HwndSourceParameters("Nebula inline widget shortcut fixture") { Width = 0, Height = 0, WindowStyle = 0 });
        try
        {
            window.ConfigureWidgets(new DesktopWidgetController([], _ => Task.CompletedTask, new LuaWidgetScriptEngine()));
            model.Open(); Require(model.SearchInitial('S'), "Inline shortcut fixture search did not open.");
            var selected = model.KeyboardTileId;
            Require(model.OpenWidgetLibrary(), "Widget library did not open for inline editing.");
            Arrange(window.SnapshotSurface, 1280, 800);
            var library = (WidgetLibraryControl)((ContentControl)window.FindName("WidgetLibraryContent")).Content;
            foreach (var (suffix, id) in new[] { ("Timer", "timer-widget"), ("Date", "date-widget"), ("SystemStatus", "system-status-widget"), ("AudioSpectrum", "audio-spectrum-widget"), ("AiUsage", "ai-usage-widget"), ("ScreenFlip", "flip"), ("ScreenLock", "lock") })
            {
                Require(Equals(ById<Button>(library, "WidgetShortcut" + suffix).Content, "配置快捷键"), "Widget omitted its own configure button: " + suffix);
                var editor = Open(library, suffix);
                Require(editor.WidgetShortcutId == id && model.IsWidgetLibraryOpen && !model.IsSettingsOpen && model.Session.SearchInitial == 'S' && model.KeyboardTileId == selected,
                    "Inline configuration navigated away, changed scene, or selected the wrong widget.");
                Require(((ComboBox)editor.FindName("ActionChoices")).Visibility == Visibility.Collapsed &&
                    ((ComboBox)editor.FindName("ActionChoices")).Items.Count == 1 &&
                    ((Button)editor.FindName("ResetButton")).Visibility == Visibility.Collapsed,
                    "Per-widget editor exposes unrelated actions or global reset.");
                Require(library.CloseShortcutEditor(), "Inline editor could not close.");
            }

            var timer = Open(library, "Timer");
            Click((Button)timer.FindName("RecordButton"));
            Require(timer.IsRecording && model.IsRecordingShortcut && ReferenceEquals(Editor(library), timer), "Recording rebuilt its editor or lost input ownership.");
            Key(timer, keys, System.Windows.Input.Key.Escape, Keyboard.PreviewKeyDownEvent); Pump();
            Require(!timer.IsRecording && !model.IsRecordingShortcut && Selected(timer).Gesture == timerKey,
                "Esc recording cancellation modified the shortcut or retained suppression.");
            Click((Button)timer.FindName("RecordButton"));
            Key(timer, keys, System.Windows.Input.Key.F12, Keyboard.PreviewKeyDownEvent);
            Require(timer.IsRecording && model.IsRecordingShortcut && Selected(timer).Gesture?.VirtualKey == 0x7B && model.Settings.TimerWidgetHotkey == timerKey,
                "Recording saved early or lost the local key draft.");
            var launcherDraft = timerKey with { VirtualKey = 0x79 };
            Require(model.SetShortcutDraft("launcher", launcherDraft), "Unrelated global draft fixture could not be set.");
            Require(ReferenceEquals(Editor(library), timer) && Selected(timer).Gesture?.VirtualKey == 0x7B && timer.IsRecording,
                "A model notification replaced the recorder or discarded its local draft.");
            Key(timer, keys, System.Windows.Input.Key.F12, Keyboard.PreviewKeyUpEvent);
            Require(model.IsRecordingShortcut, "Recorded key-up released native suppression before the dispatcher drained.");
            Pump(); Require(!model.IsRecordingShortcut, "Recorder did not release input ownership after the drain.");
            Click((Button)timer.FindName("ApplyButton"));
            Require(model.Settings.TimerWidgetHotkey == timerKey && ReferenceEquals(Editor(library), timer) &&
                ((TextBlock)timer.FindName("ShortcutStatusText")).Visibility == Visibility.Visible,
                "An invalid unmodified global key was applied or closed its recovery editor.");
            library.CloseShortcutEditor(); timer = Open(library, "Timer");
            Require(Selected(timer).Gesture == timerKey, "Closing a local editor retained its unsaved recorded draft.");

            Click((Button)timer.FindName("ClearButton"));
            Require(Selected(timer).Gesture is null && model.Settings.TimerWidgetHotkey == timerKey, "Clear mutated saved settings before Save.");
            Click((Button)timer.FindName("ApplyButton"));
            Until(() => !model.IsSavingShortcuts, "Inline shortcut clear did not finish.");
            Require(model.Settings.TimerWidgetHotkey is null && model.Settings.DateWidgetHotkey == dateKey && model.Settings.Hotkey == settings.Hotkey &&
                model.ShortcutRows.Single(row => row.Id == "launcher").Gesture == launcherDraft &&
                ById<TextBlock>(library, "WidgetShortcutLabelTimer").Text == "未设置",
                "Single-widget Save applied another draft or failed to update its header value.");

            library.CloseShortcutEditor(); var date = Open(library, "Date");
            Click((Button)date.FindName("ClearButton"));
            var status = Open(library, "SystemStatus");
            Require(!ReferenceEquals(status, date) && model.Settings.DateWidgetHotkey == dateKey, "Changing cards saved the previous widget's draft.");
            date = Open(library, "Date");
            Require(Selected(date).Gesture == dateKey, "Changing cards did not discard the previous widget's local draft.");

            var bindings = new List<ShortcutConfiguration>();
            model.ApplyShortcutBindings = proposed => { bindings.Add(proposed); return new(true); };
            model.SaveShortcutSettings = _ => Task.FromException(new IOException("fixture inline persistence failure"));
            Click((Button)date.FindName("ClearButton")); Click((Button)date.FindName("ApplyButton"));
            Until(() => !model.IsSavingShortcuts, "Failed inline save did not finish.");
            Require(model.Settings.DateWidgetHotkey == dateKey && bindings.Count == 2 && bindings[^1].DateWidget == dateKey &&
                ReferenceEquals(Editor(library), date) && ((TextBlock)date.FindName("ShortcutStatusText")).Text.Contains("fixture inline persistence failure"),
                "Failed inline persistence did not restore bindings and retain the editor with its cause.");

            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.SaveShortcutSettings = _ => pending.Task;
            Click((Button)date.FindName("ApplyButton"));
            Require(model.IsSavingShortcuts && !ById<Button>(library, "WidgetShortcutTimer").IsEnabled, "Pending inline save allowed a competing editor.");
            Require(library.CloseShortcutEditor(), "Pending editor could not be closed.");
            model.CloseWidgetLibrary();
            pending.SetResult(); Until(() => !model.IsSavingShortcuts, "Pending inline save did not finish after the editor closed.");
            Require(!Descendants<ShortcutSettingsControl>(library).Any() && !model.IsWidgetLibraryOpen && model.Settings.DateWidgetHotkey is null,
                "Late Save completion reopened an editor or discarded the committed widget value.");
            Require(model.OpenWidgetLibrary(), "Widget library did not reopen after pending persistence.");
            model.SaveShortcutSettings = _ => Task.CompletedTask;

            var unlock = model.Settings.ScreenLockHotkey;
            var screenLock = Open(library, "ScreenLock");
            Click((Button)screenLock.FindName("ClearButton")); Click((Button)screenLock.FindName("ApplyButton"));
            Until(() => !model.IsSavingShortcuts, "Lock activation clear did not finish.");
            Require(!model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey == unlock && model.Settings.ScreenLockEnabled &&
                ((TextBlock)screenLock.FindName("ShortcutHint")).Text.Contains(unlock.ToString()),
                "Clearing lock activation erased its mandatory unlock key or disabled the feature.");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "widget-shortcut-inline.png"));
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "widget-shortcut-inline-compact.png"));
            var panel = (Border)window.FindName("WidgetLibraryPanel");
            foreach (var action in new[] { "RecordButton", "ClearButton", "ApplyButton" })
            {
                var button = (Button)screenLock.FindName(action); button.BringIntoView(); Pump(); window.SnapshotSurface.UpdateLayout();
                var bounds = button.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(button.RenderSize));
                var panelBounds = panel.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(panel.RenderSize));
                Require(bounds.Width > 0 && bounds.Height >= 24 && bounds.Left >= panelBounds.Left && bounds.Right <= panelBounds.Right &&
                    bounds.Top >= panelBounds.Top && bounds.Bottom <= panelBounds.Bottom, "A compact inline shortcut action is unreachable: " + action);
            }
            Require(library.CloseShortcutEditor() && !library.CloseShortcutEditor(), "Closing a missing editor reported a change.");
            model.CloseWidgetLibrary();
            Require(model.Session.SearchInitial == 'S' && model.KeyboardTileId == selected && !model.IsSettingsOpen,
                "Closing inline widget management changed the original scene context.");
        }
        finally { window.Quit(); }
    }

    private static void CheckNarrowLibrary(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        model.Open(); Require(model.OpenWidgetLibrary(), "Narrow widget fixture could not open.");
        var controller = new DesktopWidgetController([], _ => Task.CompletedTask, new LuaWidgetScriptEngine());
        using var library = new WidgetLibraryControl(controller, model);
        library.SetPanelActive(true); Arrange(library, 300, 480);
        foreach (var suffix in new[] { "Timer", "Date", "SystemStatus", "AudioSpectrum", "AiUsage", "ScreenFlip", "ScreenLock" })
        {
            foreach (var prefix in new[] { "WidgetShortcut", "WidgetToggle" })
            {
                var button = ById<Button>(library, prefix + suffix);
                button.BringIntoView(); Pump(); library.UpdateLayout();
                var bounds = button.TransformToAncestor(library).TransformBounds(new Rect(button.RenderSize));
                Require(bounds.Width > 0 && bounds.Height >= 24 && bounds.Left >= 0 && bounds.Right <= 300.5 &&
                    bounds.Top >= 0 && bounds.Bottom <= 480.5,
                    "Narrow module action leaves the scrollable surface: " + prefix + suffix);
            }
        }
        var editor = Open(library, "ScreenLock"); Arrange(library, 300, 480);
        foreach (var name in new[] { "RecordButton", "ClearButton", "ApplyButton" })
        {
            var button = (Button)editor.FindName(name);
            button.BringIntoView(); Pump(); library.UpdateLayout();
            var bounds = button.TransformToAncestor(library).TransformBounds(new Rect(button.RenderSize));
            Require(bounds.Width > 0 && bounds.Height >= 24 && bounds.Left >= 0 && bounds.Right <= 300.5 &&
                bounds.Top >= 0 && bounds.Bottom <= 480.5,
                "Narrow inline editor action leaves the scrollable surface: " + name);
        }
        Capture(library, 300, 480, Path.Combine(output, "widget-shortcut-inline-narrow.png"));
        library.SetPanelActive(false); model.CloseWidgetLibrary();
    }

    private static ShortcutSettingsControl Open(WidgetLibraryControl library, string suffix)
    { Click(ById<Button>(library, "WidgetShortcut" + suffix)); return Editor(library); }
    private static ShortcutSettingsControl Editor(DependencyObject root) => Descendants<ShortcutSettingsControl>(root).Single();
    private static ShortcutSettingRow Selected(ShortcutSettingsControl control) => (ShortcutSettingRow)((ComboBox)control.FindName("ActionChoices")).SelectedItem;
    private static void Key(ShortcutSettingsControl control, HwndSource source, Key key, RoutedEvent routedEvent) =>
        control.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routedEvent });
    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T item) yield return item; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child; }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.SystemIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Until(Func<bool> condition, string message) { var until = DateTime.UtcNow.AddSeconds(5); while (!condition() && DateTime.UtcNow < until) { Pump(); Thread.Sleep(1); } Require(condition(), message); Pump(); }
    private static void Arrange(FrameworkElement surface, int width, int height) { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    { Arrange(surface, width, height); var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Inline widget checks must not launch applications."); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Inline widget checks must not move the pointer."); }
}
