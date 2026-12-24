using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class SymbolSearchChecks
{
    internal static void Run(string output)
    {
        CheckNavigationAndLaunchGuard(output);
        CheckTextAndContextGuards();
        CheckModifiedSearchKeyRouting();
        Console.WriteLine("PASS: semicolon number/symbol search, Unicode prefixes, grouped keyboard navigation, editor return, text/panel/lock/recording guards, modified shortcut routing and recent digits; fixture launches only.");
    }

    private static void CheckNavigationAndLaunchGuard(string output)
    {
        using var fixture = new Fixture();
        var model = fixture.Model;
        var surface = fixture.Surface;
        Require(fixture.KeyDown(Key.Oem1).Handled, "Semicolon was not handled by the scene's actual key route.");
        Require(model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == ';', "Semicolon did not enter the number/symbol search.");
        var expected = fixture.Items.Where(item => item.Id.StartsWith("symbol:", StringComparison.Ordinal)).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        Require(model.Tiles.Select(tile => tile.Id).ToHashSet(StringComparer.Ordinal).SetEquals(expected),
            "Symbol search omitted whitespace/full-width/emoji/number prefixes or included letter-only applications.");
        Require(model.SearchGroups.Count == 2 && model.SearchGroups.Sum(group => group.Count) == expected.Count && fixture.Launcher.Opened.Count == 0,
            "Symbol matches were lost or not grouped by category.");
        var firstGroup = model.Tiles.Where(tile => tile.Item!.CategoryId == "work").ToArray();
        var lastGroup = model.Tiles.Where(tile => tile.Item!.CategoryId == "network").ToArray();
        Require(firstGroup.Max(tile => tile.Placement.Center.Y) < lastGroup.Min(tile => tile.Placement.Center.Y) &&
            model.SearchGroups[0].Heading.Y < firstGroup.Min(tile => tile.Placement.Center.Y) &&
            model.SearchGroups[1].Heading.Y < lastGroup.Min(tile => tile.Placement.Center.Y), "Category titles or symbol result rows overlap.");
        var ordered = Ordered(model);
        var firstId = ordered[0].Id;
        Require(model.KeyboardTileId == firstId && model.HasKeyboardSelection, "A new symbol query did not select its first result.");
        Capture(surface, 1280, 800, Path.Combine(output, "symbol-search.png"));
        CheckSelectedBounds(fixture);
        Capture(surface, 640, 480, Path.Combine(output, "symbol-search-compact-first.png"));
        CheckSelectedBounds(fixture);

        var firstButton = SceneButtons(fixture).Single(button => button.IsKeyboardSelected);
        var originalTiles = model.Tiles;
        fixture.KeyDown(Key.Oem1);
        Require(model.KeyboardTileId == ordered[1].Id && !firstButton.IsKeyboardSelected &&
            SceneButtons(fixture).Contains(firstButton) && ReferenceEquals(originalTiles, model.Tiles), "Repeated semicolon rebuilt tiles or did not advance selection.");
        Require(fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.Shift, false) && model.KeyboardTileId == firstId,
            "Shift-semicolon did not reverse the current result selection.");
        Require(fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.None, true) && model.KeyboardTileId == firstId,
            "Semicolon auto-repeat advanced selection.");
        foreach (var modifiers in new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Windows })
            Require(!fixture.Window.SearchByKey(Key.Oem1, modifiers, false) && model.KeyboardTileId == firstId,
                "A modified system semicolon combination entered scene search.");
        fixture.KeyDown(Key.Left);
        Require(model.KeyboardTileId == firstId, "Left wrapped beyond the first symbol row.");
        fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.Shift, false);
        fixture.KeyDown(Key.Oem1);
        Capture(surface, 640, 480, Path.Combine(output, "symbol-search-compact-wrap.png"));
        Require(model.KeyboardTileId == firstId && Named<ScrollViewer>(fixture, "SceneScroller").VerticalOffset <= 1,
            "Forward wrapping applied an obsolete pending scroll.");
        fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.Shift, false);
        Capture(surface, 640, 480, Path.Combine(output, "symbol-search-compact-last.png"));
        Require(model.KeyboardTileId == "symbol:emoji" && Named<ScrollViewer>(fixture, "SceneScroller").VerticalOffset > 0,
            "Reverse wrapping did not select and reveal the final category.");
        CheckSelectedBounds(fixture);
        var selected = SceneButtons(fixture).Single(button => button.IsKeyboardSelected);
        var outline = (System.Windows.Shapes.Path)selected.Template.FindName("Hexagon", selected);
        Require(outline.StrokeThickness == 3 && outline.Stroke is SolidColorBrush { Color.R: 146, Color.G: 240, Color.B: 220 } &&
            Named<TextBlock>(fixture, "KeyboardSelectionText").Text.Contains("🎮示例", StringComparison.Ordinal), "Symbol keyboard selection lacks its outline or readable name.");
        fixture.KeyDown(Key.Left); fixture.KeyDown(Key.Right);
        Require(model.KeyboardTileId == "symbol:emoji", "Horizontal navigation wrapped a single-item category.");
        fixture.KeyDown(Key.Up);
        Require(model.KeyboardTile?.Item?.CategoryId == "work", "Up did not cross the preceding symbol category heading.");
        fixture.KeyDown(Key.Down);
        Require(model.KeyboardTileId == "symbol:emoji", "Down did not cross the next symbol category heading.");

        RightClick(Descendants<System.Windows.Shapes.Path>(selected).First());
        Require(model.IsApplicationSettingsOpen && model.IsApplicationContextMenuOpen && model.ApplicationSettingsName == "🎮示例", "Symbol result right-click did not open its original application context menu.");
        Named<Button>(fixture, "OpenInputSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Require(model.IsApplicationDetailSettingsOpen && model.IsInputDetailSection, "Input settings entry did not open the expanded detail window.");
        var editor = Named<TextBox>(fixture, "InputExecutableBox");
        var editingKey = fixture.KeyDown(Key.Oem1, editor);
        Require(!editingKey.Handled && model.KeyboardTileId == "symbol:emoji", "Application settings intercepted a typed semicolon.");
        FocusManager.SetFocusedElement(fixture.Window, editor);
        fixture.KeyDown(Key.Escape, editor); Pump();
        Require(!model.IsApplicationSettingsOpen && model.Session.SearchInitial == ';' && model.KeyboardTileId == "symbol:emoji",
            "Closing the editor discarded symbol search or selection.");
        fixture.KeyDown(Key.Oem1);
        Require(model.KeyboardTileId == firstId && ReferenceEquals(FocusManager.GetFocusedElement(fixture.Window), surface),
            "Semicolon cycling or scene focus failed after closing application settings.");
        fixture.KeyDown(Key.A);
        Require(model.Session.SearchInitial == 'A' && model.KeyboardTileId == "alpha", "Switching symbol search to a letter did not select the first letter match.");
        fixture.KeyDown(Key.Oem1);
        Require(model.Session.SearchInitial == ';' && model.KeyboardTileId == firstId, "Switching back from a letter did not select the first symbol match.");

        fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.Shift, false);
        fixture.KeyDown(Key.Enter);
        Until(() => model.IsLaunchPromptOpen && !model.IsCheckingNetwork, "Symbol Enter did not finish its network fixture check.");
        Require(fixture.Network.Reads == 1 && fixture.Launcher.Opened.Count == 0 && !model.CanBypassNetwork,
            "Enter on a symbol result bypassed its strict network condition.");
        var heldEnter = fixture.KeyDown(Key.Enter);
        Require(heldEnter.Handled && fixture.Launcher.Opened.Count == 0 && model.IsLaunchPromptOpen,
            "Held scene Enter leaked into the network prompt.");
        Require(!fixture.KeyDown(Key.Oem1).Handled && model.KeyboardTileId == "symbol:emoji", "A network prompt allowed symbol cycling.");
        fixture.KeyUp(Key.Enter); fixture.KeyDown(Key.Escape); Pump();
        Require(!model.IsLaunchPromptOpen && model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == ';' &&
            model.KeyboardTileId == "symbol:emoji" && fixture.Launcher.Opened.Count == 0, "Network cancellation lost symbol search or launched its blocked target.");
        fixture.KeyDown(Key.Oem1); fixture.KeyDown(Key.Enter); fixture.KeyUp(Key.Enter);
        Until(() => model.Session.Stage == LauncherStage.Hidden, "Released Enter did not complete the unrestricted symbol fixture launch.");
        Require(fixture.Launcher.Opened.SequenceEqual(new[] { firstId }), "Symbol Enter did not launch exactly the selected fixture application.");
    }

    private static void CheckTextAndContextGuards()
    {
        using var fixture = new Fixture();
        var model = fixture.Model;
        fixture.KeyDown(Key.Oem1);
        var selected = model.KeyboardTileId;
        var root = (Grid)fixture.Surface;
        var text = new TextBox { Text = "input;still editable" };
        var password = new PasswordBox { Password = "fixture;password" };
        var combo = new ComboBox { IsEditable = true, Text = "editable;choice" };
        foreach (var control in new FrameworkElement[] { text, password, combo })
        {
            // Attach to the real routed-key ancestry, without showing or focusing a native window.
            Grid.SetRowSpan(control, 3); root.Children.Add(control); Arrange(root, 640, 480);
            var key = fixture.KeyDown(Key.Oem1, control);
            Require(!key.Handled && model.Session.SearchInitial == ';' && model.KeyboardTileId == selected,
                $"Actual scene routing stole semicolon input from {control.GetType().Name}.");
            root.Children.Remove(control);
        }
        Require(text.Text == "input;still editable" && password.Password == "fixture;password" && combo.Text == "editable;choice",
            "Search handling changed an editor's text.");
        Require(model.OpenSettings(), "The settings fixture did not open.");
        Require(!fixture.KeyDown(Key.Oem1).Handled && !fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.None, false) && model.KeyboardTileId == selected,
            "Unified settings allowed a scene semicolon action.");
        model.CloseSettings(); Pump();
        Complete(model.OpenApplicationSettingsAsync(model.KeyboardTile!));
        Require(!fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.None, false) && model.KeyboardTileId == selected,
            "Application settings allowed a scene semicolon action.");
        model.CloseApplicationSettings(); Pump();

        model.IsRecordingShortcut = true;
        Require(!fixture.KeyDown(Key.Oem1).Handled && !fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.None, false) && model.KeyboardTileId == selected,
            "Shortcut recording allowed symbol search.");
        model.IsRecordingShortcut = false;

        model.Back(); model.ToggleEditing();
        Require(model.IsEditing && !fixture.KeyDown(Key.Oem1).Handled && model.Session.Stage == LauncherStage.Overview,
            "Layout editing allowed symbol search.");
        model.ToggleEditing(); model.Expand("work");
        Require(!fixture.KeyDown(Key.Oem1).Handled && model.Session.Stage == LauncherStage.Category, "An expanded category allowed overview-only symbol search.");
        model.Back(); model.Hide();
        Require(!fixture.KeyDown(Key.Oem1).Handled && model.Session.Stage == LauncherStage.Hidden, "A hidden launcher reopened through semicolon.");
        model.Open(); fixture.Locked = true;
        Require(!fixture.KeyDown(Key.Oem1).Handled && model.Session.Stage == LauncherStage.Overview, "Symbol search bypassed the screen-lock guard.");
        fixture.Locked = false;
        Require(fixture.KeyDown(Key.Oem1).Handled && model.Session.SearchInitial == ';', "Symbol search did not resume after the lock guard cleared.");

        fixture.KeyDown(Key.A); fixture.Runtime.WindowCount = 2;
        fixture.KeyDown(Key.Enter); fixture.KeyUp(Key.Enter);
        Until(() => model.IsActivationPanelOpen && model.CanChooseWindow, "The window-choice fixture did not open.");
        Require(!fixture.KeyDown(Key.Oem1).Handled && !fixture.Window.SearchByKey(Key.Oem1, ModifierKeys.None, false) && model.Session.SearchInitial == 'A',
            "A window-choice panel allowed symbol search.");
        fixture.KeyDown(Key.Escape); fixture.Runtime.WindowCount = 0; Pump();
        fixture.KeyDown(Key.Oem1);
        Require(model.Session.SearchInitial == ';' && fixture.Launcher.Opened.Count == 0, "Cancelled window choices did not restore scene searching.");
        var digit = fixture.KeyDown(Key.D1); fixture.KeyUp(Key.D1);
        Until(() => model.Session.Stage == LauncherStage.Hidden, "The recent digit fixture did not complete.");
        Require(digit.Handled && fixture.Launcher.Opened.SequenceEqual(new[] { "alpha" }), "Digit 1 stopped activating its recent entry after symbol search.");
    }

    private static void CheckModifiedSearchKeyRouting()
    {
        // The event route and SearchByKey share this predicate. Modifier states are
        // checked directly here instead of injecting Ctrl/Alt/Win into the desktop.
        foreach (var key in new[] { Key.Oem1, Key.W })
        {
            Require(NebulaLauncher.App.MainWindow.IsSearchKey(key, ModifierKeys.None) &&
                NebulaLauncher.App.MainWindow.IsSearchKey(key, ModifierKeys.Shift), "A bare or Shift search key lost its scene route.");
            foreach (var modifiers in new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Windows, ModifierKeys.Control | ModifierKeys.Shift })
                Require(!NebulaLauncher.App.MainWindow.IsSearchKey(key, modifiers), "A customized modified key would be swallowed by the search branch.");
            var virtualKey = key == Key.Oem1 ? 0xBAu : 0x57u;
            var scene = ShortcutConfiguration.Defaults.Scene with
            {
                PageDown = new(HotkeyModifiers.Control, virtualKey),
                PageUp = new(HotkeyModifiers.Alt, virtualKey)
            };
            (ShortcutConfiguration.Defaults with { Scene = scene }).Validate();
            Require(scene.Match(virtualKey, HotkeyModifiers.Control) == SceneShortcutCommand.PageDown &&
                scene.Match(virtualKey, HotkeyModifiers.Alt) == SceneShortcutCommand.PageUp,
                "Modified letter/semicolon page commands lost their configurable mapping.");
        }
    }

    private static void CheckSelectedBounds(Fixture fixture)
    {
        var selected = SceneButtons(fixture).Single(button => button.IsKeyboardSelected);
        var bounds = selected.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(0, 0, selected.ActualWidth, selected.ActualHeight));
        var scroller = Named<ScrollViewer>(fixture, "SceneScroller");
        var sceneBounds = scroller.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(0, 0, scroller.ActualWidth, scroller.ActualHeight));
        var rail = Named<Border>(fixture, "RecentRail");
        var railBounds = rail.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(0, 0, rail.ActualWidth, rail.ActualHeight));
        Require(bounds.Top >= railBounds.Bottom - 1 && bounds.Bottom <= sceneBounds.Bottom + 1,
            "Selected symbol result overlaps the reserved recent row or lies outside the visible scene.");
        var recentPanel = Named<StackPanel>(fixture, "RecentApplicationsPanel");
        Require(recentPanel.Children.Count == 10 && Math.Abs(rail.ActualHeight - fixture.Model.RecentRailHeight) < 0.1,
            "Symbol search changed the ten recent slots or their reserved height.");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly HwndSource _keySource = new(new HwndSourceParameters("Nebula symbol-search fixture") { Width = 0, Height = 0, WindowStyle = 0 });
        internal LaunchFixture Launcher { get; } = new();
        internal NetworkFixture Network { get; } = new();
        internal RuntimeFixture Runtime { get; } = new();
        internal LauncherItem[] Items { get; }
        internal MainViewModel Model { get; }
        internal NebulaLauncher.App.MainWindow Window { get; }
        internal FrameworkElement Surface => Window.SnapshotSurface;
        internal bool Locked { get; set; }

        internal Fixture()
        {
            var categories = new[] { new Category("work", "办公学习", "#73A6BB"), new Category("network", "网络通讯", "#79BDAD") };
            Items = Enumerable.Range(0, 72).Select(index => Item($"symbol:number{index:00}", $"{index:00} 工具", "work"))
                .Concat(new[] {
                    Item("symbol:space", "\t  9 空白前缀", "work"), Item("symbol:wide", "１２３工具", "work"),
                    Item("symbol:punctuation", "！工具", "work"), Item("symbol:hash", "#工具", "work"),
                    Item("symbol:roman", "Ⅷ工具", "work"), Item("symbol:emoji", "🎮示例", "network"),
                    Item("alpha", "Alpha", "work"), Item("beta", "Beta", "work"), Item("word", "Word", "work"),
                    Item("wechat", "微信", "network") }).ToArray();
            var input = new InputFixture();
            Model = new(new(categories, Items), new() { RecentApplicationIds = ["alpha"], MediaLibraryInitialized = true },
                new HoneycombLayoutEngine(), Launcher, false, [new("symbol:emoji", NetworkRule: new(NetworkConditionKind.ProxyOff))],
                networkEnvironment: Network, inputMethods: input, runtime: Runtime)
            { SaveRecentApplications = _ => Task.CompletedTask, SaveLayoutAsync = _ => Task.CompletedTask };
            Window = new(Model, new NoPointer(), animationsEnabled: false, inputMethods: input) { ScreenLocked = () => Locked };
            Model.Open(); Arrange(Surface, 1280, 800);
        }
        internal KeyEventArgs KeyDown(Key key, UIElement? recipient = null) => Raise(key, Keyboard.PreviewKeyDownEvent, recipient);
        internal KeyEventArgs KeyUp(Key key) => Raise(key, Keyboard.PreviewKeyUpEvent, null);
        private KeyEventArgs Raise(Key key, RoutedEvent routedEvent, UIElement? recipient)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, _keySource, 0, key) { RoutedEvent = routedEvent };
            (recipient ?? Surface).RaiseEvent(args); return args;
        }
        public void Dispose() { Window.Quit(); _keySource.Dispose(); }
        private static LauncherItem Item(string id, string name, string category) => new(id, name, category, "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\NeverRun.exe"));
    }

    private sealed class LaunchFixture : IApplicationLauncher
    { internal List<string> Opened { get; } = []; public void Launch(LauncherItem item) => Opened.Add(item.Id); }
    private sealed class NoPointer : IPointerController
    { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Symbol checks must not move the real cursor."); }
    private sealed class NetworkFixture : INetworkEnvironment
    {
        internal int Reads { get; private set; }
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
        { Reads++; return Task.FromResult(new NetworkEnvironmentState(true, false, "rule", [])); }
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Symbol checks must not change the real proxy.");
    }
    private sealed class RuntimeFixture : IApplicationRuntime
    {
        internal int WindowCount { get; set; }
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Task.FromResult(new PreparedApplication(item, @"C:\Fixture\NeverRun.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>(
            Enumerable.Range(1, WindowCount).Select(index => new ApplicationWindow(index.ToString(), "Fixture " + index, path, 1)).ToArray());
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Symbol checks must not activate real windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }
    private sealed class InputFixture : IInputMethodController
    {
        public IReadOnlyList<InputMethodProfile> GetProfiles() => [new("fixture-english", "English fixture")];
        public IDisposable BeginLauncherEnglish() => new Scope();
        public bool Apply(ForegroundApplication foreground, string profileId, out string? error)
        { error = null; throw new InvalidOperationException("Symbol checks must not switch real input methods."); }
        private sealed class Scope : IDisposable { public void Dispose() { } }
    }

    private static SceneTile[] Ordered(MainViewModel model) => model.Tiles.OrderBy(tile => tile.Placement.Center.Y).ThenBy(tile => tile.Placement.Center.X).ToArray();
    private static IEnumerable<HexTileButton> SceneButtons(Fixture fixture) => Descendants<HexTileButton>(Named<Canvas>(fixture, "SceneCanvas"));
    private static T Named<T>(Fixture fixture, string name) where T : FrameworkElement => (T)fixture.Window.FindName(name);
    private static void RightClick(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent });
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
    private static void Complete(Task task) { Until(() => task.IsCompleted, "Symbol fixture task timed out."); task.GetAwaiter().GetResult(); }
    private static void Arrange(FrameworkElement surface, int width, int height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
}
