using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetResizeGestureChecks
{
    internal static void Run()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckStableScreenGesture(); CheckCancellationAndFailure(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: widget resizing follows fixed screen coordinates and DPI across moving Thumb events, ignores repeated/opposite local deltas, persists once, retains pending previews and restores cancellation/failure; fixtures only, without capture or pointer movement.");
    }

    private static void CheckStableScreenGesture()
    {
        var saves = 0;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new DesktopWidgetController([new() { Id = "timer", Title = "倒计时" }], _ => { saves++; return pending.Task; }, new LuaWidgetScriptEngine());
        Point? pointer = new(1000, 500);
        using var window = new DesktopWidgetWindow(controller, "timer", enableTimer: false, resizePointer: () => pointer, resizeDpi: () => new(1.5, 1.5));
        var grip = Grip(window);
        Start(grip);
        var last = 1d;
        for (var x = 1015d; x <= 1270; x += 15)
        {
            pointer = new(x, 500);
            Delta(grip, -1000, -1000); // Moving-grip residuals must not control scale.
            Require(window.CurrentScale > last && window.CurrentScale < 2, "Horizontal resizing oscillates or snaps to a clamp.");
            last = window.CurrentScale;
            Delta(grip, 9999, -9999);
            Require(window.CurrentScale == last, "A repeated screen position accumulated local Thumb movement.");
            window.Refresh();
            Require(window.CurrentScale == last && saves == 0, "Metric refresh replaced the preview or a drag saved before release.");
        }
        pointer = new(1000, 500); Delta(grip, 3000, 3000);
        Require(window.CurrentScale == 1, "Returning to the physical origin did not restore the starting size.");
        pointer = new(1270, 642.5); Delta(grip, -500, -500);
        Require(Math.Abs(window.CurrentScale - 1.5) < .0001, "Start DPI was not applied to the original aspect ratio.");
        var completed = window.CompleteResizeGestureAsync(false);
        Require(saves == 1 && controller.IsSaving && Math.Abs(window.CurrentScale - 1.5) < .0001 && controller.Items[0].Scale == 1,
            "Release did not save exactly one final scale or published it before persistence.");
        Complete(window.CompleteResizeGestureAsync(false));
        window.Refresh();
        Require(saves == 1 && Math.Abs(window.CurrentScale - 1.5) < .0001, "A repeated release or saving refresh changed the requested size.");
        pending.SetResult(); Complete(completed);
        Require(controller.Items[0].Scale == 1.5 && window.CurrentScale == 1.5, "A released widget unexpectedly became minimum sized.");
    }

    private static void CheckCancellationAndFailure()
    {
        var saves = 0; var fail = false; Point? pointer = new(100, 100);
        var controller = new DesktopWidgetController([new() { Id = "timer", Title = "倒计时", Scale = 1.25 }], _ =>
        { saves++; return fail ? Task.FromException(new IOException("fixture resize failure")) : Task.CompletedTask; }, new LuaWidgetScriptEngine());
        using var window = new DesktopWidgetWindow(controller, "timer", enableTimer: false, resizePointer: () => pointer, resizeDpi: () => new(1, 1));
        var grip = Grip(window);
        Start(grip); pointer = new(200, 180); Delta(grip, 10, -50); Complete(window.CompleteResizeGestureAsync(true));
        Require(saves == 0 && window.CurrentScale == 1.25, "Canceled resizing saved or retained a preview.");
        Start(grip); pointer = new(300, 200); Delta(grip, 10, -50); window.SetSettingsOpen(true);
        Require(saves == 0 && window.CurrentScale == 1.25, "Opening settings did not cancel the gesture."); window.SetSettingsOpen(false);
        Start(grip); pointer = null; Delta(grip, 10, -50); Complete(window.CompleteResizeGestureAsync(false));
        Require(saves == 0 && window.CurrentScale == 1.25, "A failed pointer sample was persisted as minimum size.");
        pointer = new(100, 100); Start(grip); pointer = new(250, 200); Delta(grip, 100, 100); fail = true;
        Complete(window.CompleteResizeGestureAsync(false));
        Require(saves == 1 && window.CurrentScale == 1.25 && controller.Items[0].Scale == 1.25 && controller.Error!.Contains("fixture resize failure"),
            "Failed resize persistence did not restore the previously committed size.");
    }

    private static Thumb Grip(DesktopWidgetWindow window) => Descendants<Thumb>(window.SnapshotSurface).Single(element => AutomationProperties.GetAutomationId(element) == "WidgetResizeGrip");
    private static void Start(Thumb grip) => grip.RaiseEvent(new DragStartedEventArgs(10, 10) { RoutedEvent = Thumb.DragStartedEvent });
    private static void Delta(Thumb grip, double x, double y) => grip.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child; }
    private static void Complete(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < until) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(1); }
        Require(task.IsCompleted, "Resize fixture timed out."); task.GetAwaiter().GetResult();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
