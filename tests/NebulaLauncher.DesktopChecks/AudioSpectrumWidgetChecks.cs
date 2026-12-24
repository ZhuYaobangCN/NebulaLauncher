using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class AudioSpectrumWidgetChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckMeasuredBars(output); CheckPolling(); CheckSurface(output); CheckSuppression(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: output-spectrum bars use synthetic measured tones and packaged Lua, silent/error frames clear activity, sampling stops for hidden/disposed surfaces, desktop suppression/disable releases capture, title-only settings and proportional sizes preserve state; hidden HWNDs and audio fixtures only, no real audio captured.");
    }

    private static void CheckMeasuredBars(string output)
    {
        var processor = new AudioSpectrumProcessor(); var scripts = new LuaWidgetScriptEngine();
        var magnitudes = processor.Analyze(Tone(), 48_000);
        var display = scripts.RenderSpectrum(magnitudes, Array.Empty<double>(), .15);
        Require(display.Bars.Count == 32 && display.Bars.All(value => double.IsFinite(value) && value is >= 0 and <= 1) &&
            display.Bars.Max() > .5 && !display.IsSilent, "Synthetic measured sound did not produce bounded nonuniform frequency bars.");
        var bars = new AudioSpectrumBars { Width = 320, Height = 80 };
        Arrange(bars, 320, 80); bars.SetBars(display.Bars);
        var playing = Capture(bars, Path.Combine(output, "widget-audio-spectrum-bars-playing.png"));
        Require(OpaquePixels(playing) > 500, "Measured frequency bars are not visible.");
        var silent = scripts.RenderSpectrum(new double[32], new double[32], .15);
        bars.SetBars(silent.Bars);
        var resting = Capture(bars, Path.Combine(output, "widget-audio-spectrum-bars-silent.png"));
        Require(silent.IsSilent && silent.Bars.All(value => value == 0) && OpaquePixels(resting) == 0,
            "Silent input fabricated visual activity or left bright bars visible.");
        var repeat = Capture(bars);
        Require(Pixels(resting).SequenceEqual(Pixels(repeat)), "Resting spectrum draws changing idle content.");
    }

    private static void CheckPolling()
    {
        var source = new AudioSource { Current = new(Tone(), 48_000, true) };
        var clock = new PollingClock();
        var published = new List<(AudioSpectrumDisplay Display, string? Error)>();
        using (var polling = new AudioSpectrumWidgetPolling(source, new LuaWidgetScriptEngine(),
            (display, error) => published.Add((display, error)), timeProvider: clock))
        {
            polling.Poll(); Require(source.Reads == 0, "An inactive spectrum poller read audio.");
            polling.SetActive(true);
            Require(source.Active && source.Reads == 1 && published.Count == 1 && published[^1].Error is null &&
                !published[^1].Display.IsSilent && published[^1].Display.Bars.All(value => value == 0),
                "Enabling spectrum failed to publish measured energy or fabricated smoothing time in a zero-time first frame.");
            clock.Advance(TimeSpan.FromMilliseconds(33)); polling.Poll();
            Require(source.Reads == 2 && published.Count == 2 && published[^1].Display.Bars.Any(value => value > 0),
                "The next elapsed spectrum frame did not publish measured activity.");
            source.Current = new([], 0, false, "fixture output disconnected"); polling.Poll();
            Require(published[^1].Display.Bars.All(value => value == 0) && published[^1].Error!.Contains("fixture"),
                "A disconnected source retained old bars or hid its recovery reason.");
            source.Current = new(Tone(), 48_000, true); clock.Advance(TimeSpan.FromMilliseconds(33)); polling.Poll();
            Require(published[^1].Error is null && published[^1].Display.Bars.Any(value => value > 0),
                "Recovered output remained in the unavailable state.");
            source.FailRead = true; polling.Poll();
            Require(published[^1].Display.Bars.All(value => value == 0) && published[^1].Error!.Contains("fixture"),
                "A read exception retained stale activity or escaped the poller.");
            source.FailRead = false;
            polling.SetActive(false); var reads = source.Reads; var count = published.Count;
            polling.Poll();
            Require(!source.Active && source.Reads == reads && published.Count == count && published[^1].Display.Bars.All(value => value == 0),
                "Hiding spectrum retained capture, continued reads, or retained animated bars.");
            clock.Advance(TimeSpan.FromSeconds(5));
            polling.SetActive(true);
            Require(source.Active && source.Reads == reads + 1 && published[^1].Display.Bars.All(value => value == 0),
                "Reopening spectrum failed to resume the source or reused time elapsed while hidden.");
            clock.Advance(TimeSpan.FromMilliseconds(33)); polling.Poll();
            Require(published[^1].Display.Bars.Any(value => value > 0), "The reopened source failed to advance with its new active clock.");
        }
        Require(source.Disposals == 1 && !source.Active, "Spectrum disposal retained capture or disposed the source more than once.");

        var failedSource = new AudioSource { Current = new(Tone(), 48_000, true) };
        var failures = 0;
        using var failed = new AudioSpectrumWidgetPolling(failedSource, new FailedScript(), (display, error) =>
        {
            failures++; Require(display.Bars.All(value => value == 0) && error!.Contains("fixture"), "A script failure fabricated sound or hid its reason.");
        });
        failed.SetActive(true); Require(failures == 1, "A script failure escaped spectrum publication.");
    }

    private static void CheckSurface(string output)
    {
        var scripts = new LuaWidgetScriptEngine();
        var widget = new DesktopWidget { Id = "spectrum", Kind = DesktopWidgetKind.AudioSpectrum, Title = "音频频谱", Left = 120, Top = 180 };
        var saves = 0; var fail = false;
        var controller = new DesktopWidgetController([widget], _ =>
        { if (fail) throw new IOException("fixture spectrum settings failure"); saves++; return Task.CompletedTask; }, scripts);
        var source = new AudioSource();
        using var window = new DesktopWidgetWindow(controller, widget.Id, enableTimer: false,
            audioSpectrumSource: source, audioSpectrumScript: scripts);
        Require(window.Width == 360 && window.Height == 160 && !window.Topmost && !window.ShowActivated && !window.ShowInTaskbar,
            "Spectrum does not use its compact desktop-layer surface.");
        var face = Descendants<AudioSpectrumWidgetFace>(window.SnapshotSurface).Single();
        var magnitudes = new AudioSpectrumProcessor().Analyze(Tone(), 48_000);
        face.SetSpectrum(scripts.RenderSpectrum(magnitudes, Array.Empty<double>(), .15), null);
        foreach (var scale in new[] { 1d, .65, 1.7 })
        {
            window.PreviewScale(scale); Arrange(window.SnapshotSurface, window.Width, window.Height);
            Require(Math.Abs(window.Width / window.Height - 2.25) < .001,
                "Spectrum resizing changed its aspect ratio.");
            var bars = ById<AudioSpectrumBars>(window.SnapshotSurface, "AudioSpectrumBars");
            var bounds = bars.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(bars.RenderSize));
            Require(bounds.Width > 0 && bounds.Height > 0 && Inside(bounds, new Rect(window.SnapshotSurface.RenderSize)),
                "Spectrum bars leave the scaled surface.");
            foreach (var button in Descendants<Button>(window.SnapshotSurface))
                Require(!button.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(button.RenderSize)).IntersectsWith(bounds),
                    "Spectrum actions overlap the frequency graph.");
            Require(!Descendants<Button>(window.SnapshotSurface).Any(button => AutomationProperties.GetAutomationId(button) is "WidgetTimerToggle" or "WidgetReset"),
                "Spectrum contains unrelated timer controls.");
            Require(window.SnapshotSurface is WidgetFrame { Background: SolidColorBrush { Color.A: 0 }, ShowCornerMarks: false },
                "The silver skin must keep its frame transparent and omit panel corner marks.");
            Capture(window.SnapshotSurface, Path.Combine(output, $"widget-audio-spectrum-{scale:0.##}.png"));
        }
        Require(saves == 0 && source.Reads == 0 && !source.Active, "Off-screen spectrum previews persisted state or captured host audio.");
        Complete(window.CommitResizeAsync(1.25));
        window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
        Require(Descendants<TextBox>(window.SnapshotSurface).Count() == 1 && !Descendants<DatePicker>(window.SnapshotSurface).Any(),
            "Spectrum settings contain timer/date inputs.");
        ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "系统声音";
        Complete(window.SaveSettingsAsync());
        Require(controller.Items.Single() is { Title: "系统声音", Scale: 1.25, Left: 120, Top: 180 } && saves == 2,
            "Saving a spectrum title changed geometry or persisted extra operations.");
        fail = true; window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
        ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "失败后保留草稿";
        Complete(window.SaveSettingsAsync());
        Require(window.IsSettingsOpen && controller.Items.Single().Title == "系统声音" &&
            ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text == "失败后保留草稿",
            "Failed spectrum settings discarded the editable draft or replaced saved data.");
        Capture(window.SnapshotSurface, Path.Combine(output, "widget-audio-spectrum-settings.png"));
        window.SetSettingsOpen(false);
    }

    private static void CheckSuppression()
    {
        var scripts = new LuaWidgetScriptEngine(); var source = new AudioSource { Current = new(Tone(), 48_000, true) };
        var widget = new DesktopWidget { Id = "spectrum-lifecycle", Kind = DesktopWidgetKind.AudioSpectrum, Title = "频谱" };
        var controller = new DesktopWidgetController([widget], _ => Task.CompletedTask, scripts);
        using var platform = new HiddenPlatform(); DesktopWidgetWindow? surface = null;
        using (var host = new WidgetDesktopHost(controller, id => surface = new DesktopWidgetWindow(controller, id,
            audioSpectrumSource: source, audioSpectrumScript: scripts, desktopPlatform: platform)))
        {
            host.Start(); Require(!source.Active && source.Reads == 0, "A suppressed host started audio capture.");
            host.SetSuppressed(false);
            Require(surface is { IsVisible: true } && source.Active && source.Reads > 0 && platform.Attached,
                "Showing a spectrum desktop surface failed to begin fixture capture.");
            var saved = controller.Items.Single(); host.SetSuppressed(true); var reads = source.Reads;
            Require(!source.Active && !surface!.IsVisible && controller.Items.Single() == saved,
                "Launcher/lock suppression retained capture or altered the enabled choice.");
            Pump(); Require(source.Reads == reads, "Hidden spectrum kept reading frames.");
            host.SetSuppressed(false); Require(source.Active && surface!.IsVisible, "Spectrum did not resume after suppression ended.");
            Complete(controller.SetVisibleAsync(widget.Id, false));
            Require(!source.Active && !surface!.IsVisible && controller.Items.Single().IsVisible == false,
                "Disabling spectrum did not stop its source.");
            Complete(controller.SetVisibleAsync(widget.Id, true)); Require(source.Active, "Re-enabling spectrum did not resume capture.");
            Require(!((Window)surface!).IsVisible && platform.Parents.All(parent => !IsWindowVisible(parent.Handle)),
                "Spectrum lifecycle checks displayed a real window.");
        }
        Require(source.Disposals == 1 && !source.Active && surface!.IsClosed,
            "Host disposal leaked the spectrum source or desktop surface.");
    }

    private sealed class AudioSource : IAudioSpectrumSource
    {
        public AudioSpectrumSamples Current = AudioSpectrumSamples.Empty;
        public int Reads, Disposals;
        public bool Active, FailRead;
        public void SetActive(bool active) { Require(Disposals == 0, "A disposed spectrum source was restarted."); Active = active; }
        public AudioSpectrumSamples Read()
        {
            Require(Active && Disposals == 0, "Spectrum read while inactive or disposed."); Reads++;
            if (FailRead) throw new IOException("fixture audio read failure"); return Current;
        }
        public void Dispose() { Disposals++; Active = false; }
    }
    private sealed class PollingClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }
    private sealed class FailedScript : IAudioSpectrumScriptEngine
    { public AudioSpectrumDisplay RenderSpectrum(IReadOnlyList<double> magnitudes, IReadOnlyList<double> previousBars, double elapsedSeconds) => throw new InvalidDataException("fixture spectrum script failure"); }
    private sealed class HiddenPlatform : IWidgetDesktopPlatform, IDisposable
    {
        public HwndSource[] Parents { get; } =
        [new(new HwndSourceParameters("Spectrum hidden display fixture") { Width = 1, Height = 1, WindowStyle = 0 }),
         new(new HwndSourceParameters("Spectrum hidden input fixture") { Width = 1, Height = 1, WindowStyle = 0 })];
        public bool Attached;
        public WidgetDesktopTargets GetTargets() => new(Parents[0].Handle, Parents[0].Handle, Parents[1].Handle);
        public IWidgetDesktopAttachment Attach(nint inputWindow, nint displayWindow, WidgetDesktopTargets targets)
        { Attached = true; return new HiddenAttachment(); }
        public void Dispose() { foreach (var parent in Parents) parent.Dispose(); }
    }
    private sealed class HiddenAttachment : IWidgetDesktopAttachment
    {
        public bool IsAlive => true;
        public event Action<string>? Failed { add { } remove { } }
        public void SetBounds(WidgetDesktopBounds bounds) { }
        public void SetVisible(bool visible) { }
        public void RefreshDesktop() { }
        public void Dispose() { }
    }

    private static float[] Tone() => Enumerable.Range(0, AudioSpectrumProcessor.WindowSize)
        .Select(index => (float)(.4 * Math.Sin(2 * Math.PI * 150 * index / 48_000) + .3 * Math.Sin(2 * Math.PI * 1200 * index / 48_000) + .2 * Math.Sin(2 * Math.PI * 6200 * index / 48_000))).ToArray();
    private static void Arrange(FrameworkElement element, double width, double height)
    { element.Measure(new(width, height)); element.Arrange(new(0, 0, width, height)); element.UpdateLayout(); }
    private static BitmapSource Capture(FrameworkElement element, string? path = null)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        if (path is not null) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); encoder.Save(file); }
        return image;
    }
    private static byte[] Pixels(BitmapSource image)
    { var data = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(data, image.PixelWidth * 4, 0); return data; }
    private static int OpaquePixels(BitmapSource image) => Pixels(image).Where((value, index) => index % 4 == 3 && value > 200).Count();
    private static bool Inside(Rect bounds, Rect outer) => bounds.Left >= -.5 && bounds.Top >= -.5 && bounds.Right <= outer.Right + .5 && bounds.Bottom <= outer.Bottom + .5;
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child; }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Complete(Task task)
    { var timeout = DateTime.UtcNow.AddSeconds(5); while (!task.IsCompleted && DateTime.UtcNow < timeout) { Pump(); Thread.Sleep(1); } Require(task.IsCompleted, "Spectrum fixture persistence timed out."); task.GetAwaiter().GetResult(); Pump(); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
}
