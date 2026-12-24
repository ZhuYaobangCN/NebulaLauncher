using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetShortcutUiChecks
{
    internal static void Run(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        model.Open();
        Require(model.OpenWidgetLibrary() && model.CanApplyShortcuts && model.CanChangeAuxiliaryFeatures,
            "Unified widget management did not expose its existing settings transactions.");
        var timer = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x79);
        var date = timer with { VirtualKey = 0x7A };
        var systemStatus = timer with { VirtualKey = 0x7C };
        Require(model.ShortcutRows.Single(row => row.Id == "system-status-widget").CanClear &&
            model.ShortcutRows.Single(row => row.Id == "system-status-widget").Gesture is null,
            "System status did not start with an optional empty shortcut.");
        Require(model.SetShortcutDraft("timer-widget", timer) && model.SetShortcutDraft("date-widget", date) &&
            model.SetShortcutDraft("system-status-widget", systemStatus), "Widget gestures could not be recorded.");
        Complete(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.TimerWidgetHotkey == timer && model.Settings.DateWidgetHotkey == date &&
            model.Settings.SystemStatusWidgetHotkey == systemStatus,
            "Widget gestures did not reach persistent settings projection.");
        var unlock = model.Settings.ScreenLockHotkey;
        Require(model.ClearShortcutDraft("lock"), "Lock activation shortcut cannot be cleared.");
        Complete(model.ApplyShortcutDraftsAsync());
        Require(!model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey == unlock &&
            model.ShortcutRows.Single(row => row.Id == "lock").Gesture is null &&
            model.ShortcutRows.Single(row => row.Id == "lock-unlock").Gesture == unlock,
            "Clearing activation erased the mandatory unlock gesture.");
        var replacementUnlock = timer with { VirtualKey = 0x7B };
        Require(model.SetShortcutDraft("lock-unlock", replacementUnlock), "Unlock gesture could not be edited independently.");
        Complete(model.ApplyShortcutDraftsAsync());
        Require(!model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey == replacementUnlock,
            "Editing unlock unexpectedly re-enabled shortcut activation.");
        Require(!model.ClearShortcutDraft("launcher") && !model.ClearShortcutDraft("lock-unlock"),
            "Required launcher or unlock gestures accepted an empty binding.");

        var control = new ShortcutSettingsControl { DataContext = model, Width = 480, Margin = new(16) };
        var choices = (ComboBox)control.FindName("ActionChoices");
        var clear = (Button)control.FindName("ClearButton");
        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(17, 26, 41)), Child = control };
        Arrange(host, 520, 430);
        choices.SelectedValue = "lock-unlock"; Pump();
        Require(!clear.IsEnabled && ((TextBlock)control.FindName("ShortcutHint")).Text.Contains("不能留空"),
            "Unlock row did not explain or protect its required gesture.");
        Capture(host, 520, 430, Path.Combine(output, "widget-shortcut-unlock.png"));
        choices.SelectedValue = "timer-widget"; Pump();
        Require(clear.IsEnabled, "Optional widget row does not allow clearing its binding.");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Require(model.ShortcutRows.Single(row => row.Id == "timer-widget").Label == "未设置", "Cleared widget row still shows its old gesture.");
        Complete(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.TimerWidgetHotkey is null && model.Settings.DateWidgetHotkey == date &&
            model.Settings.SystemStatusWidgetHotkey == systemStatus,
            "Clearing one widget changed another widget's shortcut.");
        Capture(host, 520, 430, Path.Combine(output, "widget-shortcut-empty.png"));
        Capture(host, 300, 480, Path.Combine(output, "widget-shortcut-compact.png"));

        var calls = new List<ShortcutConfiguration>();
        model.ApplyShortcutBindings = proposed => { calls.Add(proposed); return new(true); };
        model.SaveShortcutSettings = _ => Task.FromException(new IOException("fixture persistence failure"));
        Require(model.ClearShortcutDraft("date-widget"), "Date shortcut could not be cleared for rollback fixture.");
        var failed = model.ApplyShortcutDraftsAsync(); Complete(failed);
        Require(!failed.Result && model.Settings.DateWidgetHotkey == date && calls.Count == 2 && calls[^1].DateWidget == date &&
            model.ShortcutStatus.Contains("原绑定已恢复"), "Failed optional-shortcut save did not restore its previous configuration.");
        model.SaveShortcutSettings = _ => Task.CompletedTask;
        model.ResetShortcutDrafts(); Complete(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.TimerWidgetHotkey is null && model.Settings.DateWidgetHotkey is null && model.Settings.SystemStatusWidgetHotkey is null &&
            model.Settings.ScreenFlipHotkeyEnabled && model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey == HotkeyGesture.ScreenLock,
            "Restoring defaults did not reset optional activation and required unlock consistently.");
        model.CloseWidgetLibrary();
        Require(!model.CanApplyShortcuts && !model.CanChangeAuxiliaryFeatures, "Closed widget management retained editable settings ownership.");
        Console.WriteLine("PASS: optional widget shortcut rows and clearing, mandatory unlock protection, separate activation/unlock drafts, save rollback, defaults and compact editor; no real hotkeys or desktop actions used.");
    }

    private sealed class NeverLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Widget shortcut checks must not launch applications."); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Complete(Task task)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < timeout) { Pump(); Thread.Sleep(1); }
        Require(task.IsCompleted, "Widget shortcut fixture timed out."); task.GetAwaiter().GetResult(); Pump();
    }
    private static void Arrange(FrameworkElement surface, int width, int height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); encoder.Save(file);
    }
}
