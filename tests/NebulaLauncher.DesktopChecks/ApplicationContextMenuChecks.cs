using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class ApplicationContextMenuChecks
{
    internal static void Run(string output)
    {
        CheckAnchoredExpansionAndClamping(output);
        CheckOutsideDismissAndPrimaryOpen(output);
        CheckExpandedDetailWindowNavigation(output);
        Console.WriteLine("PASS: Win11 anchored right-click menu placement, edge flipping, compact sizing, outside click dismissal, primary open drain/lock, arrow navigation and expandable detail window; all launches and inputs use fixtures.");
    }

    private static void CheckAnchoredExpansionAndClamping(string output)
    {
        using var fixture = new Fixture();
        var model = fixture.Model;
        model.Expand("work");
        Arrange(fixture.Surface, 1280, 800);

        var firstButton = fixture.Button("word");
        var secondButton = fixture.Button("writer");
        RightClick(firstButton);
        Arrange(fixture.Surface, 1280, 800);

        var panel = Find<Border>(fixture.Surface, "ApplicationSettingsPanel");
        Require(model.IsApplicationContextMenuOpen && !model.IsApplicationDetailSettingsOpen,
            "Right-clicking an application did not open the compact context menu first.");
        Require(panel.ActualWidth is >= 220 and <= 280 && panel.ActualHeight is >= 220 and <= 380,
            $"Compact context menu dimensions are unexpected: {panel.ActualWidth:0}x{panel.ActualHeight:0}.");

        var firstPos = new Point(Canvas.GetLeft(panel), Canvas.GetTop(panel));
        Capture(fixture.Surface, 1280, 800, Path.Combine(output, "context-menu-anchored-normal.png"));

        model.CloseApplicationSettings();
        Pump();
        RightClick(secondButton);
        Arrange(fixture.Surface, 1280, 800);
        var secondPos = new Point(Canvas.GetLeft(panel), Canvas.GetTop(panel));
        Require(Math.Abs(firstPos.X - secondPos.X) > 10 || Math.Abs(firstPos.Y - secondPos.Y) > 10,
            "Context menu did not move to anchor near the right-clicked tile.");

        // Bottom-right corner must flip both left and up without leaving the viewport.
        fixture.Window.SetApplicationContextAnchor(new Point(1240, 760));
        Arrange(fixture.Surface, 1280, 800);
        var bounds = fixture.Window.LastApplicationContextBounds;
        var rect = panel.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        Require(bounds.OpensLeft && bounds.OpensUp && rect.Left >= 11 && rect.Top >= 11 && rect.Right <= 1269 && rect.Bottom <= 789,
            $"Bottom-right context menu did not flip cleanly inside viewport: rect={rect}, bounds={bounds}.");
        Capture(fixture.Surface, 1280, 800, Path.Combine(output, "context-menu-anchored-bottom-right.png"));

        // Resizing to compact 640x480 must re-clamp the anchored menu completely inside the window.
        Capture(fixture.Surface, 640, 480, Path.Combine(output, "context-menu-anchored-compact.png"));
        var compactRect = panel.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        Require(compactRect.Left >= 11 && compactRect.Top >= 11 && compactRect.Right <= 629 && compactRect.Bottom <= 469,
            $"Compact context menu overflowed 640x480 viewport: {compactRect}.");
    }

    private static void CheckOutsideDismissAndPrimaryOpen(string output)
    {
        using var fixture = new Fixture();
        using var source = new HwndSource(new HwndSourceParameters("Nebula context-menu fixture") { Width = 0, Height = 0, WindowStyle = 0 });
        var model = fixture.Model;
        model.Expand("work");
        Arrange(fixture.Surface, 1280, 800);

        RightClick(fixture.Button("word"));
        var backdrop = Find<Border>(fixture.Surface, "ApplicationContextMenuBackdrop");
        var leftOutside = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
        backdrop.RaiseEvent(leftOutside);
        Pump();
        Require(leftOutside.Handled && !model.IsApplicationSettingsOpen && model.Session.Stage == LauncherStage.Category && fixture.Launcher.Count == 0,
            "Left-clicking outside the compact context menu did not dismiss it cleanly.");

        RightClick(fixture.Button("word"));
        var openButton = Find<Button>(fixture.Surface, "OpenApplicationFromMenuButton");
        fixture.Window.ScreenLocked = () => true;
        Click(openButton);
        Require(model.IsApplicationContextMenuOpen && fixture.Launcher.Count == 0,
            "Primary open menu item bypassed screen-lock guard.");
        fixture.Window.ScreenLocked = () => false;

        // Keyboard arrow navigation inside the compact menu + Enter drain protection.
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Down) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        openButton.RaiseEvent(down);
        Require(down.Handled, "Down arrow did not navigate inside the compact context menu.");

        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        openButton.RaiseEvent(enter);
        Pump();
        Require(enter.Handled && fixture.Launcher.Count == 1 && fixture.Launcher.LastId == "word" &&
            !model.IsApplicationSettingsOpen && model.Session.Stage == LauncherStage.Hidden,
            "Primary open menu item did not launch through the guarded activation flow.");
        Require(fixture.Window.IsHeldSceneActivationKey(enter), "Primary open Enter did not enable held-key drain.");
        fixture.Surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyUpEvent });
        Require(!fixture.Window.IsHeldSceneActivationKey(enter), "Primary open Enter drain did not clear on key release.");
    }

    private static void CheckExpandedDetailWindowNavigation(string output)
    {
        using var fixture = new Fixture();
        var model = fixture.Model;
        model.Expand("work");
        Complete(model.RefreshRuntimeStateAsync());
        Arrange(fixture.Surface, 1280, 800);

        RightClick(fixture.Button("word"));
        Click(Find<Button>(fixture.Surface, "OpenLaunchSettingsButton"));
        Require(model.IsApplicationSettingsOpen && model.IsApplicationDetailSettingsOpen && !model.IsApplicationContextMenuOpen && model.IsLaunchDetailSection,
            "Clicking launch settings did not expand the dedicated detail window on the Launch tab.");

        model.OverrideLaunchArguments = true;
        model.LaunchArguments = "--workspace nebula";
        Click(Find<Button>(fixture.Surface, "SaveLaunchOptionsButton"));
        Require(model.ApplicationLaunchSummary == "自定义参数", "Saving launch options did not update the compact menu summary.");
        Capture(fixture.Surface, 1280, 800, Path.Combine(output, "context-detail-launch.png"));

        Click(Find<RadioButton>(fixture.Surface, "AppNetworkDetailTab"));
        Require(model.IsNetworkDetailSection && !model.IsLaunchDetailSection, "Switching tabs in the expanded detail window failed.");
        Find<ComboBox>(fixture.Surface, "NetworkConditionBox").SelectedValue = NetworkConditionKind.ProxyOff;
        Click(Find<Button>(fixture.Surface, "SaveNetworkRuleButton"));
        Require(model.ApplicationNetworkSummary == "关闭代理", "Saving network condition did not update the compact menu summary.");
        Capture(fixture.Surface, 1280, 800, Path.Combine(output, "context-detail-network.png"));
        Capture(fixture.Surface, 640, 480, Path.Combine(output, "context-detail-compact.png"));

        var detailPanel = Find<Border>(fixture.Surface, "ApplicationDetailSettingsPanel");
        Require(detailPanel.ActualHeight <= 432 && detailPanel.ActualWidth <= 600,
            $"Expanded detail window overflowed compact 640x480 viewport: {detailPanel.ActualWidth:0}x{detailPanel.ActualHeight:0}.");

        Click(Find<Button>(fixture.Surface, "BackToApplicationMenuButton"));
        Require(model.IsApplicationContextMenuOpen && !model.IsApplicationDetailSettingsOpen && model.ApplicationSettingsName == "Word",
            "Returning to the compact context menu lost the current application.");

        Click(Find<Button>(fixture.Surface, "OpenIconSettingsButton"));
        Require(model.IsApplicationDetailSettingsOpen && model.IsIconDetailSection, "Icon menu entry did not expand the Icon detail section.");
        Click(Find<Button>(fixture.Surface, "CloseApplicationSettingsButton"));
        Require(!model.IsApplicationSettingsOpen && model.Session.Stage == LauncherStage.Category && fixture.Launcher.Count == 0,
            "Closing the expanded detail window did not return cleanly to the category scene.");
    }

    private sealed class Fixture : IDisposable
    {
        public CountingLauncher Launcher { get; } = new();
        public MainViewModel Model { get; }
        public MainWindow Window { get; }
        public FrameworkElement Surface => Window.SnapshotSurface;

        public Fixture()
        {
            var catalog = new CatalogSnapshot(
                [new("work", "办公学习", "#73A6BB")],
                [
                    new("word", "Word", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\word.exe")),
                    new("writer", "Writer 文档编辑器", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\writer.exe")),
                    new("excel", "Excel", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\excel.exe"))
                ]);
            Model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), Launcher, false, runtime: new RuntimeFixture(), inputMethods: new InputFixture())
            {
                SaveLayoutAsync = _ => Task.CompletedTask,
                IconStore = new IconStoreFixture()
            };
            Window = new MainWindow(Model, new NeverMove(), animationsEnabled: false, icons: new NativeIconFixture());
            Model.Open();
            Arrange(Surface, 1280, 800);
        }

        public HexTileButton Button(string id) =>
            Descendants<HexTileButton>(Find<Canvas>(Surface, "SceneCanvas")).Single(b => ((SceneTile)b.Tag).Id == id);

        public void Dispose() => Window.Quit();
    }

    private sealed class CountingLauncher : IApplicationLauncher
    {
        public int Count;
        public string? LastId;
        public void Launch(LauncherItem item) { Count++; LastId = item.Id; }
    }

    private sealed class RuntimeFixture : IApplicationRuntime
    {
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) =>
            Task.FromResult(new PreparedApplication(item, @"C:\Fixture\word.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ApplicationWindow>>([]);
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Fixture checks must not activate real windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "word" });
        public Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(new Dictionary<string, ApplicationRuntimePresence>
            {
                ["word"] = new(@"C:\Fixture\word.exe", 2, true),
                ["writer"] = new(@"C:\Fixture\writer.exe", 0, true)
            });
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class InputFixture : IInputMethodController
    {
        public IReadOnlyList<InputMethodProfile> GetProfiles() => [new("en-us", "English (US)")];
        public IDisposable BeginLauncherEnglish() => new Scope();
        public bool Apply(ForegroundApplication foreground, string profileId, out string? error)
        {
            error = null;
            throw new InvalidOperationException("Fixture checks must not switch input methods.");
        }
        private sealed class Scope : IDisposable { public void Dispose() { } }
    }

    private sealed class NativeIconFixture : IApplicationIconProvider
    {
        public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken token = default) => Task.FromResult<byte[]?>(Png(Color.FromRgb(94, 189, 214)));
    }

    private sealed class IconStoreFixture : IApplicationIconStore
    {
        public Task<string> CaptureAsync(string sourcePath, CancellationToken token = default) => Task.FromResult("shortcuts/icons/custom/fixture.png");
        public Task<byte[]?> ReadAsync(string path, CancellationToken token = default) => Task.FromResult<byte[]?>(Png(Color.FromRgb(94, 189, 214)));
        public Task DeleteAsync(string path, CancellationToken token = default) => Task.CompletedTask;
    }

    private sealed class NeverMove : IPointerController
    {
        public bool MoveTo(int x, int y) => throw new InvalidOperationException("Context menu checks must not move the cursor.");
    }

    private static byte[] Png(Color color)
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { color.B, color.G, color.R, color.A }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void RightClick(UIElement target)
    {
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent });
        Pump();
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void Click(RadioButton tab)
    {
        tab.IsChecked = true;
        tab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Pump();
    }

    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Descendants<T>(root).Single(element => element.Name == name);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Complete(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
        Require(task.IsCompleted, "Context menu fixture task timed out.");
        task.GetAwaiter().GetResult();
        Pump();
    }

    private static void Arrange(FrameworkElement surface, int width, int height)
    {
        surface.Width = width;
        surface.Height = height;
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        Pump();
        surface.UpdateLayout();
    }

    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
