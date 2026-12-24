using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class SystemStatusWidgetChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckSurface(output); CheckSamplingLifecycle(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: system status four-metric display, component-owned name/size, unknown and failed reads, background sampling isolation, stale visibility completions and stop/dispose; off-screen and fixtures only.");
    }

    private static void CheckSurface(string output)
    {
        var widget = new DesktopWidget { Id = "status", Kind = DesktopWidgetKind.SystemStatus, Title = "系统状态" };
        var saves = 0;
        var engine = new LuaWidgetScriptEngine();
        var controller = new DesktopWidgetController([widget], _ => { saves++; return Task.CompletedTask; }, engine);
        var formatter = new FixtureFormatter(); var source = new NeverSample();
        using var window = new DesktopWidgetWindow(controller, widget.Id, enableTimer: false, source, formatter);
        Require(!window.ShowActivated && !window.ShowInTaskbar && !window.Topmost,
            "Status surface must remain on the desktop layer without activating or adding a taskbar entry.");
        foreach (var scale in new[] { 1d, .65, 1.7 })
        {
            window.PreviewScale(scale); Arrange(window);
            foreach (var (id, expected) in new[] { ("SystemStatusCpu", "37%"), ("SystemStatusMemory", "64%"), ("SystemStatusUpload", "2.4 MB/s"), ("SystemStatusDownload", "12.6 MB/s") })
            {
                var readout = ById<TextBlock>(window.SnapshotSurface, id);
                var transformed = readout.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(readout.RenderSize));
                Require(readout.Text == expected && transformed.Width > 0 && transformed.Left >= 0 && transformed.Top >= 0 && transformed.Right <= window.Width && transformed.Bottom <= window.Height,
                    "A scaled status readout is missing or outside the surface: " + id);
                foreach (var button in Descendants<Button>(window.SnapshotSurface))
                    Require(!button.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(button.RenderSize)).IntersectsWith(transformed), "A status action overlaps a metric.");
            }
            Require(!Descendants<Button>(window.SnapshotSurface).Any(b => AutomationProperties.GetAutomationId(b) is "WidgetTimerToggle" or "WidgetReset"), "Status exposes countdown actions.");
            Capture(window, Path.Combine(output, $"widget-system-status-{scale:0.##}.png"));
        }
        Require(saves == 0 && source.Reads == 0, "Status rendering/resize previews persisted samples or read native counters off-screen.");
        Complete(window.CommitResizeAsync(1.25));
        Require(controller.ModuleItem(DesktopWidgetKind.SystemStatus)!.Scale == 1.25, "Status scale did not persist.");
        window.SetSettingsOpen(true); Arrange(window);
        Require(Descendants<TextBox>(window.SnapshotSurface).Count() == 1 && !Descendants<DatePicker>(window.SnapshotSurface).Any(), "Status settings contain irrelevant timer/date parameters.");
        ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "电脑状态";
        Complete(window.SaveSettingsAsync());
        Require(controller.ModuleItem(DesktopWidgetKind.SystemStatus) is { Title: "电脑状态", Scale: 1.25, TargetDate: null }, "Status title edits discarded state.");
        formatter.Current = new("—", "—", "", "—", "—", 0, 0); window.Refresh(); Arrange(window);
        Require(ById<TextBlock>(window.SnapshotSurface, "SystemStatusCpu").Text == "—", "Unknown metrics are represented as false zeros.");
        formatter.Fail = true; window.Refresh(); Arrange(window);
        Require(ById<TextBlock>(window.SnapshotSurface, "SystemStatusError").Visibility == Visibility.Visible && ById<Button>(window.SnapshotSurface, "WidgetSettings").IsEnabled, "Script failure lost recovery controls or visible cause.");
        Capture(window, Path.Combine(output, "widget-system-status-unavailable.png"));
    }

    private static void CheckSamplingLifecycle()
    {
        using var source = new BlockingSource();
        var published = new List<SystemStatusSnapshot>();
        using (var polling = new SystemStatusWidgetPolling(source, (snapshot, _) => published.Add(snapshot)))
        {
            polling.SetActive(true);
            Until(() => source.Reads == 1, "First background sample did not start.");
            Require(source.ThreadId != Environment.CurrentManagedThreadId, "Native status reads block the UI thread.");
            polling.SetActive(false); polling.SetActive(true);
            source.Release.Set();
            Until(() => !polling.IsSampling && published.Count == 1, "Reopened status did not reset after the pending old read.");
            Require(published[0].CpuPercent == 2 && source.Resets == 2 && source.MaximumConcurrent == 1, "A stale visibility sample published or reset overlapped a read.");
            Complete(polling.PollAsync());
            Require(source.Resets == 2 && published.Count == 2, "Ordinary polling resets its baseline.");
            polling.SetActive(false); var reads = source.Reads; Complete(polling.PollAsync());
            Require(source.Reads == reads && published.Count == 2, "Hidden widget continues to poll.");
        }
        using var pendingSource = new BlockingSource();
        var disposedPublished = 0;
        var disposed = new SystemStatusWidgetPolling(pendingSource, (_, _) => disposedPublished++);
        disposed.SetActive(true); Until(() => pendingSource.Reads == 1, "Dispose fixture did not start.");
        disposed.Dispose(); pendingSource.Release.Set();
        Until(() => !disposed.IsSampling, "Disposed sampling did not finish.");
        Require(disposedPublished == 0, "An in-flight sample updated a disposed widget.");
        var errors = 0;
        using var failed = new SystemStatusWidgetPolling(new FailedSource(), (snapshot, error) => { Require(snapshot == SystemStatusSnapshot.Empty && error!.Contains("fixture"), "Failed sampling fabricated readings or lost its error."); errors++; });
        failed.SetActive(true); Until(() => errors == 1 && !failed.IsSampling, "Sampling failure did not recover.");
    }

    private sealed class FixtureFormatter : ISystemStatusScriptEngine
    {
        public SystemStatusDisplay Current = new("37%", "64%", "10.2 / 16 GB", "2.4 MB/s", "12.6 MB/s", .37, .64);
        public bool Fail;
        public SystemStatusDisplay RenderSystemStatus(SystemStatusSnapshot snapshot) => Fail ? throw new InvalidDataException("fixture script failure") : Current;
    }
    private sealed class NeverSample : ISystemStatusSource
    { public int Reads; public void Reset() { } public SystemStatusSnapshot Sample() { Reads++; throw new InvalidOperationException("Offscreen status must not read native metrics."); } }
    private sealed class FailedSource : ISystemStatusSource
    { public void Reset() { } public SystemStatusSnapshot Sample() => throw new IOException("fixture sample failure"); }
    private sealed class BlockingSource : ISystemStatusSource, IDisposable
    {
        public readonly ManualResetEventSlim Release = new(false);
        public int Reads, Resets, ThreadId, MaximumConcurrent;
        private int _concurrent;
        public void Reset() { Require(Volatile.Read(ref _concurrent) == 0, "Reset overlapped a sample."); Interlocked.Increment(ref Resets); }
        public SystemStatusSnapshot Sample()
        {
            MaximumConcurrent = Math.Max(MaximumConcurrent, Interlocked.Increment(ref _concurrent));
            ThreadId = Environment.CurrentManagedThreadId;
            var read = Interlocked.Increment(ref Reads);
            try { if (read == 1 && !Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("fixture read timeout"); return new(read, 8, 16, 1, 2); }
            finally { Interlocked.Decrement(ref _concurrent); }
        }
        public void Dispose() { Release.Set(); Release.Dispose(); }
    }
    private static void Arrange(DesktopWidgetWindow window) { window.SnapshotSurface.Measure(new(window.Width, window.Height)); window.SnapshotSurface.Arrange(new(0, 0, window.Width, window.Height)); window.SnapshotSurface.UpdateLayout(); }
    private static void Capture(DesktopWidgetWindow window, string path)
    {
        Arrange(window); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.Width), (int)Math.Ceiling(window.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window.SnapshotSurface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child; }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Until(Func<bool> condition, string message) { var until = DateTime.UtcNow.AddSeconds(5); while (!condition() && DateTime.UtcNow < until) { Pump(); Thread.Sleep(1); } Require(condition(), message); Pump(); }
    private static void Complete(Task task) { Until(() => task.IsCompleted, "Status task did not finish."); task.GetAwaiter().GetResult(); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
