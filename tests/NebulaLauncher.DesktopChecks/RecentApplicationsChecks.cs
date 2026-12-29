using System.Reflection;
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

internal static class RecentApplicationsChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckPresentation(output);
            CheckFixedSlotsAndScrolling(output);
            CheckDigitActivation();
            CheckContextAndOriginalShortcut();
            CheckEmptyAndDemo(output);
            CheckPreparedExit();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: fixed full-size ten-slot recent applications, empty/partial history geometry, horizontal scrolling, icons/runtime state, digit activation/drain and context guards; all launches, input and pointer actions use fixtures.");
    }

    private static void CheckPresentation(string output)
    {
        using var fixture = new Fixture();
        foreach (var (width, height) in new[] { (1440, 900), (960, 600), (640, 480), (480, 600) })
        {
            Capture(fixture.Surface, width, height, Path.Combine(output, $"recent-applications-{width}x{height}.png"));
            var rail = Find<Border>(fixture.Surface, "RecentRail");
            Require(rail.ActualHeight == fixture.Model.RecentRailHeight, "Recent rail does not keep its full-size height.");
            var buttons = RecentButtons(fixture.Surface).ToArray();
            Require(buttons.Length == 10, "Recent rail dropped one of the ten remembered applications.");
            var expectedY = double.NaN;
            var priorRight = double.NegativeInfinity;
            var media = Find<Border>(fixture.Surface, "MediaRail");
            var mediaRight = media.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(media.RenderSize)).Right;
            var recentScroller = Find<ScrollViewer>(fixture.Surface, "RecentApplicationsScroller");
            var rowBounds = recentScroller.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(recentScroller.RenderSize));
            Require(rowBounds.Left >= mediaRight && rowBounds.Right <= width - 23 && recentScroller.ClipToBounds,
                "Recent applications viewport overlaps the media rail or is not clipped.");
            foreach (var button in buttons)
            {
                var bounds = button.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(button.RenderSize));
                if (double.IsNaN(expectedY)) expectedY = bounds.Top;
                Require(Math.Abs(bounds.Top - expectedY) < 0.1 && bounds.Left >= priorRight - 0.1 &&
                    Math.Abs(bounds.Width - fixture.Model.Settings.Layout.ApplicationRadius * 2) < 0.1 &&
                    Math.Abs(bounds.Height - fixture.Model.Settings.Layout.ApplicationRadius * 2) < 0.1,
                    "Recent applications were scaled down, overlapped or moved to another row.");
                priorRight = bounds.Right;
                Require(button.Opacity == 1 && System.Windows.Automation.AutomationProperties.GetName(button).Contains("完整名称", StringComparison.Ordinal),
                    "Recent application icon opacity or full accessibility name changed.");
                Require(button.ToolTip?.ToString()?.Contains("完整名称", StringComparison.Ordinal) == true,
                    "Recent application tooltip lost the full name.");
            }
            var panel = Find<StackPanel>(fixture.Surface, "RecentApplicationsPanel");
            Require(RecentNumberButtons(panel).Select(number => number.Content?.ToString()).SequenceEqual(new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" }),
                "Recent keyboard number labels are not 1 through 9 followed by 0.");
            var scroller = Find<ScrollViewer>(fixture.Surface, "SceneScroller");
            Require(scroller.Clip is RectangleGeometry geometry && geometry.Rect.Top == fixture.Model.RecentTopInset,
                "Scrolling scene can enter the reserved recent-applications area.");
            var scene = Find<Canvas>(fixture.Surface, "SceneCanvas");
            var center = fixture.Surface.TranslatePoint(new Point(width / 2.0, height / 2.0), scene);
            Require(Math.Abs(center.X - scroller.ActualWidth / 2) < 1 && Math.Abs(center.Y - scroller.ActualHeight / 2) < 1,
                "The recent rail shifted the physical cursor starting center.");
            Require(buttons[0].RuntimeKind == 1 && buttons[1].RuntimeKind == 2,
                "Recent application tiles do not share window/background runtime colors.");
            Require(TileColor(buttons[0]) == Colors.Magenta && TileColor(buttons[1]) == Colors.Lime,
                "Recent applications did not prefer the captured icon and preserve native icon fallback.");
        }
        fixture.Runtime.Presence = 0;
        Complete(fixture.Model.RefreshRuntimeStateAsync());
        Require(RecentButtons(fixture.Surface).All(button => button.RuntimeKind == 0), "Stopped runtime state remained on recent tiles.");
        Arrange(fixture.Surface, 1440, 900);
        fixture.Model.Expand("recent"); Arrange(fixture.Surface, 1440, 900);
        var ordinary = Descendants<HexTileButton>(Find<Canvas>(fixture.Surface, "SceneCanvas")).First(button => button.Tag is SceneTile { IsCategory: false });
        var recentApplication = RecentButtons(fixture.Surface).First();
        Require(ordinary.RenderSize == recentApplication.RenderSize && TileIconSize(ordinary) == TileIconSize(recentApplication),
            "Recent applications are smaller than ordinary expanded applications or use a smaller icon.");
        Arrange(fixture.Surface, 640, 480);
        var scrollerAfterExpansion = Find<ScrollViewer>(fixture.Surface, "SceneScroller");
        scrollerAfterExpansion.ScrollToBottom(); Pump();
        Require(scrollerAfterExpansion.Clip is RectangleGeometry clip && clip.Rect.Top == fixture.Model.RecentTopInset &&
            RecentButtons(fixture.Surface).Count() == 10, "Expanded scrolling removed the recent rail or its protected space.");
        var recent = RecentNumberButtons(fixture.Surface).First();
        recent.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent });
        Until(() => fixture.Model.IsApplicationSettingsOpen, "Recent application right-click did not open its own editor.");
        Require(fixture.Model.Session.Stage == LauncherStage.Category && fixture.Model.ApplicationSettingsName.Contains("完整名称 0", StringComparison.Ordinal),
            "Recent application right-click navigated the scene or selected a different app.");
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)),
            "Recent digit remained active underneath the application editor.");
        fixture.Model.CloseApplicationSettings();
        Arrange(fixture.Surface, 640, 480);
        Require(fixture.Model.Session.Stage == LauncherStage.Category && fixture.Launcher.Opened.Count == 0,
            "Closing recent application settings changed the original category or launched a program.");
    }

    private static void CheckFixedSlotsAndScrolling(string output)
    {
        Rect[]? baseline = null;
        foreach (var count in new[] { 0, 1, 3, 10 })
        {
            using var fixture = new Fixture(recentCount: count);
            foreach (var (width, height) in new[] { (1440, 900), (640, 480) })
            {
                Capture(fixture.Surface, width, height, Path.Combine(output, $"recent-fixed-{count}-{width}x{height}.png"));
                var panel = Find<StackPanel>(fixture.Surface, "RecentApplicationsPanel");
                var slots = panel.Children.Cast<Grid>().ToArray();
                Require(slots.Length == 10 && RecentButtons(fixture.Surface).Count() == count,
                    "Recent history changed the fixed slot count or populated an empty slot.");
                var geometry = slots.Select(slot => slot.TransformToAncestor(panel).TransformBounds(new Rect(slot.RenderSize))).ToArray();
                baseline ??= geometry;
                for (var index = 0; index < 10; index++)
                {
                    Require(geometry[index] == baseline[index] &&
                        System.Windows.Automation.AutomationProperties.GetAutomationId(slots[index]) == "recent-slot:" + index,
                        "Recent slot position or size moved when history count or viewport width changed.");
                    var number = slots[index].Children.OfType<Button>().Single(button => button is not HexTileButton);
                    Require(Equals(number.Content, index == 9 ? "0" : (index + 1).ToString()), "An empty or filled recent slot lost its digit.");
                    if (index >= count)
                    {
                        Require(!slots[index].IsHitTestVisible && !number.IsEnabled && number.Tag is null,
                            "An empty slot remained interactive or retained an application identity.");
                        number.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                        Require(fixture.Launcher.Opened.Count == 0, "Clicking an empty recent number launched an application.");
                    }
                }
                Require(geometry[0].Width > fixture.Model.Settings.Layout.ApplicationRadius * 2 &&
                    panel.ActualWidth >= geometry[^1].Right && geometry.All(slot => slot.Top == geometry[0].Top),
                    "Fixed recent slots were rescaled or wrapped as history changed.");
                var scroller = Find<ScrollViewer>(fixture.Surface, "RecentApplicationsScroller");
                var previous = Find<Button>(fixture.Surface, "RecentPreviousButton");
                var next = Find<Button>(fixture.Surface, "RecentNextButton");
                if (width == 640)
                {
                    Require(scroller.ScrollableWidth > 0 && !previous.IsEnabled && next.IsEnabled,
                        "Narrow recent applications have no usable horizontal scroll controls.");
                    for (var attempts = 0; next.IsEnabled && attempts < 20; attempts++)
                    { next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); fixture.Surface.UpdateLayout(); }
                    var lastBounds = slots[^1].TransformToAncestor(scroller).TransformBounds(new Rect(slots[^1].RenderSize));
                    Require(!next.IsEnabled && previous.IsEnabled && Math.Abs(scroller.HorizontalOffset - scroller.ScrollableWidth) < 0.1 &&
                        lastBounds.Left >= -0.1 && lastBounds.Right <= scroller.ActualWidth + 0.1,
                        "Horizontal navigation did not reveal the complete tenth slot at its original size.");
                    var scene = Find<ScrollViewer>(fixture.Surface, "SceneScroller"); var sceneOffset = scene.VerticalOffset;
                    var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                    scroller.RaiseEvent(wheel); Pump(); fixture.Surface.UpdateLayout();
                    Require(wheel.Handled && scroller.HorizontalOffset < scroller.ScrollableWidth && scene.VerticalOffset == sceneOffset,
                        "Recent applications wheel did not scroll the row or also moved the scene.");
                    var offset = scroller.HorizontalOffset;
                    fixture.Model.SearchInitial('A'); Arrange(fixture.Surface, width, height);
                    Require(Math.Abs(scroller.HorizontalOffset - offset) < 0.1, "Scene rebuild reset the recent applications scroll position.");
                    fixture.Model.Back(); Arrange(fixture.Surface, width, height); scroller.ScrollToLeftEnd(); Pump();
                }
            }
            if (count < 10)
            {
                Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D0, ModifierKeys.None, false)) && fixture.Launcher.Opened.Count == 0,
                    "An unfilled tenth recent slot activated an unrelated application.");
                fixture.Window.ResetSceneActivationHold();
            }
            Require(fixture.Model.Session.Stage == LauncherStage.Overview && fixture.Launcher.Opened.Count == 0,
                "Inspecting or scrolling fixed slots activated an application or changed the scene.");
        }
    }

    private static void CheckDigitActivation()
    {
        using var fixture = new Fixture();
        using var source = new HwndSource(new HwndSourceParameters("Nebula recent key checks") { Width = 0, Height = 0, WindowStyle = 0 });
        Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)), "First recent digit was not recognized.");
        Require(fixture.Launcher.Opened.SequenceEqual(new[] { "app:0" }) && fixture.Model.Session.Stage == LauncherStage.Hidden,
            "Recent digit did not use the normal successful-launch path.");
        fixture.Model.Open(); Arrange(fixture.Surface);
        Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)) && fixture.Launcher.Opened.Count == 1,
            "Held recent activation digit launched again before release.");
        var held = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.D1) { RoutedEvent = Keyboard.PreviewKeyUpEvent };
        Require(fixture.Window.IsHeldSceneActivationKey(held), "Recent activation does not share launch-key draining.");
        fixture.Window.ReleaseSceneActivationHold(held);
        Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D0, ModifierKeys.None, false)) && fixture.Launcher.Opened[^1] == "app:9",
            "Digit zero did not activate the tenth recent application.");
        fixture.Model.Open(); fixture.Window.ResetSceneActivationHold(); Arrange(fixture.Surface);
        var count = fixture.Launcher.Opened.Count;
        Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad9, ModifierKeys.None, true)) && fixture.Launcher.Opened.Count == count,
            "Recent numpad auto-repeat activated an application.");
        var expected = fixture.Model.RecentApplications[8].Id;
        Require(Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad9, ModifierKeys.None, false)) && fixture.Launcher.Opened[^1] == expected,
            "Numpad digit did not activate its current recent slot.");
        fixture.Model.Open(); fixture.Window.ResetSceneActivationHold(); Arrange(fixture.Surface);
        var click = RecentNumberButtons(fixture.Surface).Last();
        expected = ((SceneTile)click.Tag).Id;
        click.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => fixture.Model.Session.Stage == LauncherStage.Hidden, "Recent icon click did not complete fixture activation.");
        Require(fixture.Launcher.Opened[^1] == expected, "Recent click activated a stale index after recency changed.");
        using var routedFixture = new Fixture();
        var routed = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.D2) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        routedFixture.Surface.RaiseEvent(routed);
        Until(() => routedFixture.Model.Session.Stage == LauncherStage.Hidden, "Window preview key routing did not activate a recent digit.");
        Require(routed.Handled && routedFixture.Launcher.Opened.SequenceEqual(new[] { "app:1" }),
            "The routed recent digit was not consumed or activated a different slot.");
    }

    private static void CheckContextAndOriginalShortcut()
    {
        using var fixture = new Fixture(new() { SceneShortcuts = new() { Activate = new(0, 0x31) } });
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)),
            "Recent digit replaced a previously configured scene shortcut.");
        var first = RecentButtons(fixture.Surface).First();
        Require(first.ToolTip!.ToString()!.Contains("主键盘数字已被原快捷键占用", StringComparison.Ordinal), "A legacy occupied digit has no explanatory tooltip.");
        using var source = new HwndSource(new HwndSourceParameters("Nebula original recent digit checks") { Width = 0, Height = 0, WindowStyle = 0 });
        var original = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.D1) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        Require(fixture.Window.MatchSceneShortcut(original) == SceneShortcutCommand.Activate, "Previously saved digit scene binding is not reachable.");
        foreach (var modifier in new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift, ModifierKeys.Windows })
            Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, modifier, false)), "Modified digits triggered recent application activation.");
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false, new TextBox())), "Digit shortcut stole textbox input.");
        fixture.Window.ScreenLocked = () => true;
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false)), "Recent digit bypassed screen locking.");
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Require(fixture.Launcher.Opened.Count == 0, "Recent pointer click bypassed screen locking.");
        fixture.Window.ScreenLocked = () => false;
        fixture.Model.OpenSettings();
        fixture.Model.ApplyShortcutBindings = _ => new(true); fixture.Model.SaveShortcutSettings = _ => Task.CompletedTask;
        Require(fixture.Model.SetShortcutDraft("Activate", new(0, 0x0D)) && Complete(fixture.Model.ApplyShortcutDraftsAsync()),
            "Existing occupied recent digit could not be removed through shortcut settings.");
        fixture.Model.CloseSettings();
        Require(RecentButtons(fixture.Surface).First().ToolTip!.ToString()!.Contains("按 1 打开", StringComparison.Ordinal) &&
            RecentNumberButtons(fixture.Surface).First().ToolTip!.ToString()!.Contains("按 1 打开", StringComparison.Ordinal),
            "Removing a legacy digit binding did not immediately update both icon and number tooltips.");
        var scene = Find<Canvas>(fixture.Surface, "SceneCanvas");
        var tile = fixture.Model.Tiles.Single();
        var sceneButton = Descendants<HexTileButton>(scene).Single();
        Require(fixture.Window.BeginTilePress(sceneButton, tile, new(tile.Placement.Center.X, tile.Placement.Center.Y)),
            "Recent key check could not create its off-screen pending hold fixture.");
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false)),
            "A recent digit launched while an application/category hold was pending.");
        fixture.Surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.NumPad1) { RoutedEvent = Keyboard.PreviewKeyDownEvent }); Pump();
        Require(!fixture.Window.HasTilePress && fixture.Launcher.Opened.Count == 0,
            "Numeric key cancellation of a pending hold also launched a recent application.");
        fixture.Model.OpenSettings(); Arrange(fixture.Surface);
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false)) && RecentButtons(fixture.Surface).All(button => !button.IsEnabled),
            "Recent applications remain active underneath settings.");
        fixture.Model.CloseSettings(); fixture.Model.ToggleEditing(); Arrange(fixture.Surface);
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false)) && RecentButtons(fixture.Surface).All(button => !button.IsEnabled),
            "Recent applications remain active during layout editing.");
        fixture.Model.ToggleEditing(); fixture.Model.Hide();
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.NumPad1, ModifierKeys.None, false)) && fixture.Launcher.Opened.Count == 0,
            "Hidden launcher accepted recent application activation.");
        if (SystemParameters.ClientAreaAnimation)
        {
            using var animated = new Fixture(new() { Layout = new() { AnimationMilliseconds = 2000 } }, animationsEnabled: true);
            Require(!Complete(animated.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)) && animated.Launcher.Opened.Count == 0,
                "Recent digit activated while the category scene was expanding.");
        }
    }

    private static void CheckEmptyAndDemo(string output)
    {
        using (var fixture = new Fixture(empty: true))
        {
            Capture(fixture.Surface, 640, 480, Path.Combine(output, "recent-applications-empty.png"));
            Require(Find<TextBlock>(fixture.Surface, "RecentEmptyText").Visibility == Visibility.Visible &&
                RecentButtons(fixture.Surface).Count() == 0 && Find<Border>(fixture.Surface, "RecentRail").ActualHeight == fixture.Model.RecentRailHeight &&
                Find<StackPanel>(fixture.Surface, "RecentApplicationsPanel").Children.Count == 10,
                "First-use recent applications did not retain ten complete empty slots.");
            fixture.Window.TryActivateRecentByKeyAsync(Key.D0, ModifierKeys.None, false).GetAwaiter().GetResult();
            Require(fixture.Launcher.Opened.Count == 0, "An empty recent slot launched an unrelated application.");
        }
        using var demo = new Fixture(isDemo: true);
        Require(Complete(demo.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)) && demo.Launcher.Opened.Count == 0,
            "Recent digit in demonstration mode reached the launcher.");
        RecentButtons(demo.Surface).Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Require(demo.Launcher.Opened.Count == 0 && demo.Model.Status.Contains("布局演示", StringComparison.Ordinal),
            "Recent icon in demonstration mode reached the launcher.");
    }

    private static void CheckPreparedExit()
    {
        using var fixture = new Fixture();
        var item = fixture.Model.RecentApplications[0].Item;
        fixture.Runtime.PendingPreparation = new TaskCompletionSource<PreparedApplication>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = fixture.Model.ActivateRecentApplicationAsync(item.Id);
        Require(fixture.Model.IsActivationPanelOpen, "Prepared-exit check did not suspend its fixture launch request.");
        fixture.Window.PrepareQuit();
        fixture.Window.OpenOverlay(); fixture.Window.ToggleOverlay(); fixture.Window.ActivateExistingOverlay();
        Require(fixture.Model.Session.Stage == LauncherStage.Hidden && !fixture.Window.IsVisible,
            "Prepared shutdown reopened the launcher while pending writes were being drained.");
        fixture.Runtime.PendingPreparation.SetResult(new(item, @"C:\Fixture\NeverRun.exe"));
        Complete(pending);
        Require(fixture.Launcher.Opened.Count == 0, "A late prepared application launched after shutdown began.");
        // Even a direct model rebuild during disposal cannot reenable the window's actions.
        fixture.Model.Open(); Arrange(fixture.Surface);
        Require(!Complete(fixture.Window.TryActivateRecentByKeyAsync(Key.D1, ModifierKeys.None, false)),
            "Prepared shutdown accepted a recent digit after a late scene rebuild.");
        RecentButtons(fixture.Surface).First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RecentNumberButtons(fixture.Surface).First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        fixture.Window.OpenOverlay(); fixture.Window.ToggleOverlay(); fixture.Window.ActivateExistingOverlay();
        Require(fixture.Launcher.Opened.Count == 0 && !fixture.Window.IsVisible,
            "Prepared shutdown accepted recent icon/number activation or reopened the window.");
    }

    private sealed class Fixture : IDisposable
    {
        internal LaunchFixture Launcher { get; } = new();
        internal RuntimeFixture Runtime { get; } = new();
        internal MainViewModel Model { get; }
        internal MainWindow Window { get; }
        internal FrameworkElement Surface => Window.SnapshotSurface;
        internal Fixture(LauncherSettings? overrides = null, bool isDemo = false, bool empty = false, bool animationsEnabled = false, int recentCount = 10)
        {
            var catalog = new CatalogSnapshot([new("recent", "最近应用分类", "#73A6BB")],
                Enumerable.Range(0, 24).Select(index => new LauncherItem("app:" + index, "应用完整名称 " + index, "recent", "fixture",
                    new(LaunchTargetKind.Executable, @"C:\Fixture\NeverRun.exe"), true)).ToArray());
            var settings = (overrides ?? new()) with
            {
                RecentApplicationIds = empty ? [] : Enumerable.Range(0, recentCount).Select(index => "app:" + index).ToArray(),
                MediaLibraryInitialized = true, MediaLibrary = [new("documents", "文档", @"C:\Fixture\Documents")]
            };
            Model = new(catalog, settings, new HoneycombLayoutEngine(), Launcher, isDemo,
                [new("app:0") { CustomIconPath = "shortcuts/icons/custom/recent-fixture.png" }], runtime: Runtime)
            {
                SaveRecentApplications = _ => Task.CompletedTask,
                SaveLayoutAsync = _ => Task.CompletedTask,
                IconStore = new IconStoreFixture()
            };
            Window = new(Model, new NoPointer(), animationsEnabled: animationsEnabled, icons: new NativeIconFixture());
            Model.Open(); Arrange(Surface); Complete(Model.RefreshRuntimeStateAsync());
        }
        public void Dispose() => Window.Quit();
    }

    private sealed class LaunchFixture : IApplicationLauncher
    { internal List<string> Opened { get; } = []; public void Launch(LauncherItem item) => Opened.Add(item.Id); }
    private sealed class NoPointer : IPointerController
    { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Recent checks must not move the cursor."); }
    private sealed class RuntimeFixture : IApplicationRuntime
    {
        internal int Presence = 1;
        internal TaskCompletionSource<PreparedApplication>? PendingPreparation;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) =>
            PendingPreparation?.Task ?? Task.FromResult(new PreparedApplication(item, @"C:\Fixture\NeverRun.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>([]);
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Recent checks must not activate real windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(items.ToDictionary(item => item.Id,
                item => new ApplicationRuntimePresence(@"C:\Fixture\NeverRun.exe", Presence > 0 && item.Id == "app:0" ? 1 : 0, Presence > 0 && item.Id == "app:1")));
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }
    private sealed class NativeIconFixture : IApplicationIconProvider
    { public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken token = default) => Task.FromResult<byte[]?>(Png(Colors.Lime)); }
    private sealed class IconStoreFixture : IApplicationIconStore
    {
        public Task<string> CaptureAsync(string source, CancellationToken token = default) => throw new InvalidOperationException("Recent checks do not capture user images.");
        public Task<byte[]?> ReadAsync(string path, CancellationToken token = default) => Task.FromResult<byte[]?>(Png(Colors.Magenta));
        public Task DeleteAsync(string path, CancellationToken token = default) => throw new InvalidOperationException("Recent checks do not delete user images.");
    }

    private static Color TileColor(HexTileButton button)
    {
        var presenter = (ContentControl)typeof(HexTileButton).GetField("_iconPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(button)!;
        var image = presenter.Content as Image ?? throw new InvalidOperationException("Recent fixture tile has no image.");
        Require(image.Opacity == 1, "Recent icon local opacity changed.");
        var converted = new FormatConvertedBitmap((BitmapSource)image.Source, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4]; converted.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
    private static Size TileIconSize(HexTileButton button)
    {
        var presenter = (ContentControl)typeof(HexTileButton).GetField("_iconPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(button)!;
        var image = presenter.Content as Image ?? throw new InvalidOperationException("Application comparison tile has no fixture image.");
        return new(image.Width, image.Height);
    }
    private static byte[] Png(Color color)
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { color.B, color.G, color.R, color.A }, 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private static IEnumerable<HexTileButton> RecentButtons(DependencyObject root) => Descendants<HexTileButton>(root)
        .Where(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button).StartsWith("recent:", StringComparison.Ordinal));
    private static IEnumerable<Button> RecentNumberButtons(DependencyObject root) => Descendants<Button>(root)
        .Where(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button).StartsWith("recent-number:", StringComparison.Ordinal));
    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement => Descendants<T>(root).Single(element => element.Name == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
    private static void Until(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
        Require(condition(), message); Pump();
    }
    private static bool Complete(Task<bool> task) { Complete((Task)task); return task.GetAwaiter().GetResult(); }
    private static void Complete(Task task) { Until(() => task.IsCompleted, "Recent fixture task timed out."); task.GetAwaiter().GetResult(); }
    private static void Arrange(FrameworkElement surface, int width = 960, int height = 600)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var stream = File.Create(path); encoder.Save(stream);
    }
}
