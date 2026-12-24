using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class SystemStatusHistoryChartChecks
{
    internal static void Run(string output)
    {
        CheckTimeProjectionAndMissingValues();
        CheckPercentAndSharedNetworkAxes();
        CheckFloatingGraphs(output);
        Console.WriteLine("PASS: four resource-history graphs use a real 60-second axis, gaps/unknown values split paths, measured zero stays visible, percent axes and shared network scale are consistent, and scaled graphs/readouts remain inside the floating surface; off-screen fixtures only.");
    }

    private static void CheckTimeProjectionAndMissingValues()
    {
        var now = DateTimeOffset.UtcNow;
        var bounds = new Rect(10, 20, 120, 40);
        var points = new[]
        {
            Point(now.AddSeconds(-61), 80),
            Point(now.AddSeconds(-60), 0),
            Point(now.AddSeconds(-58), 50),
            new SystemStatusHistoryPoint(now.AddSeconds(-57), SystemStatusSnapshot.Empty),
            Point(now.AddSeconds(-56), 0),
            Point(now.AddSeconds(-53), 100),
            Point(now.AddSeconds(-49.9), 25),
            Point(now.AddSeconds(1), 75)
        };
        var segments = SystemStatusHistoryChart.Project(points, SystemStatusMetric.Cpu, now, 100, bounds);
        Require(segments.Count == 3 && segments[0].Count == 2 && segments[1].Count == 2 && segments[2].Count == 1,
            "Unknown readings, samples outside the window, or a greater-than-three-second gap do not split curves.");
        Require(Near(segments[0][0].X, bounds.Left) && Near(segments[0][1].X, bounds.Left + 4),
            "The resource chart distributes sample indices instead of their real timestamps.");
        Require(Near(segments[0][0].Y, bounds.Bottom) && Near(segments[1][0].Y, bounds.Bottom),
            "Measured zero was dropped or unavailable readings were substituted as zero.");
        Require(Near(segments[1][1].Y, bounds.Top), "CPU 100% does not reach the fixed percentage ceiling.");
        Require(SystemStatusHistoryChart.Project([new(now, SystemStatusSnapshot.Empty)], SystemStatusMetric.Cpu, now, 100, bounds).Count == 0,
            "An unknown resource sample draws a false zero.");
        var isolated = SystemStatusHistoryChart.Project([Point(now, 0)], SystemStatusMetric.Cpu, now, 100, bounds);
        Require(isolated.Count == 1 && isolated[0].Count == 1 && Near(isolated[0][0].X, bounds.Right),
            "A first measured sample is not right-aligned or cannot draw its initial point.");
        var reversed = SystemStatusHistoryChart.Project([Point(now.AddSeconds(-1), 50), Point(now.AddSeconds(-2), 50)], SystemStatusMetric.Cpu, now, 100, bounds);
        Require(reversed.Count == 2, "An out-of-order timestamp was connected backwards.");
    }

    private static void CheckPercentAndSharedNetworkAxes()
    {
        var now = DateTimeOffset.UtcNow;
        var bounds = new Rect(0, 0, 120, 40);
        var points = new[]
        {
            new SystemStatusHistoryPoint(now.AddSeconds(-2), new(0, 0, 100, 1024, 4096)),
            new SystemStatusHistoryPoint(now.AddSeconds(-1), new(100, 100, 100, 2048, 2048)),
            new SystemStatusHistoryPoint(now, new(101, 101, 100, -1, double.NaN))
        };
        foreach (var metric in new[] { SystemStatusMetric.Cpu, SystemStatusMetric.Memory })
        {
            var projected = SystemStatusHistoryChart.Project(points, metric, now, 100, bounds);
            Require(projected.Count == 1 && projected[0].Count == 2 && Near(projected[0][0].Y, bounds.Bottom) && Near(projected[0][1].Y, bounds.Top),
                "Percentage curves do not use 0–100% or accept invalid measurements: " + metric);
        }
        var history = new SystemStatusHistory();
        foreach (var point in points) history.Add(point.Snapshot, point.Timestamp);
        var view = history.Snapshot(now);
        Require(view.NetworkScaleBytesPerSecond == 4096, "The network scale does not include the greater upload/download window peak.");
        var up = SystemStatusHistoryChart.Project(view.Points, SystemStatusMetric.Upload, now, view.NetworkScaleBytesPerSecond, bounds);
        var down = SystemStatusHistoryChart.Project(view.Points, SystemStatusMetric.Download, now, view.NetworkScaleBytesPerSecond, bounds);
        Require(Near(up[0][0].Y, 30) && Near(down[0][0].Y, 0) && Near(up[0][1].Y, down[0][1].Y),
            "Upload and download do not share the same scale or an invalid rate draws a value.");
        history.Pause(now.AddMilliseconds(100));
        history.Add(new(50, 50, 100, 2048, 2048), now.AddMilliseconds(100));
        var paused = history.Snapshot(now.AddMilliseconds(100));
        Require(SystemStatusHistoryChart.Project(paused.Points, SystemStatusMetric.Memory, paused.End, 100, bounds).Count == 2,
            "A pause/restart is connected as a continuous memory trend.");
    }

    private static void CheckFloatingGraphs(string output)
    {
        var item = new DesktopWidget { Id = "history", Kind = DesktopWidgetKind.SystemStatus, Title = "系统状态" };
        var source = new NeverSource(); var scripts = new LuaWidgetScriptEngine(); var saves = 0;
        var controller = new DesktopWidgetController([item], _ => { saves++; return Task.CompletedTask; }, scripts);
        using var window = new DesktopWidgetWindow(controller, item.Id, enableTimer: false, source, scripts);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 60; index++)
        {
            var cpu = 50 + 42 * Math.Sin(index * .38);
            var memory = (ulong)((5.4 + .3 * Math.Sin(index * .1)) * (1UL << 30));
            var upload = index % 15 < 3 ? 1_800_000d : 30_000 + 15_000 * Math.Sin(index * .25);
            var download = index % 18 < 4 ? 4_500_000d : 120_000 + 60_000 * Math.Sin(index * .31);
            window.ApplySystemStatusSample(new(cpu, memory, 16UL << 30, upload, download), timestamp: now.AddSeconds(index - 59));
        }
        foreach (var (scale, suffix) in new[] { (1d, "default"), (.65, "small"), (1.7, "large") })
        {
            window.PreviewScale(scale); Arrange(window);
            Require(Near(window.Width, 360 * scale) && Near(window.Height, 270 * scale), "System history retained the old countdown height or lost its aspect ratio.");
            var charts = Descendants<SystemStatusHistoryChart>(window.SnapshotSurface).ToArray();
            Require(charts.Length == 4, "The resource widget does not expose four history charts.");
            foreach (var chart in charts)
            {
                var bounds = Bounds(chart, window.SnapshotSurface);
                Require(bounds.Width > 70 && bounds.Height >= 25 && Inside(bounds, new(0, 0, window.Width, window.Height)),
                    "A scaled resource chart is clipped or too small to show a trend.");
                foreach (var button in Descendants<Button>(window.SnapshotSurface))
                    Require(!Bounds(button, window.SnapshotSurface).IntersectsWith(bounds), "A window action overlaps a resource chart.");
            }
            foreach (var suffixId in new[] { "Cpu", "Memory", "Upload", "Download" })
            {
                var readout = ById<TextBlock>(window.SnapshotSurface, "SystemStatus" + suffixId);
                var chart = ById<SystemStatusHistoryChart>(window.SnapshotSurface, "SystemStatus" + suffixId + "History");
                Require(Inside(Bounds(readout, window.SnapshotSurface), new(0, 0, window.Width, window.Height)) &&
                    !Bounds(readout, window.SnapshotSurface).IntersectsWith(Bounds(chart, window.SnapshotSurface)),
                    "A resource readout overlaps its history or leaves the frame.");
            }
            var uploadScale = ById<TextBlock>(window.SnapshotSurface, "SystemStatusUploadScale").Text;
            var downloadScale = ById<TextBlock>(window.SnapshotSurface, "SystemStatusDownloadScale").Text;
            Require(uploadScale == downloadScale && uploadScale != "—" && uploadScale.Length > 0,
                "Network charts lack their shared Lua-formatted axis label.");
            Capture(window, Path.Combine(output, "widget-system-history-" + suffix + ".png"));
            Require(charts.All(chart => ContainsCurve(VisualTreeHelper.GetDrawing(chart))),
                "The four history surfaces rendered only their grid and no real measured curve.");
        }
        Require(saves == 0 && source.Reads == 0 && Near(window.CurrentScale, 1.7),
            "History refresh or resize preview persisted samples, read native counters or overwrote the current preview size.");
        window.PreviewScale(1);
        window.ApplySystemStatusSample(SystemStatusSnapshot.Empty, timestamp: DateTimeOffset.UtcNow);
        window.ApplySystemStatusSample(new(25, 8UL << 30, 16UL << 30, 0, 0), timestamp: DateTimeOffset.UtcNow);
        Capture(window, Path.Combine(output, "widget-system-history-gap.png"));
        Require(ById<TextBlock>(window.SnapshotSurface, "SystemStatusUpload").Text == "0 B/s", "A measured idle network is confused with a missing reading.");
        window.ApplySystemStatusSample(SystemStatusSnapshot.Empty, "fixture unavailable", timestamp: DateTimeOffset.UtcNow);
        Capture(window, Path.Combine(output, "widget-system-history-unavailable.png"));
        Require(ById<TextBlock>(window.SnapshotSurface, "SystemStatusCpu").Text == "—" &&
            ById<TextBlock>(window.SnapshotSurface, "SystemStatusError").Visibility == Visibility.Visible,
            "Missing current metrics fabricated a zero or hid the useful failure cause.");
    }

    private static SystemStatusHistoryPoint Point(DateTimeOffset timestamp, double cpu) => new(timestamp, new(cpu, 0, 100, 0, 0));
    private static bool ContainsCurve(Drawing? drawing) => drawing switch
    {
        GeometryDrawing { Geometry: StreamGeometry } => true,
        DrawingGroup group => group.Children.Any(ContainsCurve),
        _ => false
    };
    private static Rect Bounds(FrameworkElement element, Visual root) => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
    private static bool Inside(Rect inner, Rect outer) => inner.Left >= outer.Left - .5 && inner.Top >= outer.Top - .5 && inner.Right <= outer.Right + .5 && inner.Bottom <= outer.Bottom + .5;
    private static bool Near(double first, double second) => Math.Abs(first - second) < .01;
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T item) yield return item; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child; }
    private static void Arrange(DesktopWidgetWindow window) { window.SnapshotSurface.Measure(new(window.Width, window.Height)); window.SnapshotSurface.Arrange(new(0, 0, window.Width, window.Height)); window.SnapshotSurface.UpdateLayout(); }
    private static void Capture(DesktopWidgetWindow window, string path)
    {
        Arrange(window); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.Width), (int)Math.Ceiling(window.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window.SnapshotSurface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class NeverSource : ISystemStatusSource
    { public int Reads; public void Reset() { } public SystemStatusSnapshot Sample() { Reads++; throw new InvalidOperationException("History drawing must not sample real system counters."); } }
}
