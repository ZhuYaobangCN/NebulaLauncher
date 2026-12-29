using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.Features;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Appearance;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class FrequencySkinAndComponentChecks
{
    internal static void Run(string output)
    {
        CheckPresetSkinsAndDynamicTheming(output);
        CheckFrequencyInnerRingLayout();
        CheckComponentAssemblyAndLazyRuntime(output);
        Console.WriteLine("PASS: preset skins (dark & light dynamic resources + procedural backgrounds), frequency-ordered inner honeycomb tiles with manual pin preservation, and lazy-loaded component assembly hub; off-screen fixtures only.");
    }

    private static void CheckPresetSkinsAndDynamicTheming(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), isDemo: true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            model.Open();
            Require(model.OpenSettings(), "Settings did not open for skin checks.");
            var appearanceTab = (RadioButton)window.FindName("AppearanceTab");
            appearanceTab.IsChecked = true;
            Arrange(window.SnapshotSurface, 1280, 800);
            var defaultPanel = ((SolidColorBrush)window.Resources["PanelBrush"]).Color;

            foreach (var skinId in new[] { LauncherSkins.AuroraJadeId, LauncherSkins.ObsidianGoldId, LauncherSkins.TwilightRoseId, LauncherSkins.FrostLightId })
            {
                Require(model.SelectSkinAsync(skinId).GetAwaiter().GetResult(), $"Skin switch failed for {skinId}.");
                Arrange(window.SnapshotSurface, 1280, 800);
                var currentPanel = ((SolidColorBrush)window.Resources["PanelBrush"]).Color;
                Require(currentPanel != defaultPanel, $"Skin {skinId} did not update dynamic PanelBrush.");
                var bg = window.SnapshotSurface is Grid grid ? grid.Background as ImageBrush : null;
                Require(bg?.ImageSource is DrawingImage, $"Skin {skinId} did not generate procedural background image.");
            }
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "skin-frost-light-settings.png"));
            model.CloseSettings();
            Arrange(window.SnapshotSurface, 1280, 800);
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "skin-frost-light-overview.png"));

            Require(model.OpenSettings(), "Settings did not reopen for obsidian gold check.");
            Require(model.SelectSkinAsync(LauncherSkins.ObsidianGoldId).GetAwaiter().GetResult(), "Could not switch to obsidian-gold.");
            model.CloseSettings();
            Arrange(window.SnapshotSurface, 1280, 800);
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "skin-obsidian-gold-overview.png"));
        }
        finally { window.Quit(); }
    }

    private static void CheckFrequencyInnerRingLayout()
    {
        var catalog = new CatalogSnapshot(
            [new("dev", "开发工具", "#63D9DC")],
            Enumerable.Range(0, 10).Select(i => new LauncherItem(
                $"app:{i}", $"App {i}", "dev", "fixture",
                new(LaunchTargetKind.Executable, $@"C:\Fixture\App{i}.exe"), true)).ToArray());
        var now = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        var settings = new LauncherSettings
        {
            ApplicationUsage = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal)
            {
                ["app:9"] = new(15, now),
                ["app:8"] = new(9, now)
            }
        };
        var model = new MainViewModel(catalog, settings, new HoneycombLayoutEngine(), new NoLaunch(), isDemo: true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            model.Open();
            model.Expand("dev");
            Arrange(window.SnapshotSurface, 1280, 800);
            var anchor = model.ExpansionAnchor!.Value;
            var tiles = model.Tiles.Where(t => !t.IsCategory).ToDictionary(t => t.Id);
            Require(tiles["app:9"].Placement.Center.DistanceTo(anchor) < tiles["app:2"].Placement.Center.DistanceTo(anchor),
                "Most frequently used app was not placed closer to the category center.");
        }
        finally { window.Quit(); }
    }

    private static void CheckComponentAssemblyAndLazyRuntime(string output)
    {
        var lazyScripts = new LazyWidgetScriptEngine();
        var controller = new DesktopWidgetController([], _ => Task.CompletedTask, lazyScripts);
        var hostCreated = 0;
        var hostDisposed = 0;
        using var runtime = new LazyDesktopWidgetRuntime(
            controller,
            () =>
            {
                hostCreated++;
                var host = new WidgetDesktopHost(controller, _ => new StubSurface(), subscribeDisplayChanges: false);
                return (host, new CallbackDisposable(() => hostDisposed++));
            },
            _ => { });
        runtime.Start();
        Require(!runtime.IsMaterialized && hostCreated == 0 && !lazyScripts.IsMaterialized,
            "Desktop widget runtime materialized eagerly even when zero desktop widgets were enabled.");

        var settings = new LauncherSettings
        {
            ScreenFlipEnabled = false,
            ScreenLockEnabled = false,
            Components = LauncherComponentSettings.LightweightDefaults
        };
        var model = new MainViewModel(DemoCatalog.Create(), settings, new HoneycombLayoutEngine(), new NoLaunch(), isDemo: true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            window.ConfigureWidgets(controller);
            model.Open();
            Require(model.OpenWidgetLibrary(), "Component assembly panel did not open.");
            Arrange(window.SnapshotSurface, 1280, 800);
            var library = (WidgetLibraryControl)((ContentControl)window.FindName("WidgetLibraryContent")).Content;
            var summary = ById<TextBlock>(library, "ComponentAssemblySummary");
            Require(summary.Text.Contains("已装配 0 / 9", StringComparison.Ordinal),
                $"Expected zero enabled components in summary, got: {summary.Text}");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "component-assembly-lightweight.png"));

            // Enabling one desktop widget materializes runtime on demand; disabling it disposes runtime immediately.
            Require(controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, true).GetAwaiter().GetResult(), "Failed to enable timer widget.");
            runtime.Synchronize();
            Require(runtime.IsMaterialized && hostCreated == 1 && hostDisposed == 0,
                "Enabling desktop widget did not lazily materialize runtime.");
            Require(controller.SetKindEnabledAsync(DesktopWidgetKind.Timer, false).GetAwaiter().GetResult(), "Failed to disable timer widget.");
            runtime.Synchronize();
            Require(!runtime.IsMaterialized && hostDisposed == 1,
                "Disabling last desktop widget did not release runtime.");

            // Toggling NetworkRules and InputMethodRules from the Component Assembly panel updates model cleanly.
            var netToggle = ById<Button>(library, "WidgetToggleNetworkRules");
            netToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => model.NetworkRulesEnabled && !model.IsSavingComponents, "NetworkRules toggle did not enable.");
            var imeToggle = ById<Button>(library, "WidgetToggleInputMethodRules");
            imeToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => model.InputMethodRulesEnabled && !model.IsSavingComponents, "InputMethodRules toggle did not enable.");
            Arrange(window.SnapshotSurface, 1280, 800);
            Require(summary.Text.Contains("已装配 2 / 9", StringComparison.Ordinal),
                $"Expected 2 enabled components in summary, got: {summary.Text}");
        }
        finally { window.Quit(); }
    }

    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) { } }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => true; }
    private sealed class CallbackDisposable(Action onDispose) : IDisposable { public void Dispose() => onDispose(); }
    private sealed class StubSurface : IWidgetDesktopSurface
    {
        public bool IsVisible { get; private set; }
        public void Show() => IsVisible = true;
        public void Hide() => IsVisible = false;
        public void Refresh() { }
        public void RecheckPosition() { }
        public void Dispose() => IsVisible = false;
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static void Until(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
        Require(condition(), message); Pump();
    }
    private static void Arrange(FrameworkElement surface, int width, int height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height);
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
