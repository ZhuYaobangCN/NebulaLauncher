using System.Windows;
using System.Windows.Controls;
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

internal static class MediaLibraryChecks
{
    internal static void Run(string output)
    {
        // Program.Main is a synchronous STA entry point, not WPF's message loop.
        // Routed async handlers must capture the same dispatcher context as real UI clicks.
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckRailPresentation(output);
            CheckExplicitOpenAndFailure();
            CheckSettingsActions(output);
            CheckEditorGeneration();
            CheckLateOpen();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        Console.WriteLine("PASS: compact straight-edged vertical media-library rail, reserved layout space, settings persistence and asynchronous folder opening; Explorer and cursor used fixtures only.");
    }

    private static void CheckRailPresentation(string output)
    {
        using var fixture = new Fixture();
        foreach (var (width, height) in new[] { (1440, 900), (960, 600), (640, 480) })
        {
            Capture(fixture.Surface, width, height, Path.Combine(output, $"media-library-{width}x{height}.png"));
            var rail = Find<Border>(fixture.Surface, "MediaRail");
            Require(rail.Visibility == Visibility.Visible && rail.ActualWidth == 60,
                $"Media rail has no usable left-side width at {width}x{height}.");
            var buttons = MediaButtons(fixture.Surface).ToArray();
            Require(buttons.Length == fixture.Model.MediaFolders.Count, "The rail did not display every configured media folder.");
            var top = double.NegativeInfinity;
            foreach (var button in buttons)
            {
                var bounds = button.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(button.RenderSize));
                Require(button.ActualWidth == 48 && button.ActualHeight == 64 && bounds.Top >= top,
                    "Media entries are not compact vertical icons stacked in their configured order.");
                top = bounds.Bottom;
                var path = Descendants<System.Windows.Shapes.Path>(button).FirstOrDefault(candidate => candidate.Data is not null);
                Require(path is not null, "Media folder button does not use a vector parallelogram face.");
                var geometry = PathGeometry.CreateFromGeometry(path!.Data);
                Require(geometry.Figures.Any(figure => figure.IsClosed) && geometry.Figures.SelectMany(figure => figure.Segments)
                    .All(segment => segment is LineSegment or PolyLineSegment),
                    "Media parallelogram face contains a rounded corner instead of straight edges.");
            }
            var scroller = Find<ScrollViewer>(fixture.Surface, "MediaFolderScroller");
            scroller.ScrollToBottom(); Pump();
            var lastBounds = buttons[^1].TransformToAncestor(scroller).TransformBounds(new Rect(buttons[^1].RenderSize));
            Require(lastBounds.Top >= -1 && lastBounds.Bottom <= scroller.ActualHeight + 1,
                "The last compact media entry cannot be fully reached by scrolling.");
            scroller.ScrollToTop(); Pump();
            var railRight = rail.TransformToAncestor(fixture.Surface).TransformBounds(new Rect(rail.RenderSize)).Right;
            CheckTilesBeyondRail(fixture, railRight, new Point(width / 2.0, height / 2.0));
            var scene = Find<Canvas>(fixture.Surface, "SceneCanvas");
            var centerInScene = fixture.Surface.TranslatePoint(new Point(width / 2.0, height / 2.0), scene);
            Require(Math.Abs(centerInScene.X - fixture.Model.Extent.Width / 2) < 1,
                "The media rail shifted the initial cursor space away from the physical screen center.");
            fixture.Model.Expand("work"); Arrange(fixture.Surface, width, height);
            CheckTilesBeyondRail(fixture, railRight, null);
            fixture.Model.Back(); fixture.Model.SearchInitial('A'); Arrange(fixture.Surface, width, height);
            CheckTilesBeyondRail(fixture, railRight, null);
            fixture.Model.Back();
        }
    }

    private static void CheckTilesBeyondRail(Fixture fixture, double railRight, Point? center)
    {
        var scene = Find<Canvas>(fixture.Surface, "SceneCanvas");
        foreach (var tile in fixture.Model.Tiles)
        {
            var left = scene.TranslatePoint(new Point(tile.Placement.Center.X - Math.Sqrt(3) * tile.Placement.Radius / 2,
                tile.Placement.Center.Y), fixture.Surface);
            Require(left.X >= railRight - 1, "Media rail covers a category or application tile.");
            if (center is null) continue;
            var point = fixture.Surface.TranslatePoint(center.Value, scene);
            var x = Math.Abs(point.X - tile.Placement.Center.X); var y = Math.Abs(point.Y - tile.Placement.Center.Y);
            Require(x > Math.Sqrt(3) * tile.Placement.Radius / 2 || y > tile.Placement.Radius - x / Math.Sqrt(3),
                "A media-library layout covered the central cursor starting space.");
        }
    }

    private static void CheckExplicitOpenAndFailure()
    {
        using var fixture = new Fixture();
        var folderButton = MediaButtons(fixture.Surface).First();
        Require(folderButton.IsEnabled && fixture.Model.CanOpenMediaFolders && !fixture.Window.HasTilePress,
            "A fresh media folder button was disabled before the explicit activation check.");
        Click(folderButton);
        Until(() => fixture.Model.Session.Stage == LauncherStage.Hidden, "Media folder click did not hide the launcher after opening.");
        Require(fixture.Opener.Opened.SequenceEqual(new[] { @"D:\Fixture\Documents" }), "Media folder click opened a different directory.");
        fixture.Model.Open(); Arrange(fixture.Surface);
        fixture.Opener.Failure = new DirectoryNotFoundException("fixture folder unavailable");
        Click(MediaButtons(fixture.Surface).First());
        Until(() => fixture.Model.CanOpenMediaFolders, "Failed media opening did not release its busy state.");
        Require(fixture.Model.Session.Stage == LauncherStage.Overview && fixture.Model.MediaFolders.Count == 5 &&
            fixture.Model.Status.Contains("fixture folder unavailable", StringComparison.Ordinal),
            "Failed media opening hid the launcher or discarded the unavailable entry.");
        fixture.Opener.Failure = null;
        var opened = fixture.Opener.Opened.Count;
        fixture.Window.ScreenLocked = () => true;
        Click(MediaButtons(fixture.Surface).First());
        Require(fixture.Opener.Opened.Count == opened, "Media folder click bypassed screen-lock protection.");
        fixture.Window.ScreenLocked = () => false;
        fixture.Model.ToggleEditing(); Arrange(fixture.Surface);
        Require(MediaButtons(fixture.Surface).All(button => !button.IsEnabled), "Media folders remain active during layout editing.");
    }

    private static void CheckSettingsActions(string output)
    {
        using var fixture = new Fixture();
        Click(Find<Button>(fixture.Surface, "SettingsButton"));
        ((RadioButton)fixture.Window.FindName("LibraryTab")).IsChecked = true;
        Arrange(fixture.Surface);
        var list = Find<ListBox>(fixture.Surface, "MediaFolderList");
        list.SelectedIndex = 0;
        Find<TextBox>(fixture.Surface, "MediaFolderNameBox").Text = "常用文档";
        Click(Find<Button>(fixture.Surface, "RenameMediaFolderButton"));
        Require(fixture.Model.MediaFolders[0].Name == "常用文档" && fixture.Saves.Count == 1,
            "Media settings rename did not save the selected entry.");
        list = Find<ListBox>(fixture.Surface, "MediaFolderList"); list.SelectedIndex = 0;
        Click(Find<Button>(fixture.Surface, "MediaMoveDownButton"));
        Require(fixture.Model.MediaFolders[1].Id == "documents", "Media settings down action lost folder identity or ordering.");
        list = Find<ListBox>(fixture.Surface, "MediaFolderList"); list.SelectedIndex = 1;
        Click(Find<Button>(fixture.Surface, "MediaMoveUpButton"));
        Require(fixture.Model.MediaFolders[0].Id == "documents", "Media settings up action did not restore list order.");
        fixture.Model.SaveMediaLibrary = _ => throw new IOException("fixture media persistence failed");
        list = Find<ListBox>(fixture.Surface, "MediaFolderList"); list.SelectedIndex = 0;
        Click(Find<Button>(fixture.Surface, "RemoveMediaFolderButton"));
        Require(fixture.Model.MediaFolders.Count == 5 && fixture.Model.IsSettingsOpen &&
            fixture.Model.Status.Contains("fixture media persistence failed", StringComparison.Ordinal),
            "Failed media removal did not keep the original entry and settings panel.");
        fixture.Model.SaveMediaLibrary = entries => { fixture.Saves.Add(entries); return Task.CompletedTask; };
        Click(Find<Button>(fixture.Surface, "RemoveMediaFolderButton"));
        Require(fixture.Model.MediaFolders.Count == 4 && fixture.Model.MediaFolders.All(entry => entry.Id != "documents"),
            "Successful media removal did not remove only the selected entry.");
        Require(Complete(fixture.Model.AddMediaFolderAsync("fixture-picked", "常用资料")), "Fixture media addition did not save.");
        Require(fixture.Model.IsSettingsOpen && fixture.Model.MediaFolders[^1].Name == "常用资料", "Media addition closed unified settings.");
        Capture(fixture.Surface, 960, 600, Path.Combine(output, "media-library-settings.png"));
        var card = Find<Border>(fixture.Surface, "MediaLibraryCard");
        card.BringIntoView(); Pump();
        Capture(fixture.Surface, 640, 480, Path.Combine(output, "media-library-settings-compact.png"));
        Require(Find<Button>(fixture.Surface, "AddMediaFolderButton").IsEnabled, "Media adding did not become available after saving.");
    }

    private static void CheckLateOpen()
    {
        using var fixture = new Fixture(); using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Opener.BeforeOpen = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Fixture media activation was not released.");
        };
        var task = fixture.Model.OpenMediaFolderAsync(fixture.Model.MediaFolders[0]);
        Complete(entered.Task);
        Require(!fixture.Model.IsSceneInteractive, "Pending media opening did not suspend scene actions.");
        fixture.Model.Hide(); fixture.Model.Open();
        release.Set(); Require(Complete(task), "Released fixture media opening failed.");
        Require(fixture.Model.Session.Stage == LauncherStage.Overview && fixture.Model.IsSceneInteractive,
            "Late folder opening hid a new launcher session.");
    }

    private static void CheckEditorGeneration()
    {
        using var fixture = new Fixture();
        fixture.Model.OpenSettings();
        var token = fixture.Model.MediaLibraryEditorToken;
        Require(fixture.Model.IsMediaLibraryEditorCurrent(token), "Current media editor token was rejected.");
        fixture.Model.CloseSettings(); fixture.Model.OpenSettings();
        Require(!fixture.Model.IsMediaLibraryEditorCurrent(token), "A reopened settings panel accepted a previous native folder selection.");
        token = fixture.Model.MediaLibraryEditorToken;
        fixture.Model.Hide(); fixture.Model.Open(); fixture.Model.OpenSettings();
        Require(!fixture.Model.IsMediaLibraryEditorCurrent(token), "A new launcher session accepted a previous native folder selection.");
    }

    private sealed class Fixture : IDisposable
    {
        public FixtureOpener Opener { get; } = new();
        public List<IReadOnlyList<MediaFolderEntry>> Saves { get; } = [];
        public MainViewModel Model { get; }
        public NebulaLauncher.App.MainWindow Window { get; }
        public FrameworkElement Surface => Window.SnapshotSurface;
        public Fixture()
        {
            var catalog = new CatalogSnapshot([new("work", "办公学习", "#73A6BB"), new("play", "影音娱乐", "#B7A7ED")],
                Enumerable.Range(0, 12).Select(index => new LauncherItem("app:" + index, "Alpha " + index, "work", "fixture",
                    new(LaunchTargetKind.Executable, @"D:\Fixture\NeverRun.exe"), true)).ToArray());
            string[] ids = ["documents", "downloads", "pictures", "videos", "music"];
            string[] names = ["文档", "下载", "图片", "视频", "音乐"];
            string[] paths = ["Documents", "Downloads", "Pictures", "Videos", "Music"];
            var settings = new LauncherSettings
            {
                MediaLibraryInitialized = true,
                MediaLibrary = ids.Select((id, index) => new MediaFolderEntry(id, names[index], @"D:\Fixture\" + paths[index])).ToArray()
            };
            Model = new(catalog, settings, new HoneycombLayoutEngine(), new NoLaunch(), false)
            {
                MediaFolderOpener = Opener,
                SaveMediaLibrary = entries => { Saves.Add(entries); return Task.CompletedTask; }
            };
            Window = new(Model, new NeverMove(), false);
            Model.Open(); Arrange(Surface);
        }
        public void Dispose() { Window.CancelTilePress(); Window.CancelDrag(); Window.Quit(); }
    }

    private sealed class FixtureOpener : IMediaFolderOpener
    {
        public List<string> Opened { get; } = [];
        public Exception? Failure;
        public Action<string>? BeforeOpen;
        public string NormalizeDirectory(string path, bool requireExists = true) => @"D:\Fixture\" + path;
        public void Open(string path) { BeforeOpen?.Invoke(path); if (Failure is not null) throw Failure; Opened.Add(path); }
    }
    private sealed class NeverMove : IPointerController
    { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Media checks must not move the cursor."); }
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Media checks must not launch applications."); }
    private static IEnumerable<Button> MediaButtons(DependencyObject root) => Descendants<Button>(root).Where(button => button.Tag is MediaFolderEntry);
    private static void Require(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement => Descendants<T>(root).Single(element => element.Name == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static void Until(Func<bool> predicate, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
        Require(predicate(), message); Pump();
    }
    private static bool Complete(Task<bool> task) { Complete((Task)task); return task.GetAwaiter().GetResult(); }
    private static void Complete(Task task)
    {
        Until(() => task.IsCompleted, "Fixture media task did not complete."); task.GetAwaiter().GetResult(); Pump();
    }
    private static void Arrange(FrameworkElement surface, int width = 960, int height = 600)
    {
        surface.Width = width; surface.Height = height; surface.Measure(new(width, height));
        surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout(); Pump();
    }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
