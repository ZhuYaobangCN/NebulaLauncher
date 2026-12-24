using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class TilePointerActionsChecks
{
    internal static void Run(string output)
    {
        CheckDelete(output);
        CheckDeleteFailure(output);
        CheckAdministratorAction(output, false);
        CheckAdministratorAction(output, true);
        CheckAdministratorUnavailable();
        CheckAdministratorCancellationAndLock();
        CheckAdministratorKeyboardDrain();
        CheckShortPress();
        CheckHoldOverview(output);
        CheckHoldApplication(output, false);
        CheckHoldApplication(output, true);
        CheckPressCancellation();
        Console.WriteLine("PASS: application context deletion, one-time administrator actions, unavailable entrances, cancellation/lock guards, undo/restoration, hold-to-edit boundaries, grab offset and atomic drops; all input and launches use fixtures.");
    }

    private static CatalogSnapshot Catalog() => new(
        [new("work", "办公学习", "#73A6BB"), new("network", "网络通讯", "#79BDAD")],
        [new("word", "Word", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\word.exe"), true),
         new("writer", "Writer", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\writer.exe"), true),
         new("wechat", "微信", "network", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\wechat.exe"), true)]);

    private static void CheckDelete(string output)
    {
        using var fixture = new Fixture();
        var model = fixture.Model;
        model.Expand("work");
        Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        Require(model.IsApplicationSettingsOpen && model.ApplicationSettingsName == "Word", "Application right-click did not open the selected editor.");
        var delete = Find<Button>(fixture.Surface, "DeleteApplicationButton");
        Require(delete.IsEnabled && Equals(delete.Content, "删除"), "Application editor does not expose its enabled delete action.");
        Capture(fixture.Surface, 960, 600, Path.Combine(output, "application-context-delete.png"));
        Capture(fixture.Surface, 640, 480, Path.Combine(output, "application-context-delete-compact.png"));
        Require(delete.ActualWidth >= 30 && delete.ActualHeight >= 20 && Find<Border>(fixture.Surface, "ApplicationSettingsPanel").ActualHeight <= 432,
            "Delete action or application settings does not fit a compact window.");
        Click(delete);
        Require(!model.IsApplicationSettingsOpen && model.Session is { Stage: LauncherStage.Category, ActiveCategoryId: "work" } && !model.IsEditing,
            "Successful deletion did not return to the original category.");
        Require(model.Tiles.All(t => t.Id != "word") && model.HiddenEntries.Any(e => e.Key == "word" && !e.IsCategory) && model.ShowQuickUndo,
            "Delete did not hide the application reversibly or reveal quick undo.");
        Require(fixture.Saves.Count == 1 && fixture.Saves[0] is [ { ItemId: "word", Hidden: true } ] && fixture.Launcher.Count == 0,
            "Delete changed more than its application visibility or launched a target.");
        Click(Find<Button>(fixture.Surface, "QuickUndoButton"));
        Require(model.Tiles.Any(t => t.Id == "word") && model.HiddenEntries.All(e => e.Key != "word") && model.Session.Stage == LauncherStage.Category,
            "Quick undo did not restore the deleted application in its category.");

        model.Back();
        Require(model.SearchInitial('W'), "Fixture search did not start.");
        Arrange(fixture.Surface);
        RightClick(fixture.Button("wechat"));
        Click(Find<Button>(fixture.Surface, "DeleteApplicationButton"));
        Require(model.Session is { Stage: LauncherStage.Search, SearchInitial: 'W' } && model.Tiles.All(t => t.Id != "wechat") && !model.IsApplicationSettingsOpen,
            "Deleting a search result lost its initial or returned to another scene.");
        model.OpenSettings();
        var hidden = model.HiddenEntries.Single(e => e.Key == "wechat");
        Require(Complete(model.RestoreEntryAsync(hidden)), "Settings restoration did not restore a context-deleted application.");
        Require(model.IsSettingsOpen && model.Session.Stage == LauncherStage.Search && model.Tiles.Any(t => t.Id == "wechat"),
            "Restoration interrupted search or closed unified settings.");
        model.CloseSettings();
        Require(fixture.Launcher.Count == 0, "Deletion or restoration leaked an application launch.");
    }

    private static void CheckDeleteFailure(string output)
    {
        using var fixture = new Fixture();
        fixture.Model.Expand("work");
        Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        fixture.Model.SaveLayoutAsync = _ => throw new IOException("fixture visibility save failure");
        Click(Find<Button>(fixture.Surface, "DeleteApplicationButton"));
        Require(fixture.Model.IsApplicationSettingsOpen && fixture.Model.ApplicationSettingsName == "Word" && fixture.Model.Tiles.Any(t => t.Id == "word") &&
            fixture.Model.HiddenEntries.Count == 0 && !fixture.Model.ShowQuickUndo && Find<Button>(fixture.Surface, "DeleteApplicationButton").IsEnabled,
            "Failed deletion closed the editor, hid the application, added history or disabled retry.");
        Capture(fixture.Surface, 640, 480, Path.Combine(output, "application-context-delete-failure.png"));
    }

    private static void CheckAdministratorAction(string output, bool search)
    {
        var runtime = new AdministratorRuntime();
        var catalog = Catalog() with { Items = Catalog().Items.Select(item => item with { IsDemo = false }).ToArray() };
        var saved = new UserCustomization("word") { LaunchOptions = new()
            { Arguments = "--saved", WorkingDirectory = @"C:\Fixture", PreferExistingWindow = true } };
        using var fixture = new Fixture(runtime, catalog, [saved]);
        var model = fixture.Model;
        if (search) model.SearchInitial('W'); else model.Expand("work");
        Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        var run = Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton");
        Require(model.IsApplicationSettingsOpen && run.IsEnabled && Equals(run.Content, "以管理员身份运行"),
            "Application right-click does not expose the one-time administrator action.");
        Capture(fixture.Surface, 640, 480, Path.Combine(output, search ? "application-context-admin-search.png" : "application-context-admin-compact.png"));
        var panel = Find<Border>(fixture.Surface, "ApplicationSettingsPanel");
        var bounds = run.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, run.ActualWidth, run.ActualHeight));
        Require(run.ActualWidth >= 100 && run.ActualHeight >= 20 && bounds.Left >= 0 && bounds.Top >= 0 &&
            bounds.Right <= panel.ActualWidth && bounds.Bottom <= panel.ActualHeight,
            "Administrator action does not fit inside the compact application editor.");

        // The immediate action must use persisted options rather than this unrelated unsaved draft.
        model.LaunchArguments = "--unsaved";
        Click(run);
        Require(runtime.Preparations == 1 && runtime.WindowReads == 0 && runtime.Activations == 0 &&
            runtime.Options is { RunAsAdministrator: true, PreferExistingWindow: false, Arguments: "--saved", WorkingDirectory: @"C:\Fixture" },
            "Administrator action did not use saved options or incorrectly inspected/activated existing windows.");
        Require(fixture.Launcher.Count == 1 && fixture.Launcher.LastItem is { Id: "word", Target.RunAsAdministrator: true } &&
            !model.IsApplicationSettingsOpen && model.Session.Stage == LauncherStage.Hidden && fixture.Saves.Count == 0,
            "Administrator action did not request one elevated fixture launch without persisting options.");
        model.Open(); model.Expand("work"); Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        Require(!model.LaunchElevated && model.PreferExistingWindow && model.LaunchArguments == "--saved" &&
            model.LaunchWorkingDirectory == @"C:\Fixture" && fixture.Saves.Count == 0,
            "The one-time action changed saved launch options or retained an unsaved draft.");
    }

    private static void CheckAdministratorUnavailable()
    {
        var ordinary = Catalog() with { Items = Catalog().Items.Select(item => item with { IsDemo = false }).ToArray() };
        var registered = ordinary with { Items = ordinary.Items.Select(item => item.Id == "word"
            ? item with { Target = RegisteredApplicationIdentity.CreateTarget("Fixture.Package_test!App") } : item).ToArray() };
        foreach (var (runtime, catalog) in new (IApplicationRuntime?, CatalogSnapshot)[]
            { (null, ordinary), (new AdministratorRuntime(), Catalog()), (new AdministratorRuntime(), registered) })
        {
            using var fixture = new Fixture(runtime, catalog);
            fixture.Model.Expand("work"); Arrange(fixture.Surface);
            RightClick(fixture.Button("word"));
            var run = Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton");
            Require(!run.IsEnabled && !fixture.Model.CanRunApplicationAsAdministrator &&
                Find<Button>(fixture.Surface, "DeleteApplicationButton").IsEnabled,
                "Unsupported administrator action remained enabled or disabled unrelated context actions.");
            Click(run);
            Require(fixture.Launcher.Count == 0 && fixture.Model.IsApplicationSettingsOpen && fixture.Saves.Count == 0,
                "Invoking an unsupported administrator action launched a target or closed the editor.");
        }
    }

    private static void CheckAdministratorCancellationAndLock()
    {
        var runtime = new AdministratorRuntime();
        var catalog = Catalog() with { Items = Catalog().Items.Select(item => item with { IsDemo = false }).ToArray() };
        using var fixture = new Fixture(runtime, catalog);
        fixture.Model.SearchInitial('W'); Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        var run = Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton");
        fixture.Window.ScreenLocked = () => true;
        Click(run);
        Require(runtime.Preparations == 0 && fixture.Launcher.Count == 0 && fixture.Model.IsApplicationSettingsOpen,
            "Administrator context action ignored the window's input-lock guard.");
        fixture.Window.ScreenLocked = () => false;
        fixture.Launcher.Failure = new System.ComponentModel.Win32Exception(1223);
        Click(run);
        Require(fixture.Launcher.Count == 1 && !fixture.Model.IsApplicationSettingsOpen &&
            fixture.Model.Session is { Stage: LauncherStage.Search, SearchInitial: 'W' } && fixture.Model.KeyboardTileId == "word" &&
            fixture.Model.Status.Length > 0 && fixture.Model.RecentApplications.Count == 0 && fixture.Saves.Count == 0,
            "Cancelling the administrator request lost search context, recorded success or persisted options.");
        Arrange(fixture.Surface); RightClick(fixture.Button("word"));
        Require(Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton").IsEnabled,
            "Cancelled administrator request disabled the next explicit attempt.");
        fixture.Launcher.Failure = null;
        Click(Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton"));
        Require(fixture.Launcher.Count == 2 && fixture.Model.Session.Stage == LauncherStage.Hidden,
            "A cancelled administrator request prevented a later successful explicit attempt.");
    }

    private static void CheckAdministratorKeyboardDrain()
    {
        var runtime = new AdministratorRuntime();
        var catalog = Catalog() with { Items = Catalog().Items.Select(item => item with { IsDemo = false }).ToArray() };
        using var fixture = new Fixture(runtime, catalog, [new("word", NetworkRule: new(NetworkConditionKind.ProxyOff))], new BlockedNetwork());
        using var source = new HwndSource(new HwndSourceParameters("Nebula administrator-key fixture")
            { Width = 0, Height = 0, WindowStyle = 0 });
        fixture.Model.SearchInitial('W'); Arrange(fixture.Surface);
        RightClick(fixture.Button("word"));
        var run = Find<Button>(fixture.Surface, "RunApplicationAsAdministratorButton");
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        run.RaiseEvent(enter); Pump();
        Require(enter.Handled && fixture.Model.IsLaunchPromptOpen && runtime.Preparations == 1 && fixture.Launcher.Count == 0,
            "Enter on the administrator action did not pass through the network guard.");
        var held = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        Find<Button>(fixture.Surface, "LaunchCancelButton").RaiseEvent(held); Pump();
        Require(held.Handled && fixture.Window.IsHeldSceneActivationKey(held) && fixture.Model.IsLaunchPromptOpen && fixture.Launcher.Count == 0,
            "Held administrator Enter escaped into the new network prompt.");
        fixture.Surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyUpEvent });
        Require(!fixture.Window.IsHeldSceneActivationKey(held), "Administrator Enter drain did not end on release.");
        fixture.Model.CancelPendingLaunch();
        Require(fixture.Model.Session.Stage == LauncherStage.Search && fixture.Model.Session.SearchInitial == 'W' && fixture.Saves.Count == 0,
            "Cancelling the keyboard administrator request lost search or persisted options.");
    }

    private static void CheckShortPress()
    {
        using var fixture = new Fixture();
        var tile = fixture.Tile("work");
        var point = Center(tile);
        Require(fixture.Window.BeginTilePress(fixture.Button(tile.Id), tile, point), "Normal category press was rejected.");
        Complete(fixture.Window.FinishTilePressAsync(TimeSpan.FromMilliseconds(120), point, true));
        Require(fixture.Model.Session is { Stage: LauncherStage.Category, ActiveCategoryId: "work" } && !fixture.Model.IsEditing,
            "Short category press did not preserve click expansion.");
        Arrange(fixture.Surface);
        tile = fixture.Tile("word"); point = Center(tile);
        Require(fixture.Window.BeginTilePress(fixture.Button(tile.Id), tile, point), "Normal application press was rejected.");
        Complete(fixture.Window.FinishTilePressAsync(TimeSpan.FromMilliseconds(120), point, true));
        Require(fixture.Launcher.Count == 1 && fixture.Launcher.LastId == "word" && fixture.Model.Session.Stage == LauncherStage.Hidden && !fixture.Window.HasTilePress,
            "Short application press did not execute exactly one guarded fixture launch.");
    }

    private static void CheckHoldOverview(string output)
    {
        using var fixture = new Fixture();
        var original = fixture.Tile("work");
        var point = new Point(original.Placement.Center.X + 12, original.Placement.Center.Y - 7);
        Require(fixture.Window.BeginTilePress(fixture.Button(original.Id), original, point), "Overview hold did not begin.");
        Require(!fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(549), point, true) && !fixture.Model.IsEditing && fixture.Window.HasTilePress,
            "A hold entered editing before the 550 ms boundary.");
        Require(fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), point, true), "A stationary overview hold did not enter editing at 550 ms.");
        Require(fixture.Model.IsEditing && fixture.Model.Session.Stage == LauncherStage.Overview && !fixture.Model.Tiles.Any(t => ReferenceEquals(t, original)),
            "Hold did not replace the category scene in editing mode.");
        Require(Drag(fixture.Window) is { HasMoved: false } drag && drag.Center.DistanceTo(original.Placement.Center) < 0.01,
            "Entering drag jumped the held category or committed a movement before pointer motion.");
        Capture(fixture.Surface, 960, 600, Path.Combine(output, "hold-category-editing.png"));
        Complete(fixture.Window.FinishTileDragAsync());
        Require(fixture.Saves.Count == 0 && fixture.Launcher.Count == 0 && fixture.Model.IsEditing && Drag(fixture.Window) is null,
            "Releasing a stationary hold saved layout or expanded/launched a tile.");

        fixture.Model.ToggleEditing(); Arrange(fixture.Surface);
        var category = fixture.Tile("network");
        point = Center(category);
        Require(fixture.Window.BeginTilePress(fixture.Button(category.Id), category, point), "Second category hold did not begin.");
        Require(fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), point, true), "Second category hold did not enter drag.");
        fixture.Window.UpdateTileDrag(new Point(point.X + 10, point.Y));
        fixture.Window.CancelDrag();
        Require(fixture.Saves.Count == 0 && Drag(fixture.Window) is null, "Cancelling a long-press drag wrote its preview.");
    }

    private static void CheckHoldApplication(string output, bool search)
    {
        using var fixture = new Fixture();
        if (search) fixture.Model.SearchInitial('W'); else fixture.Model.Expand("work");
        Arrange(fixture.Surface);
        var original = fixture.Tile("word");
        var pointer = new Point(original.Placement.Center.X + 11, original.Placement.Center.Y - 6);
        Require(fixture.Window.BeginTilePress(fixture.Button(original.Id), original, pointer), "Application hold did not begin.");
        Require(fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), pointer, true), "Application hold did not enter drag.");
        Require(fixture.Model.IsEditing && fixture.Model.Session is { Stage: LauncherStage.Category, ActiveCategoryId: "work" } &&
            !fixture.Model.Tiles.Any(t => ReferenceEquals(t, original)), "Application hold did not enter its category editing scene.");
        Require(Drag(fixture.Window) is { HasMoved: false } initial && initial.Center.DistanceTo(original.Placement.Center) < 0.01,
            "Search/category scene replacement changed the held tile's visual grab point.");
        var target = fixture.Tile("writer");
        var drop = new Point(target.Placement.Center.X + 11, target.Placement.Center.Y - 6);
        fixture.Window.UpdateTileDrag(drop);
        Require(Drag(fixture.Window) is { HasMoved: true } moved && moved.Center.DistanceTo(target.Placement.Center) < 0.01,
            "Drag lost its grab offset when the long hold rebuilt the scene.");
        Capture(fixture.Surface, 960, 600, Path.Combine(output, search ? "hold-search-category-drag.png" : "hold-application-drag.png"));
        Complete(fixture.Window.FinishTileDragAsync());
        Require(fixture.Saves.Count == 1 && fixture.Saves[0].Count == 2 && fixture.Model.ShowQuickUndo && fixture.Launcher.Count == 0,
            "Dropping on an application did not use the existing atomic swap or leaked launch.");
        Require(fixture.Model.Tiles.Single(t => t.Id == "word").Placement.Center.DistanceTo(target.Placement.Center) < 0.01,
            "Held application did not move to its drop cell.");
    }

    private static void CheckPressCancellation()
    {
        using var fixture = new Fixture();
        void Begin()
        {
            fixture.Model.Open(); fixture.Model.Expand("work"); Arrange(fixture.Surface);
            var tile = fixture.Tile("word");
            Require(fixture.Window.BeginTilePress(fixture.Button(tile.Id), tile, Center(tile)), "Cancellation fixture press did not begin.");
        }
        Begin();
        var point = Center(fixture.Tile("word"));
        Require(!fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(120), new(point.X + 32, point.Y), true) && !fixture.Window.HasTilePress,
            "Early pointer movement did not cancel the pending hold.");
        Complete(fixture.Window.FinishTilePressAsync(TimeSpan.FromMilliseconds(150), point, true));
        Require(fixture.Launcher.Count == 0 && !fixture.Model.IsEditing, "An aborted early movement became a click or enabled editing.");
        Begin(); point = Center(fixture.Tile("word"));
        Require(!fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), point, false) && !fixture.Window.HasTilePress,
            "A released button started a delayed long-press drag.");
        Begin(); point = Center(fixture.Tile("word"));
        Require(!fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), point, true, false) && !fixture.Window.HasTilePress,
            "An invalid pointer context started a delayed long-press drag.");
        Begin(); fixture.Window.CancelTilePress();
        Require(!fixture.Window.HasTilePress && Drag(fixture.Window) is null, "Explicit press cancellation retained pointer state.");
        Begin(); fixture.Model.Hide();
        Require(!fixture.Window.HasTilePress && Drag(fixture.Window) is null, "Hiding retained a pending hold or drag.");
        Begin(); fixture.Model.OpenSettings();
        Require(!fixture.Window.HasTilePress && Drag(fixture.Window) is null, "Opening settings retained a pending hold.");
        fixture.Model.CloseSettings();
        Begin(); fixture.Model.Back();
        Require(!fixture.Window.HasTilePress && Drag(fixture.Window) is null, "Scene replacement retained a pending hold.");
        Begin(); point = Center(fixture.Tile("word"));
        Complete(fixture.Window.FinishTilePressAsync(TimeSpan.FromMilliseconds(120), point, false));
        Require(fixture.Launcher.Count == 0 && !fixture.Window.HasTilePress, "Releasing outside a tile launched its application.");
        Begin(); point = Center(fixture.Tile("word"));
        fixture.Window.ScreenLocked = () => true;
        Require(!fixture.Window.AdvanceTilePress(TimeSpan.FromMilliseconds(550), point, true) && !fixture.Model.IsEditing && !fixture.Window.HasTilePress,
            "Temporary input locking did not stop a pending hold.");
        fixture.Window.ScreenLocked = () => false;
        Require(fixture.Saves.Count == 0 && fixture.Launcher.Count == 0, "Cancelled pointer operations saved layout or launched targets.");
    }

    private sealed class Fixture : IDisposable
    {
        public CountingLauncher Launcher { get; } = new();
        public List<IReadOnlyList<UserCustomization>> Saves { get; } = [];
        public MainViewModel Model { get; }
        public NebulaLauncher.App.MainWindow Window { get; }
        public FrameworkElement Surface => Window.SnapshotSurface;
        public Fixture(IApplicationRuntime? runtime = null, CatalogSnapshot? catalog = null, IReadOnlyList<UserCustomization>? customizations = null,
            INetworkEnvironment? network = null)
        {
            Model = new(catalog ?? Catalog(), new(), new HoneycombLayoutEngine(), Launcher, true, customizations, networkEnvironment: network, runtime: runtime)
            { SaveLayoutAsync = changes => { Saves.Add(changes.ToArray()); return Task.CompletedTask; } };
            Window = new(Model, new NeverMove(), false);
            Model.Open(); Arrange(Surface);
        }
        public SceneTile Tile(string id) => Model.Tiles.Single(t => t.Id == id);
        public HexTileButton Button(string id) => Descendants<HexTileButton>(Find<Canvas>(Surface, "SceneCanvas")).Single(b => ((SceneTile)b.Tag).Id == id);
        public void Dispose() { Window.CancelTilePress(); Window.CancelDrag(); Window.Quit(); }
    }

    private sealed class CountingLauncher : IApplicationLauncher
    {
        public int Count; public string? LastId; public LauncherItem? LastItem; public Exception? Failure;
        public void Launch(LauncherItem item) { Count++; LastId = item.Id; LastItem = item; if (Failure is not null) throw Failure; }
    }
    private sealed class AdministratorRuntime : IApplicationRuntime
    {
        public int Preparations, WindowReads, Activations;
        public AppLaunchOptions? Options;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Preparations++; Options = options;
            var target = item.Target with { RunAsAdministrator = options.RunAsAdministrator,
                Arguments = options.Arguments ?? item.Target.Arguments, WorkingDirectory = options.WorkingDirectory ?? item.Target.WorkingDirectory };
            return Task.FromResult(new PreparedApplication(item with { Target = target }, target.Value));
        }
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token)
        { WindowReads++; return Task.FromResult<IReadOnlyList<ApplicationWindow>>([new("fixture", "Existing fixture window", path, 1)]); }
        public bool TryActivate(ApplicationWindow window) { Activations++; return true; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
    private sealed class BlockedNetwork : INetworkEnvironment
    {
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(new NetworkEnvironmentState(true, false, "rule", []));
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Administrator keyboard checks must not switch a real proxy.");
    }
    private sealed class NeverMove : IPointerController
    { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Pointer-action checks must not move the real cursor."); }
    private static PointerDrag? Drag(NebulaLauncher.App.MainWindow window) =>
        (PointerDrag?)typeof(NebulaLauncher.App.MainWindow).GetField("_drag", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
    private static Point Center(SceneTile tile) => new(tile.Placement.Center.X, tile.Placement.Center.Y);
    private static void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    private static void RightClick(UIElement target)
    {
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseUpEvent }); Pump();
    }
    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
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
        Require(task.IsCompleted, "Fixture pointer task did not finish."); task.GetAwaiter().GetResult(); Pump();
    }
    private static void Arrange(FrameworkElement surface, int width = 960, int height = 600)
    {
        surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout();
    }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); Pump();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
