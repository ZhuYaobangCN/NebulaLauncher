using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetInstrumentStyleChecks
{
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckFloatingSurfaces(output); CheckCompletion(output); CheckLibraryCards(output); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: countdown/status/ai-usage faces share clipped cut-corner surfaces, transparent desktop corners and matching hit bounds, restrained partial marks instead of a full bright perimeter, opaque readouts over translucent fills, scaled content bounds, completion/settings consistency and seven matching management cards; off-screen fixtures only.");
    }

    private static void CheckFloatingSurfaces(string output)
    {
        var scripts = new LuaWidgetScriptEngine();
        var items = new DesktopWidget[]
        {
            new() { Id = "timer", Title = "专注时刻", DurationSeconds = 1500, RemainingSeconds = 1500, EndsAtUtc = Now.AddMinutes(25) },
            new() { Id = "date", Kind = DesktopWidgetKind.Date, Title = "重要的一天", TargetDate = new(2026, 11, 1) },
            new() { Id = "status", Kind = DesktopWidgetKind.SystemStatus, Title = "系统状态" },
            new() { Id = "ai-usage", Kind = DesktopWidgetKind.AiUsage, Title = "AI 额度", AiUsage = new() }
        };
        foreach (var item in items)
        {
            var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, scripts, new Clock());
            using var window = new DesktopWidgetWindow(controller, item.Id, enableTimer: false, new NeverSource(), scripts,
                aiUsageSource: new NeverAiUsageSource(), aiUsageScript: scripts);
            if (item.Kind == DesktopWidgetKind.AiUsage)
                window.ApplyAiUsageSample(new(
                    new(AiProviderState.Available, "Google AI Pro", .82, Now.AddHours(3), .64, Now.AddDays(4), 42, null),
                    new(AiProviderState.Available, true, "CNY", 110.50m, 10.50m, 100.00m, null), Now));
            if (item.Kind == DesktopWidgetKind.SystemStatus)
            {
                var now = DateTimeOffset.UtcNow;
                for (var index = 0; index < 60; index++)
                    window.ApplySystemStatusSample(new(45 + 35 * Math.Sin(index * .28), (ulong)((5.5 + .2 * Math.Sin(index * .09)) * (1UL << 30)),
                        16UL << 30, index % 12 < 2 ? 1_600_000 : 40_000, index % 17 < 4 ? 4_100_000 : 140_000), timestamp: now.AddSeconds(index - 59));
            }
            foreach (var (scale, suffix) in new[] { (1d, "default"), (.65, "small"), (1.7, "large") })
            {
                window.PreviewScale(scale); Arrange(window.SnapshotSurface, window.Width, window.Height);
                var frame = window.SnapshotSurface as WidgetFrame ?? throw new InvalidOperationException("A desktop widget retained its old rounded shell.");
                CheckShapeAndPixels(frame);
                CheckContentBounds(window.SnapshotSurface);
                Capture(window.SnapshotSurface, Path.Combine(output, "widget-instrument-" + item.Id + "-" + suffix + ".png"));
                if (item.Kind == DesktopWidgetKind.Timer && scale == 1)
                    CaptureComposition(window.SnapshotSurface, Color.FromRgb(225, 230, 234), Path.Combine(output, "widget-instrument-timer-light.png"));
            }
            window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
            CheckShapeAndPixels((WidgetFrame)window.SnapshotSurface);
            foreach (var id in new[] { "WidgetSave", "WidgetCancel" })
            {
                var action = ById<Button>(window.SnapshotSurface, id);
                Require(Inside(Bounds(action, window.SnapshotSurface), new Rect(window.SnapshotSurface.RenderSize)) && action.ActualHeight >= 24,
                    "Widget-owned settings lost a reachable action: " + id);
            }
            Capture(window.SnapshotSurface, Path.Combine(output, "widget-instrument-" + item.Id + "-settings.png"));
            window.SetSettingsOpen(false); Arrange(window.SnapshotSurface, window.Width, window.Height);
            CheckShapeAndPixels((WidgetFrame)window.SnapshotSurface);
        }
    }

    private static void CheckCompletion(string output)
    {
        var item = new DesktopWidget { Id = "complete", Title = "专注时刻", EndsAtUtc = Now.AddSeconds(-1) };
        var controller = new DesktopWidgetController([item], _ => Task.CompletedTask, new LuaWidgetScriptEngine(), new Clock());
        using var window = new DesktopWidgetWindow(controller, item.Id, enableTimer: false);
        Arrange(window.SnapshotSurface, window.Width, window.Height);
        var frame = (WidgetFrame)window.SnapshotSurface;
        Require(frame.IsComplete, "A completed timer lost its instrument status feedback.");
        CheckShapeAndPixels(frame); CheckContentBounds(frame);
        Capture(frame, Path.Combine(output, "widget-instrument-timer-complete.png"));
    }

    private static void CheckShapeAndPixels(WidgetFrame frame)
    {
        var width = frame.ActualWidth; var height = frame.ActualHeight;
        Require(frame.Background is SolidColorBrush { Color.A: > 0 and < 255 }, "Instrument surfaces no longer use a uniform translucent fill.");
        Require(!frame.OutlineGeometry.FillContains(new Point(1, 1)) && !frame.OutlineGeometry.FillContains(new Point(width - 1, height - 1)) &&
            frame.OutlineGeometry.FillContains(new Point(width - 2, 1)) && frame.OutlineGeometry.FillContains(new Point(1, height - 2)),
            "The widget has rounded/all-cut corners rather than two small opposite straight cuts.");
        Require(frame.Clip is { } clip && !clip.FillContains(new Point(1, 1)) && clip.FillContains(new Point(width / 2, 5)),
            "The shell shape does not clip its contents at the same corners.");
        Require(VisualTreeHelper.HitTest(frame, new Point(1, 1)) is null && VisualTreeHelper.HitTest(frame, new Point(width / 2, 5)) is not null,
            "A transparent cut corner still intercepts input, or a visible edge cannot receive it.");
        var image = Render(frame);
        Require(Pixel(image, 0, 0).A == 0 && Pixel(image, image.PixelWidth - 1, image.PixelHeight - 1).A == 0,
            "The cut corners still paint over the desktop.");
        var mid = image.PixelWidth / 2;
        var edge = Pixel(image, mid, 0); var interior = Pixel(image, mid, 6);
        Require(edge.A is > 0 and < 255 && Math.Abs(edge.A - interior.A) <= 3 &&
            Math.Abs(edge.R - interior.R) <= 3 && Math.Abs(edge.G - interior.G) <= 3 && Math.Abs(edge.B - interior.B) <= 3,
            "A complete bright perimeter remains across the instrument's quiet edge.");
    }

    private static void CheckContentBounds(FrameworkElement surface)
    {
        var region = new Rect(surface.RenderSize);
        var buttons = Descendants<Button>(surface).Where(LocallyVisible).ToArray();
        foreach (var button in buttons)
            Require(Inside(Bounds(button, surface), region) && Bounds(button, surface).Width >= 12 && Bounds(button, surface).Height >= 12,
                "An instrument action is clipped or has lost its hit area.");
        var readoutIds = new[] { "WidgetTimeValue", "WidgetDateValue", "SystemStatusCpu", "SystemStatusMemory", "SystemStatusUpload", "SystemStatusDownload", "AiUsageGeminiPrimary", "AiUsageDeepSeekPrimary" };
        foreach (var readout in Descendants<TextBlock>(surface).Where(block => readoutIds.Contains(AutomationProperties.GetAutomationId(block)) && LocallyVisible(block)))
        {
            var bounds = Bounds(readout, surface);
            Require(Inside(bounds, region) && bounds.Width > 0 && bounds.Height > 0 && readout.Foreground is SolidColorBrush { Color.A: 255 },
                "An instrument readout is clipped or was faded with its background.");
            for (DependencyObject? node = readout; node is UIElement element && !ReferenceEquals(node, surface); node = VisualTreeHelper.GetParent(node))
                Require(element.Opacity == 1, "A widget content ancestor reduces text opacity instead of only its fill.");
            Require(buttons.All(button => !Bounds(button, surface).IntersectsWith(bounds)), "An instrument action overlaps the resource/time value.");
        }
        foreach (var chart in Descendants<SystemStatusHistoryChart>(surface))
            Require(Inside(Bounds(chart, surface), region) && buttons.All(button => !Bounds(button, surface).IntersectsWith(Bounds(chart, surface))),
                "A resource curve is clipped or overlapped by controls.");
    }

    private static void CheckLibraryCards(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        var window = new MainWindow(model, new NeverMove(), animationsEnabled: false);
        try
        {
            window.ConfigureWidgets(new DesktopWidgetController([], _ => Task.CompletedTask, new LuaWidgetScriptEngine()));
            model.Open(); Require(model.OpenWidgetLibrary(), "Instrument library fixture did not open.");
            foreach (var (width, height, suffix) in new[] { (1280, 800, "default"), (640, 480, "compact") })
            {
                Arrange(window.SnapshotSurface, width, height);
                foreach (var id in new[] { "Timer", "Date", "SystemStatus", "AudioSpectrum", "AiUsage", "ScreenFlip", "ScreenLock" })
                {
                    var card = ById<WidgetFrame>(window.SnapshotSurface, "WidgetCard" + id);
                    Require(!card.OutlineGeometry.FillContains(new Point(1, 1)) && card.OutlineGeometry.FillContains(new Point(card.ActualWidth - 2, 1)),
                        "Widget management retained a rounded card: " + id);
                    foreach (var prefix in new[] { "WidgetShortcut", "WidgetToggle" })
                    {
                        var action = ById<Button>(card, prefix + id); action.BringIntoView(); Pump(); window.SnapshotSurface.UpdateLayout();
                        Require(Inside(Bounds(action, card), new Rect(card.RenderSize)) && action.ActualHeight >= 24,
                            "A styled management action cannot be reached: " + prefix + id);
                    }
                }
                Capture(window.SnapshotSurface, Path.Combine(output, "widget-instrument-library-" + suffix + ".png"));
            }
        }
        finally { window.Quit(); }
    }

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc; }
    private sealed class NeverSource : ISystemStatusSource { public void Reset() { } public SystemStatusSnapshot Sample() => throw new InvalidOperationException("Style verification must not read real counters."); }
    private sealed class NeverAiUsageSource : IAiUsageSource { public Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Style verification must not query AI usage."); public void Dispose() { } }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Style verification must not launch applications."); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Style verification must not move the cursor."); }
    private static bool LocallyVisible(FrameworkElement element)
    { for (DependencyObject? node = element; node is UIElement visual; node = VisualTreeHelper.GetParent(node)) if (visual.Visibility != Visibility.Visible) return false; return true; }
    private static Rect Bounds(FrameworkElement element, Visual root) => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
    private static bool Inside(Rect inner, Rect outer) => inner.Left >= -.5 && inner.Top >= -.5 && inner.Right <= outer.Right + .5 && inner.Bottom <= outer.Bottom + .5;
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T item) yield return item; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child; }
    private static void Arrange(FrameworkElement surface, double width, double height)
    { surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static RenderTargetBitmap Render(FrameworkElement surface)
    { var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface); return bitmap; }
    private static Color Pixel(BitmapSource image, int x, int y)
    { var data = new byte[4]; image.CopyPixels(new Int32Rect(x, y, 1, 1), data, 4, 0); return Color.FromArgb(data[3], data[2], data[1], data[0]); }
    private static void Capture(FrameworkElement surface, string path) => Save(Render(surface), path);
    private static void Save(BitmapSource image, string path)
    { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var stream = File.Create(path); encoder.Save(stream); }
    private static void CaptureComposition(FrameworkElement surface, Color backdrop, string path)
    {
        var image = Render(surface); var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) { var bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight); drawing.DrawRectangle(new SolidColorBrush(backdrop), null, bounds); drawing.DrawImage(image, bounds); }
        var result = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32); result.Render(visual); Save(result, path);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
