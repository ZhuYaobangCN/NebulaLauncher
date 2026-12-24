using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Features;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.DesktopChecks;

internal static class CategorySourceChecks
{
    internal static void Run(string output)
    {
        var sources = new[] { new ApplicationSource("start-menu-user", "开始菜单", @"C:\fixture\start", FunctionalCategories.Other) };
        var model = new MainViewModel(DemoCatalog.Create(), new() { Sources = sources }, new HoneycombLayoutEngine(), new NeverLaunch(), false)
        { SaveCatalogAsync = _ => Task.CompletedTask, NormalizeSourceDirectory = _ => @"C:\fixture\tools" };
        var saved = false;
        model.SaveSourceSettings = (_, enabled) => { saved = enabled; return Task.CompletedTask; };
        var window = new NebulaLauncher.App.MainWindow(model, new NeverMove(), false);
        try
        {
            model.Open(); model.Expand("create"); model.OpenSettings();
            var surface = window.SnapshotSurface;
            ((RadioButton)window.FindName("CategoriesTab")).IsChecked = true; Capture(surface, 960, 600, Path.Combine(output, "category-appearance-before.png"));
            var categoryList = Find<ListBox>(surface, "CategoryList"); categoryList.SelectedValue = "create"; Pump();
            var name = Find<TextBox>(surface, "CategoryRenameBox"); var color = Find<TextBox>(surface, "CategoryColorBox");
            if (name.Text.Length == 0 || !Find<StackPanel>(surface, "CategoryAppearanceEditor").IsEnabled) throw new InvalidOperationException("Category editor did not load the selected category.");
            name.Text = "创作空间";
            var swatch = Descendants<Button>(surface).Single(b => Equals(b.Tag, "#63D9DC"));
            swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find<Button>(surface, "ApplyCategoryAppearanceButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (model.ManagedCategories.Single(c => c.Id == "create") is not { Name: "创作空间", Accent: "#63D9DC" } ||
                !model.IsSettingsOpen || model.Session.Stage != LauncherStage.Category || model.Session.ActiveCategoryId != "create" ||
                !Equals(categoryList.SelectedValue, "create")) throw new InvalidOperationException("Category save lost identity, selection or the active context.");
            Capture(surface, 960, 600, Path.Combine(output, "category-appearance.png"));
            Capture(surface, 640, 480, Path.Combine(output, "category-appearance-compact.png"));
            Find<Button>(surface, "ApplyCategoryAppearanceButton").BringIntoView(); Pump();
            Capture(surface, 640, 480, Path.Combine(output, "category-appearance-editor-compact.png"));
            Capture(surface, 960, 600, Path.Combine(output, "category-appearance-editor.png"));
            ((RadioButton)window.FindName("LibraryTab")).IsChecked = true; Pump();
            Complete(model.AddSourceDirectoryAsync("fixture")); Pump();
            if (model.SourceEntries.Count != 2 || Find<ListBox>(surface, "SourceList").Items.Count != 2) throw new InvalidOperationException("Added scan source did not appear in settings.");
            var auto = Find<CheckBox>(surface, "AutoSyncSourcesBox");
            auto.SetCurrentValue(CheckBox.IsCheckedProperty, true); auto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (!saved || !model.AutoSyncSourcesEnabled || !model.IsSettingsOpen || !auto.IsEnabled) throw new InvalidOperationException("Automatic source syncing did not save or reenable its action.");
            model.SaveSourceSettings = (_, _) => throw new IOException("fixture settings failure");
            auto.SetCurrentValue(CheckBox.IsCheckedProperty, false); auto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (auto.IsChecked != true || !model.AutoSyncSourcesEnabled || !auto.IsEnabled) throw new InvalidOperationException("Failed auto sync save did not restore the persisted toggle.");
            model.SaveSourceSettings = (_, enabled) => { saved = enabled; return Task.CompletedTask; };
            var sourceList = Find<ListBox>(surface, "SourceList"); sourceList.SelectedValue = "start-menu-user";
            Find<Button>(surface, "RemoveScanDirectoryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (model.SourceEntries.Count != 2) throw new InvalidOperationException("A built-in source was removed.");
            model.SourceSyncStatus = "自动同步已开启；整理与设置期间稍后同步。";
            CaptureSources(960, 600, "scan-sources.png"); CaptureSources(640, 480, "scan-sources-compact.png");
            var refreshed = 0;
            Task Refresh() { refreshed++; return Task.CompletedTask; }
            if (Complete(window.TryAutomaticRefreshAsync(Refresh))) throw new InvalidOperationException("Automatic refresh interrupted settings.");
            model.CloseSettings();
            if (Complete(window.TryAutomaticRefreshAsync(Refresh))) throw new InvalidOperationException("Automatic refresh collapsed a selected category.");
            model.Back(); model.ToggleEditing();
            if (Complete(window.TryAutomaticRefreshAsync(Refresh))) throw new InvalidOperationException("Automatic refresh interrupted layout editing.");
            model.ToggleEditing();
            if (!Complete(window.TryAutomaticRefreshAsync(Refresh)) || refreshed != 1) throw new InvalidOperationException("Automatic refresh did not resume in the overview.");
            try
            {
                Complete(window.TryAutomaticRefreshAsync(() => throw new IOException("fixture scan failure")));
                throw new InvalidOperationException("Automatic refresh consumed a scan failure.");
            }
            catch (IOException) { }
            window.ScreenLocked = () => true;
            if (Complete(window.TryAutomaticRefreshAsync(Refresh))) throw new InvalidOperationException("Automatic refresh bypassed the lock guard.");
            model.Hide(); window.ScreenLocked = () => false;
            if (!Complete(window.TryAutomaticRefreshAsync(Refresh)) || model.Session.Stage != LauncherStage.Hidden) throw new InvalidOperationException("Hidden synchronization reopened the launcher.");

            void CaptureSources(int width, int height, string filename)
            {
                Capture(surface, width, height, Path.Combine(output, filename));
                Find<CheckBox>(surface, "AutoSyncSourcesBox").BringIntoView(); Pump();
                Capture(surface, width, height, Path.Combine(output, filename));
            }
        }
        finally { window.Quit(); }
        CheckCoordinator(sources);
        Console.WriteLine("PASS: category rename/color and source settings save, failure rollback, built-in protection, compact UI and safe automatic refresh; monitor and dialogs use fixtures.");
    }

    private static void CheckCoordinator(IReadOnlyList<ApplicationSource> sources)
    {
        var monitor = new MonitorFixture(); var ready = true; var calls = 0; TaskCompletionSource<bool>? delayed = null;
        using var feature = new SourceSyncFeature(monitor, Dispatcher.CurrentDispatcher, () =>
        { calls++; return delayed?.Task ?? Task.FromResult(ready); }, _ => { });
        feature.Configure(sources, true);
        monitor.Emit(); monitor.Emit(); Pump(); Complete(feature.FlushPendingAsync());
        if (calls != 1) throw new InvalidOperationException("Source event burst was not coalesced.");
        ready = false; monitor.Emit(); Pump(); Complete(feature.FlushPendingAsync()); ready = true; Complete(feature.FlushPendingAsync());
        if (calls != 3) throw new InvalidOperationException("Deferred source refresh was not retried.");
        monitor.Emit(true); Pump(); Complete(feature.FlushPendingAsync());
        if (calls != 4 || monitor.Configurations != 2) throw new InvalidOperationException("Monitor error did not rearm and request a full scan.");
        monitor.Emit(); feature.Configure(sources, false); Pump(); Complete(feature.FlushPendingAsync());
        if (calls != 4) throw new InvalidOperationException("An old source generation refreshed after disabling.");
        feature.Configure(sources, true); delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Emit(); Pump(); var pending = feature.FlushPendingAsync(); feature.Configure(sources, false);
        delayed.SetResult(false); Complete(pending); Complete(feature.FlushPendingAsync());
        if (calls != 5) throw new InvalidOperationException("A late deferred refresh revived disabled syncing.");
        feature.Dispose(); monitor.Emit(); Pump(); Complete(feature.FlushPendingAsync());
        if (calls != 5 || !monitor.Disposed) throw new InvalidOperationException("Source monitor survived feature disposal.");

        var clock = DateTime.UtcNow; var attempts = 0; var failed = true; var reported = false;
        using var retryMonitor = new MonitorFixture();
        using var retry = new SourceSyncFeature(retryMonitor, Dispatcher.CurrentDispatcher, () =>
        {
            attempts++; if (failed) throw new IOException("fixture failed refresh"); return Task.FromResult(true);
        }, _ => reported = true, () => clock);
        retry.Configure(sources, true); reported = false; retryMonitor.Emit(); Pump(); Complete(retry.FlushPendingAsync());
        Complete(retry.FlushPendingAsync());
        if (attempts != 1 || !reported) throw new InvalidOperationException("Failed synchronization was lost or retried without backoff.");
        failed = false; clock = clock.AddSeconds(6); Complete(retry.FlushPendingAsync()); Complete(retry.FlushPendingAsync());
        if (attempts != 2) throw new InvalidOperationException("Failed synchronization did not retry or failed to clear its pending state.");
    }

    private sealed class MonitorFixture : IApplicationSourceMonitor
    {
        public event EventHandler<SourceChangeEventArgs>? Changed;
        public long Generation { get; private set; }
        public int Configurations; public bool Disposed;
        public IReadOnlyList<string> Configure(IReadOnlyList<ApplicationSource> sources, bool enabled) { Generation++; Configurations++; return []; }
        public void Emit(bool full = false) => Changed?.Invoke(this, new(Generation, full));
        public void Dispose() { Disposed = true; Generation++; }
    }

    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("No target launch in settings checks."); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("No pointer movement in settings checks."); }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement => Descendants<T>(root).Single(e => e.Name == name);
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
    private static bool Complete(Task<bool> task) { Complete((Task)task); return task.GetAwaiter().GetResult(); }
    private static void Complete(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
        if (!task.IsCompleted) throw new TimeoutException("Fixture settings task did not finish."); task.GetAwaiter().GetResult();
    }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout(); Pump();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
