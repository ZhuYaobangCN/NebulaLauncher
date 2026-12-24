using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class ApplicationSizingChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckSettingsAndScenes(output); CheckOpaqueSquareIcons(output); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: adjustable application tile/icon sizes, consistent category/search/recent dimensions, preserved settings context, fixed ten slots, compact controls and unclipped opaque square icons. No pointer movement or application launch.");
    }

    private static void CheckSettingsAndScenes(string output)
    {
        var catalog = new CatalogSnapshot([new("group", "分类", "#87CBB7")],
            [new("alpha", "Alpha", "group", "fixture", new(LaunchTargetKind.Shortcut, "unused"))]);
        var model = new MainViewModel(catalog, new() { RecentApplicationIds = ["alpha"] }, new HoneycombLayoutEngine(), new NoLaunch(), true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            model.Open(); model.Expand("group"); model.OpenSettings();
            ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true; Pump();
            var surface = window.SnapshotSurface;
            var size = (Slider)window.FindName("ApplicationTileSizeSlider");
            var scale = (Slider)window.FindName("ApplicationIconScaleSlider");
            var reset = (Button)window.FindName("ResetApplicationSizingButton");
            foreach (var diameter in new[] { 64d, 96d, 144d })
            {
                size.SetCurrentValue(Slider.ValueProperty, diameter); scale.SetCurrentValue(Slider.ValueProperty, 60d); Pump();
                Arrange(surface, 960, 600);
                Require(model.IsSettingsOpen && model.IsCategoryExpanded && model.ApplicationTileDiameter == diameter &&
                    model.Settings.Layout.ApplicationRadius == diameter / 2 && model.ApplicationIconScalePercent == 60,
                    "Adjusting sizes lost the editor/category context or did not save the sliders.");
                var recentPanel = (StackPanel)window.FindName("RecentApplicationsPanel");
                Require(recentPanel.Children.Count == 10 && recentPanel.Children.OfType<Grid>().All(cell => cell.Width == diameter + 8),
                    "Changing size changed recent slot count or did not resize all ten cells.");
                var recent = Descendants<HexTileButton>(recentPanel).Single();
                var ordinary = Descendants<HexTileButton>((Canvas)window.FindName("SceneCanvas")).Single(button => button.Tag is SceneTile { IsCategory: false });
                Require(recent.Width == diameter && ordinary.Width == diameter && IconSize(recent) == IconSize(ordinary),
                    "Recent and category tiles/icons use different configured sizes.");
            }
            foreach (var (width, height) in new[] { (960, 600), (640, 480) })
            {
                Arrange(surface, width, height); reset.BringIntoView(); Pump(); surface.UpdateLayout();
                var viewport = (ScrollViewer)window.FindName("SettingsScroller");
                var bounds = reset.TransformToAncestor(viewport).TransformBounds(new Rect(reset.RenderSize));
                Require(reset.IsEnabled && bounds.Top >= -1 && bounds.Bottom <= viewport.ActualHeight + 1 && bounds.Right <= viewport.ActualWidth + 1,
                    $"Compact settings cannot scroll to the size reset action: {width}x{height}, enabled={reset.IsEnabled}, bounds={bounds}, viewport={viewport.RenderSize}, offset={viewport.VerticalOffset}.");
                Capture(surface, width, height, Path.Combine(output, $"application-size-settings-{width}x{height}.png"));
            }
            reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Require(model.ApplicationTileDiameter == 96 && model.ApplicationIconScalePercent == 50 && size.Value == 96 && scale.Value == 50,
                "Default-size restoration did not update both bound controls.");
            size.SetCurrentValue(Slider.ValueProperty, 144d); scale.SetCurrentValue(Slider.ValueProperty, 60d); Pump();
            model.CloseSettings(); model.Back(); model.SearchInitial('A'); Arrange(surface, 640, 480);
            var search = Descendants<HexTileButton>((Canvas)window.FindName("SceneCanvas")).Single();
            Require(search.Width == 144 && IconSize(search) == IconSize(Descendants<HexTileButton>((StackPanel)window.FindName("RecentApplicationsPanel")).Single()),
                "Search does not retain the same configured tile/icon dimensions.");
            Capture(surface, 960, 600, Path.Combine(output, "application-size-search-144.png"));
        }
        finally { window.Quit(); }
    }

    private static void CheckOpaqueSquareIcons(string output)
    {
        byte[] pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 255; pixels[i + 3] = 255; }
        var source = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4); source.Freeze();
        foreach (var diameter in new[] { 64d, 96d, 144d })
        {
            var tile = new HexTileButton(new("fixture", "方形图标", "", "#87CBB7",
                new("fixture", new(0, 0), diameter / 2), false, false), false, 60);
            tile.SetIcon(source); Arrange(tile, (int)diameter, (int)diameter);
            var image = Descendants<Image>(tile).Single(); var size = diameter * .6;
            Require(Math.Abs(image.ActualWidth - size) < .01 && Math.Abs(image.ActualHeight - size) < .01,
                "Large configured icons remain capped at 48 DIP.");
            var origin = image.TranslatePoint(new Point(0, 0), tile);
            foreach (var point in new[] { new Point(origin.X, origin.Y), new Point(origin.X + size, origin.Y),
                new Point(origin.X, origin.Y + size), new Point(origin.X + size, origin.Y + size) })
                Require(tile.Clip!.FillContains(point), "The largest square icon is cropped by the hexagonal interaction clip.");
            Capture(tile, (int)diameter, (int)diameter, Path.Combine(output, $"application-size-square-{diameter:0}.png"));
        }
    }

    private static double IconSize(HexTileButton button) => Descendants<Viewbox>(button).Single().Width;
    private static IEnumerable<T> Descendants<T>(DependencyObject value) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(value); i++)
        {
            var child = VisualTreeHelper.GetChild(value, i); if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static void Arrange(FrameworkElement surface, int width, int height)
    { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Size checks must not launch applications."); }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Size checks must not move the pointer."); }
}
