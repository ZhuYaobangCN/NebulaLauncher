using System.Reflection;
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

internal static class CustomIconChecks
{
    internal static void Run(string output)
    {
        var catalog = new CatalogSnapshot([new("icons", "图标", "#73A6BB")], [new("icon-app", "Icon Fixture", "icons", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\icon.exe"), true)]);
        var store = new IconStore(); var native = new NativeIcons();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true,
            [new("icon-app") { CustomIconPath = "shortcuts/icons/custom/fixture.png" }]) { IconStore = store };
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false, icons: native);
        try
        {
            model.Open(); model.Expand("icons"); Arrange(window.SnapshotSurface, 960, 600);
            var tile = Descendants<HexTileButton>(window.SnapshotSurface).Single(b => b.Tag is SceneTile { Id: "icon-app" });
            Require(TileColor(tile) == Colors.Magenta && native.Reads == 0, "Captured custom icon did not take priority over the native icon.");
            Require(Complete(model.OpenApplicationSettingsAsync(model.Tiles.Single(t => t.Id == "icon-app"))), "Custom icon fixture editor did not open.");
            var originalEditor = model.ApplicationIconEditorToken;
            model.CloseApplicationSettings();
            Require(Complete(model.OpenApplicationSettingsAsync(model.Tiles.Single(t => t.Id == "icon-app"))) && originalEditor != model.ApplicationIconEditorToken,
                "Reopening the same application did not invalidate a pending native icon-choice token.");
            Arrange(window.SnapshotSurface, 960, 600);
            var menuPreview = (Image)window.FindName("ApplicationContextIconPreview");
            Require(PixelColor((BitmapSource)menuPreview.Source) == Colors.Magenta && menuPreview.Opacity == 1, "Compact context menu icon preview used the wrong resource.");
            ((Button)window.FindName("OpenIconSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain(); Arrange(window.SnapshotSurface, 960, 600);
            Require(model.IsApplicationDetailSettingsOpen && model.IsIconDetailSection, "Icon entry did not open the dedicated icon detail window.");
            var preview = (Image)window.FindName("ApplicationIconPreview");
            Require(PixelColor((BitmapSource)preview.Source) == Colors.Magenta && preview.Opacity == 1, "Application icon preview changed its local opacity or used the wrong resource.");
            Require(((Button)window.FindName("ChooseApplicationIconButton")).IsEnabled, "Custom icon chooser is unavailable in the open application editor.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "application-custom-icon.png"));
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "application-custom-icon-compact.png"));
            ((Button)window.FindName("RestoreApplicationIconButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain(); Require(!model.HasCustomApplicationIcon && PixelColor((BitmapSource)preview.Source) == Colors.Lime, "Restore action did not return to the native icon.");
            Require(Complete(model.CaptureApplicationIconAsync("fixture.png")), "Custom icon fixture save did not succeed.");
            Drain(); tile = Descendants<HexTileButton>(window.SnapshotSurface).Single(b => b.Tag is SceneTile { Id: "icon-app" });
            Require(TileColor(tile) == Colors.Magenta, "Saving a custom icon did not update the existing scene.");
            model.SaveLayoutAsync = _ => throw new IOException("fixture save failure");
            ((Button)window.FindName("RestoreApplicationIconButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain();
            Require(model.HasCustomApplicationIcon && model.IsApplicationSettingsOpen && TileColor(tile) == Colors.Magenta, "Failed restoration lost the icon or closed the editor.");
            model.CloseApplicationSettings(); store.Available = false; model.SetCatalog(catalog); model.Expand("icons"); Arrange(window.SnapshotSurface, 960, 600);
            tile = Descendants<HexTileButton>(window.SnapshotSurface).Single(b => b.Tag is SceneTile { Id: "icon-app" });
            Require(TileColor(tile) == Colors.Lime, "Unreadable custom resource did not fall back to the native icon.");
        }
        finally { window.Quit(); }
        Console.WriteLine("PASS: custom icon priority, right-click editor preview, restoration, save failure, missing-resource fallback and compact layout; images and launches use fixtures.");
    }

    private static Color TileColor(HexTileButton tile)
    {
        var presenter = (ContentControl)typeof(HexTileButton).GetField("_iconPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tile)!;
        var image = presenter.Content as Image ?? throw new InvalidOperationException("Fixture tile has no native image.");
        Require(image.Opacity == 1, "Custom icon local opacity must remain fully visible.");
        return PixelColor((BitmapSource)image.Source);
    }
    private static Color PixelColor(BitmapSource source)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0); var bytes = new byte[4]; bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }
    private static byte[] Png(Color color)
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { color.B, color.G, color.R, color.A }, 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private static bool Complete(Task<bool> task)
    {
        if (!task.IsCompleted)
        {
            var dispatcher = Dispatcher.CurrentDispatcher; var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (_, _) => frame.Continue = false; timer.Start(); _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
            Dispatcher.PushFrame(frame);
            timer.Stop(); if (!task.IsCompleted) throw new TimeoutException("Custom icon fixture timed out.");
        }
        return task.GetAwaiter().GetResult();
    }
    private static void Drain() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Arrange(FrameworkElement surface, int width, int height) { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new(0, 0, width, height)); surface.UpdateLayout(); Drain(); }
    private static void Capture(FrameworkElement surface, int width, int height, string path) { Arrange(surface, width, height); var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(surface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); encoder.Save(file); }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) { var child = VisualTreeHelper.GetChild(parent, i); if (child is T found) yield return found; foreach (var nested in Descendants<T>(child)) yield return nested; } }
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private sealed class IconStore : IApplicationIconStore { public bool Available = true; public Task<string> CaptureAsync(string source, CancellationToken token = default) => Task.FromResult("shortcuts/icons/custom/fixture.png"); public Task<byte[]?> ReadAsync(string path, CancellationToken token = default) => Task.FromResult<byte[]?>(Available ? Png(Colors.Magenta) : null); public Task DeleteAsync(string path, CancellationToken token = default) => Task.CompletedTask; }
    private sealed class NativeIcons : IApplicationIconProvider { public int Reads; public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken token = default) { Reads++; return Task.FromResult<byte[]?>(Png(Colors.Lime)); } }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never execute custom-icon fixture."); }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Never move the pointer during icon checks."); }
}
