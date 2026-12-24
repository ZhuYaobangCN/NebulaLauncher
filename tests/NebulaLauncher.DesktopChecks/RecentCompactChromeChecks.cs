using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class RecentCompactChromeChecks
{
    internal static void Run(string output)
    {
        foreach (var (width, height) in new[] { (640, 480), (480, 600) }) CheckSize(width, height, output);
        CheckTransferOverflow(output);
        Console.WriteLine("PASS: compact symmetric chrome, visible status and removal target, vertically bounded and horizontally scrollable cross-category targets and empty-row wheel hit surface; off-screen fixtures without capture, input or target launches.");
    }

    private static void CheckSize(int width, int height, string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        var window = new MainWindow(model, new NeverMove(), animationsEnabled: false);
        try
        {
            model.Open(); var surface = window.SnapshotSurface;
            model.Status = "最近使用保存失败，当前记录仍保留；重新打开后可重试。";
            model.HotkeyStatus = "呼出快捷键被其他程序占用，请使用托盘打开。";
            Arrange(surface, width, height);
            var root = (Grid)surface;
            Require(root.RowDefinitions[0].ActualHeight == 48 && root.RowDefinitions[2].ActualHeight == 48,
                "Compact chrome did not reserve symmetric 48-DIP rows.");
            var footer = Named<Grid>(window, "NormalFooter");
            Require(Named<TextBlock>(window, "FooterSubheadingText").Visibility == Visibility.Collapsed &&
                Named<TextBlock>(window, "FooterModeText").Visibility == Visibility.Collapsed && Equals(footer.ToolTip, model.Subheading),
                "Compact footer did not shorten optional descriptions while retaining them in a tooltip.");
            CheckVisibleText(Named<TextBlock>(window, "FooterStatusText"), surface, footer, model.Status);
            CheckVisibleText(Named<TextBlock>(window, "FooterHotkeyStatusText"), surface, footer, model.HotkeyStatus);
            CheckCenter(window, width, height);
            CheckEmptyWheelSurface(window);
            Capture(surface, width, height, Path.Combine(output, $"recent-compact-chrome-normal-{width}x{height}.png"));

            model.Expand("create"); model.ToggleEditing(); Arrange(surface, width, height);
            Require(model.IsEditing && model.Session.Stage == LauncherStage.Category && model.Session.ActiveCategoryId == "create",
                "Compact editing changed the selected category.");
            model.Status = "不能放在这里：与其他应用重叠，请调整位置。";
            Arrange(surface, width, height);
            var editing = Named<Grid>(window, "EditingFooter");
            var remove = Named<Border>(window, "RemoveTarget");
            Require(editing.RowDefinitions[0].ActualHeight == 32 && editing.RowDefinitions[1].ActualHeight == 16 && remove.Height == 28,
                "Compact editing footer does not use the 32/16-DIP layout and 28-DIP removal target.");
            CheckWithin(remove, surface, new(0, height - 48, width, 48), "Removal target falls outside the compact footer.");
            CheckWithin(Named<Button>(window, "HiddenButton"), surface, new(0, height - 48, width, 48), "Restoration button falls outside the compact footer.");
            CheckVisibleText(Named<TextBlock>(window, "EditingStatusText"), surface, editing, model.Status);
            Capture(surface, width, height, Path.Combine(output, $"recent-compact-chrome-editing-{width}x{height}.png"));

            var tile = model.Tiles.First(candidate => candidate.Item is not null);
            var button = Descendants<HexTileButton>(surface).Single(candidate => ReferenceEquals(candidate.Tag, tile));
            Require(window.BeginTileDrag(button, tile, new Point(tile.Placement.Center.X, tile.Placement.Center.Y)),
                "Off-screen fixture could not prepare application transfer targets.");
            // Cancel immediately before the drag timer can sample the real pointer. Keep only its generated visuals for layout checks.
            window.CancelDrag();
            var transfer = Named<Border>(window, "TransferPanel"); transfer.Visibility = Visibility.Visible;
            Arrange(surface, width, height);
            var targets = Named<StackPanel>(window, "TransferTargets").Children.OfType<Border>().ToArray();
            Require(targets.Length > 0 && targets.All(target => target.Height == 28), "Compact transfer targets did not use their bounded height.");
            var sceneTop = Bounds(Named<ScrollViewer>(window, "SceneScroller"), surface).Top;
            foreach (var target in targets)
                CheckVerticalBounds(target, surface, sceneTop);
            CheckWithin(Named<ScrollViewer>(window, "TransferScroller"), surface, new(0, 0, width, sceneTop),
                "The transfer viewport leaves the header.");
            CheckWithin(Named<TextBlock>(window, "TransferCaptionText"), surface, new(0, 0, width, sceneTop),
                "Compact transfer caption leaves the header.");
            CheckCenter(window, width, height);
            Capture(surface, width, height, Path.Combine(output, $"recent-compact-chrome-transfer-{width}x{height}.png"));

            Arrange(surface, 960, 600);
            Require(root.RowDefinitions[0].ActualHeight == 84 && root.RowDefinitions[2].ActualHeight == 84 &&
                targets.All(target => target.Height == 40) && remove.Height == 40 && editing.RowDefinitions[0].ActualHeight == 44,
                "Widening the viewport did not restore normal editing and transfer dimensions.");
            Arrange(surface, width, height);
            Require(targets.All(target => target.Height == 28) && remove.Height == 28 && model.IsEditing &&
                model.Session.Stage == LauncherStage.Category && model.Session.ActiveCategoryId == "create",
                "Resizing did not update existing transfer targets or preserve the editing category.");
            transfer.Visibility = Visibility.Collapsed;
            model.ToggleEditing(); Arrange(surface, width, height);
            Require(Named<Border>(window, "RecentRail").Height == model.RecentRailHeight && model.RecentTileDiameter == model.Settings.Layout.ApplicationRadius * 2,
                "Compact chrome changed the full-size recent application tiles.");
        }
        finally { window.Quit(); }
    }

    private static void CheckTransferOverflow(string output)
    {
        var original = DemoCatalog.Create();
        // Empty automatic groups stay out of the overview but remain valid cross-category targets.
        var extraCategories = FunctionalCategories.All.Where(category => original.Categories.All(existing => existing.Id != category.Id)).Take(5);
        var catalog = original with { Categories = original.Categories.Concat(extraCategories).ToArray() };
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new NeverLaunch(), true);
        var window = new MainWindow(model, new NeverMove(), animationsEnabled: false);
        try
        {
            model.Open(); var surface = window.SnapshotSurface;
            Require(model.ManagedCategories.Count == 4, "Unused automatic groups should not make the overview dense.");
            // Select at a full-size viewport so this check does not depend on the overview's dense-category layout.
            Arrange(surface, 1920, 1080); model.Expand("create"); model.ToggleEditing(); Arrange(surface, 640, 480);
            var tile = model.Tiles.First(candidate => candidate.Item is not null);
            var button = Descendants<HexTileButton>(surface).Single(candidate => ReferenceEquals(candidate.Tag, tile));
            Require(window.BeginTileDrag(button, tile, new Point(tile.Placement.Center.X, tile.Placement.Center.Y)),
                "Overflow fixture could not prepare transfer targets.");
            window.CancelDrag(); Named<Border>(window, "TransferPanel").Visibility = Visibility.Visible;
            foreach (var (width, height) in new[] { (640, 480), (480, 600) })
            {
                Arrange(surface, width, height);
                // Resizing correctly cancels transfer interaction; show only the already generated fixture visuals again.
                Named<Border>(window, "TransferPanel").Visibility = Visibility.Visible;
                Arrange(surface, width, height);
                var scroller = Named<ScrollViewer>(window, "TransferScroller");
                scroller.ScrollToLeftEnd(); Pump(); surface.UpdateLayout();
                var targets = Named<StackPanel>(window, "TransferTargets").Children.OfType<Border>().ToArray();
                var sceneTop = Bounds(Named<ScrollViewer>(window, "SceneScroller"), surface).Top;
                Require(targets.Length == 8 && scroller.ScrollableWidth > 0 && scroller.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden,
                    "Overflow fixture did not retain all categories in its horizontal viewport.");
                foreach (var target in targets) CheckVerticalBounds(target, surface, sceneTop);
                CheckWithin(scroller, surface, new(0, 0, width, sceneTop), "Overflow transfer viewport enters the recent row.");
                var presenter = Descendants<ScrollContentPresenter>(scroller).Single();
                Require(presenter.ClipToBounds || LayoutInformation.GetLayoutClip(presenter) is not null,
                    "The transfer viewport does not clip horizontally overflowing content.");
                var visible = Bounds(presenter, surface);
                Require(Bounds(targets[^1], surface).Right > visible.Right + 1, "Last category should initially be outside the narrow viewport.");
                scroller.ScrollToRightEnd(); Pump(); surface.UpdateLayout();
                Require(Math.Abs(scroller.HorizontalOffset - scroller.ScrollableWidth) < 0.5,
                    "Transfer scrolling did not reach the final category.");
                CheckWithin(targets[^1], surface, visible, "The final category cannot be accessed completely by horizontal scrolling.");
                Require(model.IsEditing && model.Session.Stage == LauncherStage.Category && model.Session.ActiveCategoryId == "create",
                    "Browsing extra transfer categories changed the editing context.");
                Capture(surface, width, height, Path.Combine(output, $"recent-compact-chrome-transfer-overflow-{width}x{height}.png"));
            }
        }
        finally { window.Quit(); }
    }

    private static void CheckEmptyWheelSurface(MainWindow window)
    {
        var scroller = Named<ScrollViewer>(window, "RecentApplicationsScroller");
        Require(scroller.Background is SolidColorBrush { Color.A: 0 }, "Recent row has no transparent wheel hit surface.");
        var point = scroller.TranslatePoint(new Point(Math.Min(20, scroller.ActualWidth / 2), 30), window.SnapshotSurface);
        // The host Window is intentionally never shown, so effective IsVisible is false and InputHitTest rejects its tree.
        // Visual-layer testing uses local visibility and hit-test participation while still excluding disabled empty slots.
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(window.SnapshotSurface,
            visual => visual is UIElement element && (element.Visibility != Visibility.Visible || !element.IsHitTestVisible)
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; }, new PointHitTestParameters(point));
        var ownsHit = false;
        while (hit is not null)
        {
            if (ReferenceEquals(hit, scroller)) { ownsHit = true; break; }
            if (hit is HexTileButton) throw new InvalidOperationException("An empty recent slot behaves as an application tile.");
            hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        }
        Require(ownsHit, "Wheel input over empty recent slots cannot reach their own scroller.");
    }

    private static void CheckVisibleText(TextBlock text, FrameworkElement surface, FrameworkElement parent, string expected)
    {
        Require(text.Visibility == Visibility.Visible && text.Text == expected && Equals(text.ToolTip, expected) && text.ActualHeight >= 14,
            "Compact status text disappeared, lost its full tooltip or clipped its line height.");
        CheckWithin(text, surface, Bounds(parent, surface), "Compact status text leaves its footer.");
    }
    private static void CheckCenter(MainWindow window, int width, int height)
    {
        var scene = Named<ScrollViewer>(window, "SceneScroller");
        var center = scene.TranslatePoint(new Point(scene.ActualWidth / 2, scene.ActualHeight / 2), window.SnapshotSurface);
        Require(Math.Abs(center.X - width / 2d) < 0.1 && Math.Abs(center.Y - height / 2d) < 0.1,
            "Compact chrome moved the physical starting center.");
    }
    private static Rect Bounds(FrameworkElement element, FrameworkElement surface) =>
        element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
    private static void CheckWithin(FrameworkElement element, FrameworkElement surface, Rect region, string message)
    {
        var bounds = Bounds(element, surface);
        Require(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= region.Left - 0.5 && bounds.Top >= region.Top - 0.5 &&
            bounds.Right <= region.Right + 0.5 && bounds.Bottom <= region.Bottom + 0.5, message);
    }
    private static void CheckVerticalBounds(FrameworkElement target, FrameworkElement surface, double bottom)
    {
        var bounds = Bounds(target, surface);
        Require(bounds.Height > 0 && bounds.Top >= -0.5 && bounds.Bottom <= bottom + 0.5,
            "A transfer target extends above the screen or overlaps the recent-applications row.");
    }
    private static T Named<T>(MainWindow window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T element) yield return element;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static void Arrange(FrameworkElement surface, int width, int height)
    {
        surface.Width = width; surface.Height = height; surface.Measure(new Size(width, height)); surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout(); Pump(); surface.UpdateLayout();
    }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Compact chrome checks must not move the pointer."); }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Compact chrome checks must not launch applications."); }
}
