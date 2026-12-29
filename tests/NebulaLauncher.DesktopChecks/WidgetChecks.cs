using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetChecks
{
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);

    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckLibraryAndScene(output);
            CheckPendingToggle();
            CheckFloatingSettingsAndScale(output);
            CheckVisualStates(output);
            CheckHostSuppression();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: unified widget switches, scene input isolation, component-owned settings, proportional resize persistence and failure rollback, lightweight readouts across sizes/states and transparent desktop composition, duplicate-safe host cleanup; off-screen rendering and fixtures only.");
    }

    private static void CheckLibraryAndScene(string output)
    {
        var controller = Controller();
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        var window = new MainWindow(model, new NeverMove(), animationsEnabled: false);
        using var keySource = new HwndSource(new HwndSourceParameters("Nebula widget key fixture") { Width = 0, Height = 0, WindowStyle = 0 });
        try
        {
            window.ConfigureWidgets(controller);
            model.Open(); Require(model.SearchInitial('S'), "Widget fixture search could not open.");
            var selection = model.KeyboardTileId;
            Arrange(window.SnapshotSurface, 1280, 800);
            var widgetsButton = (Button)window.FindName("WidgetsButton");
            var settingsButton = (Button)window.FindName("SettingsButton");
            Require(widgetsButton.TranslatePoint(new(), window.SnapshotSurface).X < settingsButton.TranslatePoint(new(), window.SnapshotSurface).X,
                "Widget entry is not beside settings.");
            Click(widgetsButton);
            Require(model.IsWidgetLibraryOpen && !model.IsSceneInteractive && !model.IsSettingsOpen, "Widget library did not own input independently of settings.");
            var library = (WidgetLibraryControl)((ContentControl)window.FindName("WidgetLibraryContent")).Content;
            Arrange(window.SnapshotSurface, 1280, 800);
            Require(!Descendants<TextBox>(library).Any() && !Descendants<DatePicker>(library).Any() && !Descendants<ComboBox>(library).Any(),
                "Widget overview still contains parameter editors.");
            Require(Descendants<Button>(library).Count() == 16 && Equals(ById<Button>(library, "WidgetToggleTimer").Content, "启用") &&
                Equals(ById<Button>(library, "WidgetToggleDate").Content, "启用") &&
                Equals(ById<Button>(library, "WidgetToggleSystemStatus").Content, "启用") &&
                Equals(ById<Button>(library, "WidgetToggleAudioSpectrum").Content, "启用") &&
                Equals(ById<Button>(library, "WidgetToggleAiUsage").Content, "启用") &&
                Equals(ById<Button>(library, "WidgetToggleNetworkRules").Content, "关闭") &&
                Equals(ById<Button>(library, "WidgetToggleInputMethodRules").Content, "关闭") &&
                Equals(ById<Button>(library, "WidgetToggleScreenFlip").Content, "关闭") &&
                Equals(ById<Button>(library, "WidgetToggleScreenLock").Content, "关闭"), "Component overview does not expose nine module switches and seven independent shortcut entries.");
            library.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.T) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require(model.Session.SearchInitial == 'S' && model.KeyboardTileId == selection, "Widget panel input changed the launcher query.");
            Click(ById<Button>(library, "WidgetToggleTimer"));
            Until(() => controller.Items.Count == 1 && !controller.IsSaving, "Enabling a timer did not finish.");
            var timer = controller.ModuleItem(DesktopWidgetKind.Timer)!;
            Require(timer.IsVisible && timer.EndsAtUtc is null && timer.DurationSeconds == 1500,
                "First enabling a module must expose a configurable paused timer.");
            Click(ById<Button>(library, "WidgetToggleTimer"));
            Until(() => !controller.ModuleItem(DesktopWidgetKind.Timer)!.IsVisible, "Disabling the module did not save.");
            Click(ById<Button>(library, "WidgetToggleTimer"));
            Until(() => controller.ModuleItem(DesktopWidgetKind.Timer)!.IsVisible, "Re-enabling the module did not save.");
            Require(controller.Items.Count == 1 && controller.Items[0].Id == timer.Id, "Module toggle recreated its instance or discarded its parameters.");
            Click(ById<Button>(library, "WidgetToggleDate"));
            Until(() => controller.Items.Count == 2, "Date module enabling did not finish.");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "widgets-library.png"));
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "widgets-library-compact.png"));
            var panel = (Border)window.FindName("WidgetLibraryPanel");
            var panelBounds = Bounds(panel, window.SnapshotSurface);
            Require(panelBounds.Top >= 0 && panelBounds.Bottom <= 480.5, "Compact widget panel leaves the viewport.");
            foreach (var toggle in Descendants<Button>(library))
            {
                toggle.BringIntoView(); Pump(); window.SnapshotSurface.UpdateLayout();
                var buttonBounds = Bounds(toggle, window.SnapshotSurface);
                Require(buttonBounds.Width > 0 && buttonBounds.Height >= 24 && buttonBounds.Top >= panelBounds.Top && buttonBounds.Bottom <= panelBounds.Bottom,
                    "A module switch cannot be reached in the compact panel.");
            }
            library.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require(!model.IsWidgetLibraryOpen && model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == 'S' && model.KeyboardTileId == selection,
                "Esc did not close only the widget panel and restore search context.");
            Require(model.SearchInitial('S'), "Search did not recover after the widget panel closed.");
        }
        finally { window.Quit(); }
    }

    private static void CheckPendingToggle()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new DesktopWidgetController([], _ => pending.Task, new LuaWidgetScriptEngine(), new Clock());
        using var library = new WidgetLibraryControl(controller);
        library.SetPanelActive(true); Arrange(library, 600, 300);
        Click(ById<Button>(library, "WidgetToggleTimer"));
        Require(controller.IsSaving && Descendants<Button>(library).All(button => !button.IsEnabled), "Pending module changes allow conflicting toggles.");
        library.SetPanelActive(false); library.SetPanelActive(true);
        pending.SetResult(); Until(() => !controller.IsSaving, "Pending module save did not finish after the panel reopened.");
        Require(Equals(ById<Button>(library, "WidgetToggleTimer").Content, "关闭") && Descendants<Button>(library).All(button => button.IsEnabled),
            "Reopened module panel did not reflect committed state and release busy controls.");
    }

    private static void CheckFloatingSettingsAndScale(string output)
    {
        var longTimer = new DesktopWidget { Id = "timer", Title = "一周倒计时", DurationSeconds = 604800, RemainingSeconds = 604800, EndsAtUtc = Now.AddDays(7) };
        var date = new DesktopWidget { Id = "date", Kind = DesktopWidgetKind.Date, Title = "下一次旅行", TargetDate = new(2026, 11, 1) };
        var controller = Controller([longTimer, date]);
        using var timerWindow = new DesktopWidgetWindow(controller, "timer", enableTimer: false);
        using var dateWindow = new DesktopWidgetWindow(controller, "date", enableTimer: false);
        Require(timerWindow.Topmost && dateWindow.Topmost,
            "Duration and date countdowns must retain their floating layer above ordinary application windows.");
        foreach (var window in new[] { timerWindow, dateWindow })
            Require(!window.ShowInTaskbar && !window.ShowActivated && window.Owner is null && window.AllowsTransparency,
                "Floating widgets must remain independent and avoid activating or adding taskbar entries.");
        CaptureWindow(timerWindow, Path.Combine(output, "widget-timer.png"));
        CaptureWindow(dateWindow, Path.Combine(output, "widget-date.png"));
        var timeValue = ById<TextBlock>(timerWindow.SnapshotSurface, "WidgetTimeValue");
        Require(timeValue.Text == "168:00:00" && LocallyVisible(timeValue),
            "Long timer presentation lost its complete visible time value.");
        Require(ReadoutText(ById<TextBlock>(dateWindow.SnapshotSurface, "WidgetDateValue")) == "7 天", "Date widget did not use calendar-day Lua output.");
        CheckReadoutBounds(timerWindow, "WidgetTimeValue");
        CheckReadoutBounds(dateWindow, "WidgetDateValue");
        Require(ById<Thumb>(timerWindow.SnapshotSurface, "WidgetResizeGrip") is not null, "Widget does not expose its resize grip.");
        var originalScale = controller.Items[0].Scale;
        timerWindow.PreviewScale(0.65); Require(controller.Items[0].Scale == originalScale, "Resize preview wrote settings before completion.");
        Complete(timerWindow.CommitResizeAsync(0.65));
        Require(controller.Items[0].Scale == 0.65 && Math.Abs(timerWindow.Width / timerWindow.Height - DesktopWidgetWindow.BaseWidth / DesktopWidgetWindow.BaseHeight) < 0.01,
            "Small resize did not persist a proportional widget size.");
        CaptureWindow(timerWindow, Path.Combine(output, "widget-timer-small.png"));
        CheckReadoutBounds(timerWindow, "WidgetTimeValue");
        Complete(timerWindow.CommitResizeAsync(1.7));
        CaptureWindow(timerWindow, Path.Combine(output, "widget-timer-large.png"));
        CheckReadoutBounds(timerWindow, "WidgetTimeValue");
        Require(controller.Items[0].Scale == 1.7 && timerWindow.Width > 500, "Larger size did not apply to the displayed widget.");

        timerWindow.SetSettingsOpen(true); ArrangeWindow(timerWindow);
        ById<TextBox>(timerWindow.SnapshotSurface, "WidgetTitle").Text = "新的计时名称";
        Complete(timerWindow.SaveSettingsAsync());
        Until(() => controller.Items[0].Title == "新的计时名称", "Widget-owned timer settings did not save.");
        Require(controller.Items[0].EndsAtUtc == longTimer.EndsAtUtc && controller.Items[0].Scale == 1.7,
            "Changing a title reset the active deadline or widget size.");
        timerWindow.SetSettingsOpen(true); ArrangeWindow(timerWindow);
        ById<TextBox>(timerWindow.SnapshotSurface, "WidgetHours").Text = "0";
        ById<TextBox>(timerWindow.SnapshotSurface, "WidgetMinutes").Text = "10";
        ById<TextBox>(timerWindow.SnapshotSurface, "WidgetSeconds").Text = "0";
        CaptureWindow(timerWindow, Path.Combine(output, "widget-timer-settings.png"));
        Complete(timerWindow.SaveSettingsAsync());
        Until(() => controller.Items[0].DurationSeconds == 600, "Widget-owned duration settings did not save.");
        Require(controller.Items[0].EndsAtUtc is null && controller.Items[0].RemainingSeconds == 600,
            "Changing duration did not reset and pause the timer.");
        dateWindow.SetSettingsOpen(true); ArrangeWindow(dateWindow);
        ById<DatePicker>(dateWindow.SnapshotSurface, "WidgetDate").Text = new DateTime(2026, 12, 1).ToString("d", CultureInfo.CurrentCulture);
        CaptureWindow(dateWindow, Path.Combine(output, "widget-date-settings.png"));
        Complete(dateWindow.SaveSettingsAsync());
        Until(() => controller.Items[1].TargetDate == new DateOnly(2026, 12, 1), "Widget-owned target date did not save.");
        dateWindow.SetSettingsOpen(true); ArrangeWindow(dateWindow);
        ById<TextBox>(dateWindow.SnapshotSurface, "WidgetTitle").Text = "取消的草稿";
        dateWindow.SetSettingsOpen(false);
        Require(controller.Items[1].Title == date.Title, "Cancelling component settings committed the draft.");

        var fail = false;
        var failedController = new DesktopWidgetController([longTimer], _ => fail ? throw new IOException("fixture resize failure") : Task.CompletedTask,
            new LuaWidgetScriptEngine(), new Clock());
        using var failedWindow = new DesktopWidgetWindow(failedController, "timer", enableTimer: false);
        var oldWidth = failedWindow.Width; fail = true;
        failedWindow.PreviewScale(2); Complete(failedWindow.CommitResizeAsync(2));
        Require(failedController.Items[0].Scale == 1 && Math.Abs(failedWindow.Width - oldWidth) < 0.1,
            "Failed resize did not restore committed size.");
        ArrangeWindow(failedWindow);
        var errorStatus = ById<TextBlock>(failedWindow.SnapshotSurface, "WidgetStatus");
        Require(LocallyVisible(errorStatus) && errorStatus.Text.Contains("fixture resize failure", StringComparison.Ordinal) &&
            Equals(errorStatus.ToolTip, errorStatus.Text), "A resize failure lost its visible message or complete tooltip.");
        foreach (var id in new[] { "WidgetTimerToggle", "WidgetReset" })
        {
            var action = ById<Button>(failedWindow.SnapshotSurface, id);
            Require(LocallyVisible(action) && action.IsEnabled, "A widget error hides or disables its timer recovery controls.");
        }
        CaptureWindow(failedWindow, Path.Combine(output, "widget-timer-error.png"));
        var clamp = DesktopWidgetWindow.ClampPosition(-1200, 900, 340, 230, new(-1000, 0, 1000, 800));
        Require(clamp == new Point(-1000, 570), "Saved positions outside a monitor's work area are not recoverable.");
    }

    private static void CheckVisualStates(string output)
    {
        var timer = new DesktopWidget { Id = "visual-timer", Title = "专注时刻", DurationSeconds = 1500, RemainingSeconds = 1500, EndsAtUtc = Now.AddMinutes(25) };
        var states = new[]
        {
            ("running", timer, "00:25:00"),
            ("paused", timer with { EndsAtUtc = null, RemainingSeconds = 900 }, "00:15:00"),
            ("complete", timer with { EndsAtUtc = Now.AddSeconds(-1) }, "00:00:00")
        };
        foreach (var (name, item, expected) in states)
        {
            using var window = new DesktopWidgetWindow(Controller([item]), item.Id, enableTimer: false);
            CaptureWindow(window, Path.Combine(output, "widget-timer-" + name + ".png"));
            Require(ById<TextBlock>(window.SnapshotSurface, "WidgetTimeValue").Text == expected,
                "Timer state did not retain its Lua-projected value.");
            CheckReadoutBounds(window, "WidgetTimeValue");
            if (name == "running")
            {
                CaptureComposition(window, Color.FromRgb(13, 19, 30), Path.Combine(output, "widget-timer-on-dark.png"));
                CaptureComposition(window, Color.FromRgb(233, 236, 239), Path.Combine(output, "widget-timer-on-light.png"));
                CaptureComposition(window, Color.FromRgb(87, 72, 113), Path.Combine(output, "widget-timer-on-color.png"));
                CheckPartialTransparency(window);
            }
        }
        foreach (var (name, date, expected) in new[]
        {
            ("today", new DateOnly(2026, 10, 25), "今天"),
            ("past", new DateOnly(2026, 10, 21), "4 天")
        })
        {
            var item = new DesktopWidget { Id = "visual-date", Kind = DesktopWidgetKind.Date, Title = "重要的一天", TargetDate = date };
            using var window = new DesktopWidgetWindow(Controller([item]), item.Id, enableTimer: false);
            CaptureWindow(window, Path.Combine(output, "widget-date-" + name + ".png"));
            Require(ReadoutText(ById<TextBlock>(window.SnapshotSurface, "WidgetDateValue")) == expected,
                "Today or past-date presentation changed calendar output.");
            CheckReadoutBounds(window, "WidgetDateValue");
        }
    }

    private static string ReadoutText(TextBlock text) => string.Join(" ",
        new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void CheckReadoutBounds(DesktopWidgetWindow window, string valueId)
    {
        ArrangeWindow(window);
        var surface = window.SnapshotSurface;
        var region = new Rect(surface.RenderSize);
        var readout = ById<TextBlock>(surface, valueId);
        var valueBounds = Bounds(readout, surface);
        Require(LocallyVisible(readout) && valueBounds.Width > 0 && valueBounds.Height > 0 &&
            valueBounds.Left >= -0.5 && valueBounds.Top >= -0.5 && valueBounds.Right <= region.Right + 0.5 && valueBounds.Bottom <= region.Bottom + 0.5,
            "A scaled countdown readout leaves or is clipped by the widget frame.");
        var actions = Descendants<Button>(surface).Where(button => LocallyVisible(button) &&
            AutomationProperties.GetAutomationId(button) is "WidgetSettings" or "WidgetClose" or "WidgetTimerToggle" or "WidgetReset").ToArray();
        foreach (var action in actions)
        {
            var bounds = Bounds(action, surface);
            Require(bounds.Width >= 12 && bounds.Height >= 12 && bounds.Left >= -0.5 && bounds.Top >= -0.5 &&
                bounds.Right <= region.Right + 0.5 && bounds.Bottom <= region.Bottom + 0.5 && !bounds.IntersectsWith(valueBounds),
                "A scaled widget action is clipped, too small or overlaps its readout.");
        }
        var settings = ById<Button>(surface, "WidgetSettings");
        var close = ById<Button>(surface, "WidgetClose");
        Require(!Bounds(settings, surface).IntersectsWith(Bounds(close, surface)), "Settings and close actions overlap at a supported size.");
    }

    private static void CheckPartialTransparency(DesktopWidgetWindow window)
    {
        var image = RenderWindow(window);
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        var partial = 0;
        for (var offset = 3; offset < pixels.Length; offset += 4) if (pixels[offset] is > 0 and < 255) partial++;
        Require(partial > image.PixelWidth * image.PixelHeight / 4,
            "The widget's main surface no longer composes translucently with the desktop.");
    }

    private static void CaptureComposition(DesktopWidgetWindow window, Color backdrop, string path)
    {
        var image = RenderWindow(window);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
            drawing.DrawRectangle(new SolidColorBrush(backdrop), null, bounds);
            drawing.DrawImage(image, bounds);
        }
        var composite = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        composite.Render(visual);
        SaveImage(composite, path);
    }

    private static RenderTargetBitmap RenderWindow(DesktopWidgetWindow window)
    {
        ArrangeWindow(window);
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.Width), (int)Math.Ceiling(window.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(window.SnapshotSurface);
        return image;
    }

    private static void SaveImage(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path); encoder.Save(file);
    }

    private static void CheckHostSuppression()
    {
        var controller = Controller([new() { Id = "timer", Title = "测试" }, new() { Id = "duplicate", Title = "旧计时" },
            new() { Id = "date", Kind = DesktopWidgetKind.Date, Title = "日期", TargetDate = new(2026, 11, 1) }]);
        var surfaces = new Dictionary<string, Surface>();
        using (var host = new WidgetDesktopHost(controller, id => surfaces[id] = new Surface()))
        {
            host.Start(); Require(surfaces.Count == 0, "Suppressed host created desktop windows before showing them.");
            host.SetSuppressed(false);
            Require(surfaces.Count == 2 && surfaces.Values.All(surface => surface.IsVisible), "Host created duplicate modules or failed to restore widgets.");
            host.SetSuppressed(true);
            Require(surfaces.Values.All(surface => !surface.IsVisible) && controller.Items.All(item => item.IsVisible), "Temporary suppression changed saved visibility.");
            Complete(controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false)); host.SetSuppressed(false);
            Require(!surfaces["timer"].IsVisible && surfaces["date"].IsVisible, "Disabled module reappeared after suppression.");
            Require(controller.Items.Count == 3, "Module projection deleted older duplicate data.");
            Complete(controller.RemoveAsync("date")); Require(surfaces["date"].Disposed, "Removed widget window was retained.");
        }
        Require(surfaces.Values.All(surface => surface.Disposed), "Host did not release remaining windows on exit.");
        using var failing = new WidgetDesktopHost(Controller([new() { Id = "error", Title = "测试" }]), _ => throw new InvalidOperationException("fixture window failure"));
        var failures = 0; failing.Failed += _ => failures++;
        failing.Start(); failing.SetSuppressed(false); Pump(); failing.SetSuppressed(false); Pump();
        Require(failures == 1, "Host window failure was swallowed or repeatedly reported.");
    }

    private static DesktopWidgetController Controller(IReadOnlyList<DesktopWidget>? items = null) => new(items ?? [], _ => Task.CompletedTask, new LuaWidgetScriptEngine(), new Clock());
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc; }
    private sealed class Surface : IWidgetDesktopSurface
    {
        public bool IsVisible { get; private set; }
        public bool Disposed { get; private set; }
        public void Show() => IsVisible = true;
        public void Hide() => IsVisible = false;
        public void Refresh() { }
        public void RecheckPosition() { }
        public void Dispose() { Disposed = true; IsVisible = false; }
    }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Widget checks must not launch applications."); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Widget checks must not move the cursor."); }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Until(Func<bool> condition, string message)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < timeout) { Pump(); Thread.Sleep(1); }
        Require(condition(), message); Pump();
    }
    private static void Complete(Task task) { Until(() => task.IsCompleted, "Widget fixture task timed out."); task.GetAwaiter().GetResult(); }
    private static Rect Bounds(FrameworkElement element, FrameworkElement surface) => element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
    private static bool LocallyVisible(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null && current is not Window; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }
    private static void ArrangeWindow(DesktopWidgetWindow window) => Arrange(window.SnapshotSurface, (int)Math.Ceiling(window.Width), (int)Math.Ceiling(window.Height));
    private static void CaptureWindow(DesktopWidgetWindow window, string path) => Capture(window.SnapshotSurface, (int)Math.Ceiling(window.Width), (int)Math.Ceiling(window.Height), path);
    private static void Arrange(FrameworkElement surface, int width, int height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); encoder.Save(file);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
