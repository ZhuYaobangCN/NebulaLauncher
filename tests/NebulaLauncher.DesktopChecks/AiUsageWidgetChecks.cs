using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class AiUsageWidgetChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckSurfaceAndSettings(output); CheckPollingLifecycle(); CheckHostSuppression(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: AI usage desktop-layer readout without manual refresh button, DPAPI key keep/replace/clear settings and rollback, periodic interval-throttled polling, cancellation/disposal and desktop host suppression; off-screen fixtures only, no real network or agy calls.");
    }

    private static void CheckSurfaceAndSettings(string output)
    {
        var scripts = new LuaWidgetScriptEngine();
        var secrets = new StubSecrets();
        var widget = new DesktopWidget
        {
            Id = "ai-usage",
            Kind = DesktopWidgetKind.AiUsage,
            Title = "AI 额度",
            Left = 140,
            Top = 180,
            AiUsage = new AiUsageWidgetSettings
            {
                RefreshIntervalMinutes = 15,
                GeminiEnabled = true,
                DeepSeekEnabled = true,
                ProtectedDeepSeekApiKey = secrets.Protect("sk-initial")
            }
        };
        var saves = 0; var fail = false;
        var controller = new DesktopWidgetController([widget], _ =>
        {
            if (fail) throw new IOException("fixture ai-usage persistence failure");
            saves++; return Task.CompletedTask;
        }, scripts);
        var source = new NeverSource();
        using var window = new DesktopWidgetWindow(controller, widget.Id, enableTimer: false,
            aiUsageSource: source, aiUsageScript: scripts, secretProtector: secrets);

        Require(window.Width == 360 && window.Height == AiUsageWidgetFace.BaseHeight &&
            !window.Topmost && !window.ShowActivated && !window.ShowInTaskbar,
            "AI usage widget must remain on the desktop layer without activating or adding a taskbar entry.");
        window.ApplyAiUsageSample(new(
            new(AiProviderState.Available, "Google AI Pro", 0.82, DateTimeOffset.UtcNow.AddHours(3).AddMinutes(20), 0.64, DateTimeOffset.UtcNow.AddDays(4), 42, null),
            new(AiProviderState.Available, true, "CNY", 110.50m, 10.50m, 100.00m, null),
            DateTimeOffset.UtcNow));

        foreach (var scale in new[] { 1d, .65, 1.7 })
        {
            window.PreviewScale(scale); Arrange(window.SnapshotSurface, window.Width, window.Height);
            var buttons = Descendants<Button>(window.SnapshotSurface).Where(LocallyVisible).ToArray();
            var ids = buttons.Select(AutomationProperties.GetAutomationId).OrderBy(id => id).ToArray();
            Require(ids.SequenceEqual(["WidgetClose", "WidgetSettings"]),
                "AI usage face must expose only settings and close controls without a manual refresh button.");
            foreach (var (id, expected) in new[] { ("AiUsageGeminiPrimary", "82%"), ("AiUsageDeepSeekPrimary", "¥110.50") })
            {
                var readout = ById<TextBlock>(window.SnapshotSurface, id);
                var bounds = readout.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(readout.RenderSize));
                Require(readout.Text == expected && bounds.Width > 0 && bounds.Height > 0 &&
                    bounds.Left >= -.5 && bounds.Top >= -.5 && bounds.Right <= window.Width + .5 && bounds.Bottom <= window.Height + .5,
                    "A scaled AI usage readout is missing or clipped: " + id);
                foreach (var button in buttons)
                    Require(!button.TransformToAncestor(window.SnapshotSurface).TransformBounds(new Rect(button.RenderSize)).IntersectsWith(bounds),
                        "An AI usage action overlaps its readout.");
            }
            Capture(window.SnapshotSurface, Path.Combine(output, $"widget-ai-usage-{scale:0.##}.png"));
        }
        Require(saves == 0 && source.Calls == 0, "Off-screen AI usage preview persisted settings or queried live providers.");

        window.ApplyAiUsageSample(new(
            new(AiProviderState.Error, null, null, null, null, null, null, "未找到 agy，请安装 Antigravity CLI"),
            new(AiProviderState.Available, false, "CNY", 0.00m, 0m, 0m, null),
            DateTimeOffset.UtcNow));
        window.PreviewScale(1); Arrange(window.SnapshotSurface, window.Width, window.Height);
        Require(ById<TextBlock>(window.SnapshotSurface, "AiUsageGeminiPrimary").Text == "—" &&
            ById<TextBlock>(window.SnapshotSurface, "AiUsageDeepSeekStatus").Text == "余额不足",
            "AI usage error/warning states did not project cleanly.");
        Capture(window.SnapshotSurface, Path.Combine(output, "widget-ai-usage-warning.png"));

        // Keep existing key when password box is left empty; update title/interval/agy path.
        window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
        Capture(window.SnapshotSurface, Path.Combine(output, "widget-ai-usage-settings.png"));
        Require(string.IsNullOrEmpty(ById<PasswordBox>(window.SnapshotSurface, "WidgetDeepSeekApiKey").Password),
            "Settings must never pre-fill a decrypted API key.");
        ById<TextBox>(window.SnapshotSurface, "WidgetTitle").Text = "配额监控";
        ById<TextBox>(window.SnapshotSurface, "WidgetRefreshMinutes").Text = "30";
        ById<TextBox>(window.SnapshotSurface, "WidgetAgyPath").Text = @"C:\Tools\agy.exe";
        Complete(window.SaveSettingsAsync());
        var saved = controller.ModuleItem(DesktopWidgetKind.AiUsage)!;
        Require(saved.Title == "配额监控" && saved.AiUsage is { RefreshIntervalMinutes: 30, AgyPath: @"C:\Tools\agy.exe" } &&
            saved.AiUsage.ProtectedDeepSeekApiKey == secrets.Protect("sk-initial") && saves == 1,
            "Saving AI usage settings lost the protected key or updated fields.");

        // Replace API key via DPAPI protector.
        window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
        ById<PasswordBox>(window.SnapshotSurface, "WidgetDeepSeekApiKey").Password = "sk-rotated-key";
        Complete(window.SaveSettingsAsync());
        saved = controller.ModuleItem(DesktopWidgetKind.AiUsage)!;
        Require(saved.AiUsage!.ProtectedDeepSeekApiKey == secrets.Protect("sk-rotated-key") &&
            !saved.AiUsage.ProtectedDeepSeekApiKey.Contains("sk-rotated-key", StringComparison.Ordinal),
            "Saving a replacement API key stored plaintext or failed to encrypt.");

        // Save failure preserves editable draft and existing stored data.
        fail = true;
        window.SetSettingsOpen(true); Arrange(window.SnapshotSurface, window.Width, window.Height);
        ById<TextBox>(window.SnapshotSurface, "WidgetRefreshMinutes").Text = "45";
        Complete(window.SaveSettingsAsync());
        Require(window.IsSettingsOpen && ById<TextBox>(window.SnapshotSurface, "WidgetRefreshMinutes").Text == "45" &&
            controller.ModuleItem(DesktopWidgetKind.AiUsage)!.AiUsage!.RefreshIntervalMinutes == 30,
            "Failed persistence discarded the AI usage draft or overwrote committed data.");
        fail = false;

        // Explicit clear removes protected key.
        ById<CheckBox>(window.SnapshotSurface, "WidgetClearDeepSeekKey").IsChecked = true;
        Complete(window.SaveSettingsAsync());
        Require(string.IsNullOrEmpty(controller.ModuleItem(DesktopWidgetKind.AiUsage)!.AiUsage!.ProtectedDeepSeekApiKey),
            "Clearing the saved DeepSeek key did not remove ciphertext.");
    }

    private static void CheckPollingLifecycle()
    {
        var clock = new TestClock(Now);
        using var source = new BlockingSource();
        var currentSettings = new AiUsageWidgetSettings { RefreshIntervalMinutes = 15 };
        var published = new List<(AiUsageSnapshot Snapshot, string? Error)>();
        using (var polling = new AiUsageWidgetPolling(source, () => currentSettings, (s, e) => published.Add((s, e)), clock))
        {
            polling.Tick();
            Require(source.Calls == 0, "Inactive AI usage poller queried providers.");

            polling.SetActive(true);
            Until(() => source.Calls == 1, "First AI usage poll did not start.");
            polling.Tick();
            Require(source.Calls == 1, "Single-flight guard allowed overlapping AI usage polls.");

            // Hide during first poll cancels and discards completion without releasing manually.
            polling.SetActive(false);
            Until(() => !polling.IsPolling, "Cancelled AI usage poll did not settle.");
            Require(published.Count == 0 && source.Cancellations >= 1, "Cancelled poll published stale data or ignored cancellation.");

            // Re-activate completes cleanly and caches for the configured 15-minute interval.
            source.BlockFirst = false;
            polling.SetActive(true);
            Until(() => published.Count == 1 && !polling.IsPolling, "Second AI usage poll did not publish.");
            var callsAfterSuccess = source.Calls;

            // Hiding and showing within the 15-minute window must NOT spam providers.
            clock.Advance(TimeSpan.FromMinutes(5));
            polling.SetActive(false);
            polling.SetActive(true);
            polling.Tick();
            Pump();
            Require(source.Calls == callsAfterSuccess, "Re-showing within refresh interval triggered an extra query.");

            // Advancing past 15 minutes triggers periodic refresh on Tick.
            clock.Advance(TimeSpan.FromMinutes(10));
            polling.Tick();
            Until(() => published.Count == 2 && !polling.IsPolling, "Periodic refresh did not trigger after configured interval.");

            // Updating settings invalidates cache and triggers immediate refresh when active.
            currentSettings = currentSettings with { RefreshIntervalMinutes = 30 };
            polling.Configure(currentSettings);
            Until(() => published.Count == 3 && !polling.IsPolling, "Settings update did not refresh AI usage.");
        }

        // Disposing mid-flight cancels and never publishes.
        using var pendingSource = new BlockingSource();
        var disposedPublished = 0;
        var disposed = new AiUsageWidgetPolling(pendingSource, () => currentSettings, (_, _) => disposedPublished++, clock);
        disposed.SetActive(true);
        Until(() => pendingSource.Calls == 1, "Dispose poll fixture did not start.");
        disposed.Dispose();
        Until(() => !disposed.IsPolling, "Disposed poll did not finish.");
        Require(disposedPublished == 0 && pendingSource.Cancellations >= 1, "In-flight poll updated a disposed AI usage widget.");
    }

    private static void CheckHostSuppression()
    {
        var scripts = new LuaWidgetScriptEngine();
        using var source = new BlockingSource { BlockFirst = false };
        var widget = new DesktopWidget { Id = "ai-host", Kind = DesktopWidgetKind.AiUsage, Title = "AI 额度", AiUsage = new() };
        var controller = new DesktopWidgetController([widget], _ => Task.CompletedTask, scripts);
        using var platform = new HiddenPlatform();
        DesktopWidgetWindow? surface = null;
        using (var host = new WidgetDesktopHost(controller, id => surface = new DesktopWidgetWindow(controller, id,
            aiUsageSource: source, aiUsageScript: scripts, desktopPlatform: platform)))
        {
            host.Start();
            Require(source.Calls == 0, "Suppressed desktop host polled AI usage.");
            host.SetSuppressed(false);
            Until(() => source.Calls == 1, "Visible desktop AI usage widget did not perform initial query.");
            Require(surface is { IsVisible: true } && platform.Attached &&
                !((Window)surface).IsVisible && platform.Parents.All(parent => !IsWindowVisible(parent.Handle)),
                "AI usage widget did not stay in its hidden desktop projection fixture.");
            host.SetSuppressed(true);
            Require(!surface!.IsVisible, "Suppression left AI usage visible.");
        }
        Require(surface!.IsClosed, "Disposing host did not close AI usage surface.");
    }

    private sealed class StubSecrets : ISecretProtector
    {
        public string Protect(string value) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        public string Unprotect(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value[4..]));
    }
    private sealed class NeverSource : IAiUsageSource
    {
        public int Calls;
        public Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default)
        { Calls++; throw new InvalidOperationException("Off-screen checks must not query live AI usage."); }
        public void Dispose() { }
    }
    private sealed class BlockingSource : IAiUsageSource
    {
        public bool BlockFirst = true;
        public int Calls, Cancellations;
        public async Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref Calls);
            if (BlockFirst && call == 1)
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = cancellationToken.Register(() =>
                {
                    Interlocked.Increment(ref Cancellations);
                    gate.TrySetCanceled(cancellationToken);
                });
                if (cancellationToken.IsCancellationRequested)
                {
                    Interlocked.Increment(ref Cancellations);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                await gate.Task;
            }
            return new(
                new(AiProviderState.Available, "Google AI Pro", 0.8, Now.AddHours(2), 0.7, Now.AddDays(3), 25, null),
                new(AiProviderState.Available, true, "CNY", 50m, 0m, 50m, null),
                Now);
        }
        public void Dispose() { }
    }
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
    private sealed class HiddenPlatform : IWidgetDesktopPlatform, IDisposable
    {
        public HwndSource[] Parents { get; } =
        [new(new HwndSourceParameters("AiUsage hidden display fixture") { Width = 1, Height = 1, WindowStyle = 0 }),
         new(new HwndSourceParameters("AiUsage hidden input fixture") { Width = 1, Height = 1, WindowStyle = 0 })];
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

    private static bool LocallyVisible(DependencyObject element)
    {
        for (DependencyObject? node = element; node is not null && node is not Window; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }
    private static void Arrange(FrameworkElement element, double width, double height)
    { element.Measure(new(width, height)); element.Arrange(new(0, 0, width, height)); element.UpdateLayout(); }
    private static void Capture(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path); encoder.Save(file);
    }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child; }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Until(Func<bool> condition, string message) { var until = DateTime.UtcNow.AddSeconds(5); while (!condition() && DateTime.UtcNow < until) { Pump(); Thread.Sleep(1); } Require(condition(), message); Pump(); }
    private static void Complete(Task task) { Until(() => task.IsCompleted, "AI usage fixture task timed out."); task.GetAwaiter().GetResult(); }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
}
