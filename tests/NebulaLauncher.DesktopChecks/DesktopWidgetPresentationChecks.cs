using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class DesktopWidgetPresentationChecks
{
    internal static void Run()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckWindowModes(); CheckSettingsLifetime(); CheckLibraryAndTransparency(); CheckClosedHostRecovery(); CheckFailedShowHostRecovery(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: desktop widgets accept ordinary interaction, Ctrl+Alt releases floating pass-through with buttons and the entire resize grip excluded from body drag, settings retain interaction until explicit exit, status uses a lighter translucent surface, and destroyed or initially failed desktop surfaces recover without reviving suppressed/disabled/removed modules or changing data; off-screen fixtures without showing windows, capturing input or moving the pointer.");
    }

    private static void CheckWindowModes()
    {
        var scripts = new LuaWidgetScriptEngine();
        foreach (var kind in Enum.GetValues<DesktopWidgetKind>())
        {
            var item = Item(kind);
            var saves = 0;
            var controller = new DesktopWidgetController([item], _ => { saves++; return Task.CompletedTask; }, scripts);
            var native = new Presentation();
            using var window = new DesktopWidgetWindow(controller, item.Id, enableTimer: false,
                systemStatusSource: new NeverSource(), systemStatusScript: scripts, windowPresentation: native,
                audioSpectrumSource: new NeverAudioSource(), audioSpectrumScript: scripts,
                aiUsageSource: new NeverAiUsageSource(), aiUsageScript: scripts);
            var normal = WidgetWindowPolicy.ForKind(kind);
            var floating = kind is DesktopWidgetKind.Timer or DesktopWidgetKind.Date;
            Require(window.NormalPresentation == normal && window.CurrentPresentation == normal &&
                normal.ClickThrough == floating && !normal.AllowActivation && !window.IsVisible,
                "A desktop widget requires a modifier to receive input, or an idle floating widget blocks ordinary input.");
            Require(window.Topmost == floating, "A widget initialized with the wrong native topmost flag.");
            Arrange(window.SnapshotSurface, window.Width, window.Height);
            Require(window.CanStartBodyDrag(window.SnapshotSurface) == !floating,
                "Desktop body dragging requires a modifier or an idle topmost body is draggable through pass-through.");

            native.ModifierDown = true;
            window.UpdateDragModifier();
            Require(!window.CurrentPresentation.ClickThrough && !window.CurrentPresentation.AllowActivation &&
                window.CurrentPresentation.Layer == normal.Layer,
                "Ctrl+Alt did not allow interaction without changing the normal layer or stealing focus.");
            Require(window.CanStartBodyDrag(window.SnapshotSurface), "An interactive widget body cannot begin a threshold drag.");
            foreach (var button in Descendants<Button>(window.SnapshotSurface))
            {
                Require(!window.CanStartBodyDrag(button), "A button was incorrectly treated as the start of a body drag.");
                if (button.Content is DependencyObject child)
                    Require(!window.CanStartBodyDrag(child), "A button's child bypassed the normal click routing exclusion.");
            }
            var grip = ById<Thumb>(window.SnapshotSurface, "WidgetResizeGrip");
            if (kind == DesktopWidgetKind.AudioSpectrum)
            {
                Require(grip.Visibility == Visibility.Collapsed, "The idle transparent skin exposed its resize chrome.");
                // Verify the grip's hit surface in its shown state; skin interaction visibility is checked separately.
                grip.Visibility = Visibility.Visible;
                Arrange(window.SnapshotSurface, window.Width, window.Height);
            }
            Require(!window.CanStartBodyDrag(grip),
                "The resize grip is intercepted by body dragging.");
            foreach (var point in new[] { new Point(3, 3), new Point(10, 3), new Point(3, 10) })
            {
                var position = grip.TranslatePoint(point, window.SnapshotSurface);
                var hit = VisualTreeHelper.HitTest(window.SnapshotSurface, position)?.VisualHit;
                Require(hit is not null && Ancestors(hit).Contains(grip) && !window.CanStartBodyDrag(hit),
                    "An empty point inside the resize grip bypassed its hit surface or began a body drag.");
            }
            native.ModifierDown = false;
            window.UpdateDragModifier();
            Require(!window.IsDragModifierActive && window.CurrentPresentation == normal,
                "Releasing Ctrl+Alt did not restore the widget's normal input behavior.");
            Require(controller.Items.Single() == item && saves == 0 && native.Applies == 0,
                "Transient presentation changed saved state or manipulated a real native window.");
        }
    }

    private static void CheckSettingsLifetime()
    {
        var scripts = new LuaWidgetScriptEngine();
        using var keySource = new HwndSource(new HwndSourceParameters("Nebula widget settings key fixture")
            { Width = 0, Height = 0, WindowStyle = 0 });
        foreach (var kind in Enum.GetValues<DesktopWidgetKind>())
        {
            var item = Item(kind);
            var fail = false;
            var saves = 0;
            var controller = new DesktopWidgetController([item], _ =>
            {
                if (fail) throw new IOException("fixture settings persistence failure");
                saves++; return Task.CompletedTask;
            }, scripts);
            var native = new Presentation { ModifierDown = true };
            using var window = new DesktopWidgetWindow(controller, item.Id, enableTimer: false,
                systemStatusSource: new NeverSource(), systemStatusScript: scripts, windowPresentation: native,
                audioSpectrumSource: new NeverAudioSource(), audioSpectrumScript: scripts,
                aiUsageSource: new NeverAiUsageSource(), aiUsageScript: scripts);
            window.UpdateDragModifier();
            window.SetSettingsOpen(true);
            Arrange(window.SnapshotSurface, window.Width, window.Height);
            var settings = new WidgetWindowPresentation(WidgetWindowLayer.Topmost, false, true);
            Require(window.CurrentPresentation == settings && window.Topmost,
                "Opening settings did not make the editor interactive and visible above normal windows.");
            Require(window.IsSettingsOpen && !window.CanStartBodyDrag(ById<TextBox>(window.SnapshotSurface, "WidgetTitle")),
                "Text editing can accidentally start a widget drag.");
            native.ModifierDown = false;
            window.UpdateDragModifier();
            typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [EventArgs.Empty]);
            Pump();
            Require(window.CurrentPresentation == settings && window.Topmost,
                "Releasing modifiers or moving focus closed settings or re-enabled click-through.");
            ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "未保存的名称";
            window.SetSettingsOpen(false);
            Require(window.CurrentPresentation == window.NormalPresentation && controller.Items.Single() == item && saves == 0,
                "Cancelling settings changed data or failed to restore the original layer and input behavior.");

            window.SetSettingsOpen(true);
            Arrange(window.SnapshotSurface, window.Width, window.Height);
            ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "保存后的名称";
            Complete(window.SaveSettingsAsync());
            Require(controller.Items.Single().Title == "保存后的名称" && saves == 1 &&
                controller.Items.Single().EndsAtUtc == item.EndsAtUtc &&
                window.CurrentPresentation == window.NormalPresentation,
                "Saving settings reset the timer or did not restore normal presentation.");

            fail = true;
            window.SetSettingsOpen(true);
            Arrange(window.SnapshotSurface, window.Width, window.Height);
            ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "失败时保留的草稿";
            Complete(window.SaveSettingsAsync());
            Require(window.CurrentPresentation == settings && saves == 1 &&
                ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text == "失败时保留的草稿",
                "A failed settings save released interaction or discarded the editable draft.");
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require(window.CurrentPresentation == window.NormalPresentation,
                "Esc did not close settings and restore the original input policy.");
            Require(!window.IsVisible && native.Applies == 0,
                "The settings verification showed a real widget or manipulated native window presentation.");
        }
    }

    private static void CheckLibraryAndTransparency()
    {
        var scripts = new LuaWidgetScriptEngine();
        var controller = new DesktopWidgetController([Item(DesktopWidgetKind.Timer), Item(DesktopWidgetKind.SystemStatus)],
            _ => Task.CompletedTask, scripts);
        using var library = new WidgetLibraryControl(controller);
        library.SetPanelActive(true);
        Arrange(library, 360, 500);
        Require(Descendants<Button>(library).Count() == 5 &&
            !Descendants<Button>(library).Any(button => AutomationProperties.GetAutomationId(button).StartsWith("WidgetAdjust", StringComparison.Ordinal)),
            "Widget management still exposes an adjustment action instead of component-owned controls.");
        using var timer = new DesktopWidgetWindow(controller, DesktopWidgetKind.Timer.ToString(), enableTimer: false,
            windowPresentation: new Presentation());
        using var status = new DesktopWidgetWindow(controller, DesktopWidgetKind.SystemStatus.ToString(), enableTimer: false,
            systemStatusSource: new NeverSource(), systemStatusScript: scripts, windowPresentation: new Presentation());
        var timerAlpha = ((SolidColorBrush)((Border)timer.SnapshotSurface).Background).Color.A;
        var statusAlpha = ((SolidColorBrush)((Border)status.SnapshotSurface).Background).Color.A;
        Require(statusAlpha > 0 && statusAlpha < timerAlpha,
            "The status background is not more transparent than the previous ordinary widget surface.");
        status.SetSettingsOpen(true);
        Require(((SolidColorBrush)((Border)status.SnapshotSurface).Background).Color.A > statusAlpha,
            "The status parameter editor lost its readable background.");
        status.SetSettingsOpen(false);
        Require(((SolidColorBrush)((Border)status.SnapshotSurface).Background).Color.A == statusAlpha,
            "Closing status settings did not restore its more transparent background.");
    }

    private static void CheckClosedHostRecovery()
    {
        var items = new[]
        {
            Item(DesktopWidgetKind.Date) with { Left = -1200, Top = 200, Scale = 1.25 },
            Item(DesktopWidgetKind.Timer)
        };
        var saves = 0;
        var controller = new DesktopWidgetController(items, _ => { saves++; return Task.CompletedTask; }, new LuaWidgetScriptEngine());
        var surfaces = new List<Surface>();
        using (var host = new WidgetDesktopHost(controller, id =>
            {
                var surface = new Surface(id); surfaces.Add(surface); return surface;
            }))
        {
            host.Start();
            Require(surfaces.Count == 0, "A suppressed host prematurely created a desktop surface.");
            host.SetSuppressed(false);
            var originalDate = surfaces.Single(surface => surface.Id == DesktopWidgetKind.Date.ToString());
            var timer = surfaces.Single(surface => surface.Id == DesktopWidgetKind.Timer.ToString());
            originalDate.IsClosed = true;
            host.SetSuppressed(false);
            var recoveredDate = surfaces.Last(surface => surface.Id == originalDate.Id);
            Require(surfaces.Count == 3 && originalDate.Disposed && !ReferenceEquals(originalDate, recoveredDate) &&
                recoveredDate.IsVisible && timer.IsVisible && !timer.Disposed,
                "A destroyed desktop host did not recreate only its own visible widget.");
            host.SetSuppressed(true);
            Require(surfaces.All(surface => !surface.IsVisible), "Suppression left a recovered widget visible.");
            timer.IsClosed = true;
            host.SetSuppressed(true);
            Require(surfaces.Count == 3 && timer.Disposed,
                "A suppressed host recreated a closed widget while the launcher or lock owned the screen.");
            host.SetSuppressed(false);
            Require(surfaces.Count == 4 && surfaces.Last().Id == timer.Id && surfaces.Last().IsVisible,
                "Restoring visibility did not recover the closed enabled widget.");
            Require(controller.Items.SequenceEqual(items) && saves == 0,
                "Desktop host recovery modified visibility choice, saved position, scale or timer state.");
        }
        Require(surfaces.All(surface => surface.Disposed && !surface.IsVisible), "Recovered desktop windows were retained after host disposal.");
    }

    private static void CheckFailedShowHostRecovery()
    {
        var item = Item(DesktopWidgetKind.Date); var saves = 0; var creations = 0;
        TaskCompletionSource? pendingSave = null;
        var controller = new DesktopWidgetController([item], _ => { saves++; return pendingSave?.Task ?? Task.CompletedTask; }, new LuaWidgetScriptEngine());
        var surface = new Surface(item.Id) { FailShows = 1 };
        using (var host = new WidgetDesktopHost(controller, _ => { creations++; return surface; }))
        {
            host.Start(); host.SetSuppressed(false);
            Require(creations == 1 && surface.Shows == 1 && !surface.IsVisible && !surface.IsClosed,
                "The fixture did not leave an initially failed Show hidden but available for retry.");
            host.RecoverDesktopWindows();
            Require(creations == 1 && surface.Shows == 2 && surface.IsVisible && controller.Items.Single() == item && saves == 0,
                "The recovery tick did not retry a failed first Show on the same enabled surface without saving data.");
            host.RecoverDesktopWindows();
            Require(surface.Shows == 2, "A healthy visible desktop surface was repeatedly shown by recovery.");
            host.SetSuppressed(true); surface.FailShows = 1;
            host.RecoverDesktopWindows();
            Require(!surface.IsVisible && surface.Shows == 2,
                "Recovery revived a hidden widget while the launcher or lock suppressed it.");
            host.SetSuppressed(false);
            Require(surface.Shows == 3 && !surface.IsVisible, "The retry-cancellation fixture did not fail Show a second time.");
            pendingSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var closing = controller.SetVisibleAsync(item.Id, false);
            Require(!closing.IsCompleted && controller.IsSaving && surface.Shows == 3 && !surface.IsVisible,
                $"A pre-save notification retried Show before the pending close could commit: completed={closing.IsCompleted}, saving={controller.IsSaving}, shows={surface.Shows}, visible={surface.IsVisible}.");
            host.RecoverDesktopWindows(); host.Reveal(DesktopWidgetKind.Date);
            host.SetSuppressed(true); host.SetSuppressed(false);
            Require(surface.Shows == 3 && !surface.IsVisible && creations == 1,
                $"Recovery/reveal reopened a failed surface while its close was saving: shows={surface.Shows}, visible={surface.IsVisible}, creations={creations}.");
            pendingSave.SetResult(); Complete(closing); pendingSave = null;
            host.RecoverDesktopWindows();
            Require(surface.Shows == 3 && !surface.IsVisible && creations == 1 && !controller.Items.Single().IsVisible,
                $"Recovery revived a widget the user had closed while its first display was unavailable: shows={surface.Shows}, visible={surface.IsVisible}, creations={creations}, savedVisible={controller.Items.Single().IsVisible}.");
            Complete(controller.SetKindEnabledAsync(DesktopWidgetKind.Date, true));
            Require(surface.Shows == 4 && surface.IsVisible, "Explicitly re-enabling a recovered widget did not restore it.");
            surface.IsClosed = true;
            Complete(controller.SetKindEnabledAsync(DesktopWidgetKind.Date, false));
            host.RecoverDesktopWindows();
            Require(surface.Disposed && creations == 1 && !surface.IsVisible,
                $"A closed surface was recreated after its module had been disabled: disposed={surface.Disposed}, creations={creations}, visible={surface.IsVisible}.");
        }
        var failedCreations = 0; var freshSaves = 0;
        var freshController = new DesktopWidgetController([item], _ => { freshSaves++; return Task.CompletedTask; }, new LuaWidgetScriptEngine());
        using var retryConstruction = new WidgetDesktopHost(freshController, id =>
        {
            if (failedCreations++ == 0) throw new InvalidOperationException("fixture first construction failure");
            return new Surface(id);
        });
        retryConstruction.Start(); retryConstruction.SetSuppressed(false); retryConstruction.RecoverDesktopWindows();
        Require(failedCreations == 2 && freshSaves == 0, "The recovery tick did not retry an enabled module whose construction failed before it entered the surface map, or wrote settings during recovery.");
        Complete(freshController.RemoveAsync(item.Id));
        retryConstruction.RecoverDesktopWindows();
        Require(failedCreations == 2 && freshSaves == 1, "Removing a failed/recovered module did not cancel further automatic construction.");
    }

    private static DesktopWidget Item(DesktopWidgetKind kind) => new()
    {
        Id = kind.ToString(), Kind = kind, Title = "展示组件",
        TargetDate = kind == DesktopWidgetKind.Date ? new DateOnly(2026, 11, 1) : null,
        EndsAtUtc = kind == DesktopWidgetKind.Timer ? DateTimeOffset.UtcNow.AddMinutes(10) : null
    };
    private sealed class NeverSource : ISystemStatusSource
    {
        public SystemStatusSnapshot Sample() => throw new InvalidOperationException("Off-screen presentation checks must not sample the host.");
        public void Reset() { }
    }
    private sealed class NeverAudioSource : IAudioSpectrumSource
    {
        public void SetActive(bool active) { if (active) throw new InvalidOperationException("Off-screen presentation checks must not capture audio."); }
        public AudioSpectrumSamples Read() => throw new InvalidOperationException("Off-screen presentation checks must not read audio.");
        public void Dispose() { }
    }
    private sealed class NeverAiUsageSource : IAiUsageSource
    {
        public Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Off-screen presentation checks must not query AI usage.");
        public void Dispose() { }
    }
    private sealed class Presentation : IWidgetWindowPresentation
    {
        public bool ModifierDown { get; set; }
        public int Applies { get; private set; }
        public void Apply(nint window, WidgetWindowPresentation presentation) => Applies++;
        public bool IsDragModifierDown() => ModifierDown;
    }
    private sealed class Surface(string id) : IWidgetDesktopSurface
    {
        public string Id { get; } = id;
        public bool IsVisible { get; private set; }
        public bool IsClosed { get; set; }
        public bool Disposed { get; private set; }
        public int Shows { get; private set; }
        public int FailShows { get; set; }
        public void Show()
        {
            Shows++;
            if (FailShows > 0) { FailShows--; throw new InvalidOperationException("fixture first show failure"); }
            IsVisible = true;
        }
        public void Hide() => IsVisible = false;
        public void Refresh() { }
        public void RecheckPosition() { }
        public void Dispose() { Disposed = true; IsClosed = true; IsVisible = false; }
    }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            yield return current;
    }
    private static void Arrange(FrameworkElement surface, double width, double height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static void Complete(Task task)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < timeout) Pump();
        Require(task.IsCompleted, "A widget fixture operation timed out."); task.GetAwaiter().GetResult();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
