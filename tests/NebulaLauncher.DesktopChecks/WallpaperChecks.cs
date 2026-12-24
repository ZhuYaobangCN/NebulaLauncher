using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class WallpaperChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckWallpaper(output); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: custom wallpaper selection, complete centered landscape/portrait/ultrawide previews, centered scene cover crops, single composited opacity, compact settings, restoration, cancellation and stale native-picker protection; all dialogs and resources use fixtures.");
    }

    private static void CheckWallpaper(string output)
    {
        var image = FixtureImage();
        var store = new WallpaperStore(image.Png);
        var saved = new List<string?>();
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true)
        {
            WallpaperStore = store,
            SaveWallpaperAsync = path => { saved.Add(path); return Task.CompletedTask; }
        };
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            model.Open(); model.SearchInitial('W'); model.OpenSettings(); Pump();
            var surface = (Grid)window.SnapshotSurface;
            var preview = (Image)window.FindName("WallpaperPreview");
            var choose = (Button)window.FindName("ChooseWallpaperButton");
            var restore = (Button)window.FindName("RestoreWallpaperButton");
            var original = ((ImageBrush)surface.Background).ImageSource;
            Require(original is BitmapSource { PixelWidth: 1920, PixelHeight: 1080 }, "Default wallpaper did not retain its packaged dimensions.");
            Require(ReferenceEquals(preview.Source, original), "Default preview did not share the actual wallpaper.");
            SelectAppearance(window); Arrange(surface, 960, 600);
            Require(choose.IsEnabled && !restore.IsEnabled, "Initial wallpaper actions did not expose choosing and disable unnecessary restoration.");

            var pickerCalls = 0;
            window.WallpaperPicker = () => { pickerCalls++; return Task.FromResult<string?>("fixture-source.png"); };
            Click(choose); Until(() => model.HasCustomWallpaper && !model.IsSavingLayout);
            Require(pickerCalls == 1 && store.Captures == 1 && saved.SequenceEqual(new[] { store.Path }),
                "Choosing wallpaper did not capture one independent resource and save its reference.");
            var custom = (ImageBrush)surface.Background;
            Require(custom.ImageSource is BitmapSource { PixelWidth: FixtureWidth, PixelHeight: FixtureHeight } &&
                ReferenceEquals(preview.Source, custom.ImageSource) && preview.Opacity == 1,
                "Custom wallpaper and preview differ, or preview adds another opacity.");
            Require(restore.IsEnabled && model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == 'W',
                "Wallpaper selection replaced the search context or did not enable restoration.");

            foreach (var (width, height) in new[] { (960, 600), (640, 480) })
            {
                Arrange(surface, width, height);
                choose.BringIntoView(); Pump(); surface.UpdateLayout();
                AssertAccessible(window, choose); AssertAccessible(window, restore);
                Capture(surface, width, height, Path.Combine(output, $"wallpaper-settings-{width}x{height}.png"));
            }

            CheckCompletePreview(window, surface, preview, output);

            model.CloseSettings(); Pump();
            Require(window.Opacity == 1 && surface.Opacity == 0.8 && custom.Opacity == 1 && window.Background is SolidColorBrush { Color.A: 0 },
                "Custom wallpaper applies transparency more than once or changes the transparent window.");
            var scene = Capture(surface, 960, 600, Path.Combine(output, "wallpaper-custom-overview.png"));
            var scenePixels = new byte[960 * 600 * 4]; scene.CopyPixels(scenePixels, 960 * 4, 0);
            for (var i = 3; i < scenePixels.Length; i += 4)
                Require(Math.Abs(scenePixels[i] - 204) <= 1, "Custom wallpaper leaves a transparent band or multiplies whole-scene opacity.");
            foreach (var (width, height) in new[] { (960, 600), (1200, 400), (480, 800), (360, 640) })
                CheckCover(custom, surface.Opacity, image.Pixels, width, height);

            model.OpenSettings(); SelectAppearance(window); Arrange(surface, 960, 600);
            var beforeCancel = custom.ImageSource;
            window.WallpaperPicker = () => Task.FromResult<string?>(null);
            Click(choose); Pump();
            Require(store.Captures == 1 && saved.Count == 1 && ReferenceEquals(((ImageBrush)surface.Background).ImageSource, beforeCancel),
                "Cancelling the native picker captured, saved or replaced a wallpaper.");

            CheckLatePicker(window, model, store, saved, hide: false);
            CheckLatePicker(window, model, store, saved, hide: true);

            SelectAppearance(window); Arrange(surface, 960, 600);
            var beforeFailure = ((ImageBrush)surface.Background).ImageSource;
            var originalPath = model.Settings.CustomWallpaperPath;
            model.SaveWallpaperAsync = _ => Task.FromException(new IOException("fixture wallpaper save failure"));
            window.WallpaperPicker = () => Task.FromResult<string?>("replacement-source.png");
            Click(choose); Until(() => !model.IsSavingLayout);
            Require(model.IsSettingsOpen && model.Settings.CustomWallpaperPath == originalPath &&
                ReferenceEquals(((ImageBrush)surface.Background).ImageSource, beforeFailure) &&
                ReferenceEquals(preview.Source, beforeFailure) && store.Deleted.Count == 1 &&
                store.Deleted[0] != originalPath && model.WallpaperStatus.Contains("保留", StringComparison.Ordinal),
                "A failed wallpaper save replaced the image, lost the editor or deleted the old resource.");

            model.SaveWallpaperAsync = path => { saved.Add(path); return Task.CompletedTask; };
            Click(restore); Until(() => !model.HasCustomWallpaper && !model.IsSavingLayout);
            Require(saved.Last() is null && ReferenceEquals(((ImageBrush)surface.Background).ImageSource, original) &&
                ReferenceEquals(preview.Source, original) && !restore.IsEnabled,
                "Restoring wallpaper did not recover the same packaged image and preview.");

            var missingModel = new MainViewModel(DemoCatalog.Create(), new() { CustomWallpaperPath = "wallpapers/missing.png" },
                new HoneycombLayoutEngine(), new NoLaunch(), true)
            {
                WallpaperStore = new MissingWallpaperStore(),
                SaveWallpaperAsync = _ => throw new InvalidOperationException("An absent wallpaper must not be saved while reading.")
            };
            var missingWindow = new MainWindow(missingModel, new NoPointer(), animationsEnabled: false);
            try
            {
                Complete(missingModel.InitializeWallpaperAsync()); Pump();
                Require(missingModel.HasCustomWallpaper && missingModel.WallpaperBytes is null &&
                    ((ImageBrush)((Grid)missingWindow.SnapshotSurface).Background).ImageSource is BitmapSource { PixelWidth: 1920, PixelHeight: 1080 },
                    "An unavailable owned wallpaper did not fall back to the default while retaining its recoverable reference.");
            }
            finally { missingWindow.Quit(); }
        }
        finally { window.Quit(); }
    }

    private static void CheckLatePicker(MainWindow window, MainViewModel model, WallpaperStore store, List<string?> saved, bool hide)
    {
        SelectAppearance(window); Pump();
        var choice = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.WallpaperPicker = () => choice.Task;
        Click((Button)window.FindName("ChooseWallpaperButton"));
        var captures = store.Captures; var saves = saved.Count;
        var background = ((ImageBrush)((Grid)window.SnapshotSurface).Background).ImageSource;
        if (hide) { model.Hide(); model.Open(); model.SearchInitial('A'); }
        else model.CloseSettings();
        Require(model.OpenSettings(), "A fresh settings editor did not open after invalidating a pending picker.");
        ((RadioButton)window.FindName("CategoriesTab")).IsChecked = true; Pump();
        var text = (TextBox)window.FindName("CategoryNameBox");
        text.Text = "New category draft";
        FocusManager.SetFocusedElement(window, text);
        choice.SetResult("late-source.png");
        Until(() => window.CanPrepareExit);
        Require(store.Captures == captures && saved.Count == saves &&
            ReferenceEquals(((ImageBrush)((Grid)window.SnapshotSurface).Background).ImageSource, background),
            "A stale native picker captured, saved or replaced a newer wallpaper context.");
        Require(model.IsSettingsOpen && ((RadioButton)window.FindName("CategoriesTab")).IsChecked == true &&
            text.Text == "New category draft" && ReferenceEquals(FocusManager.GetFocusedElement(window), text) &&
            model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == (hide ? 'A' : 'W'),
            "A late wallpaper picker stole the new editor's focus, text or search context.");
    }

    private static void CheckCover(ImageBrush brush, double opacity, byte[] sourcePixels, int width, int height)
    {
        Require(brush.Stretch == Stretch.UniformToFill && brush.AlignmentX == AlignmentX.Center && brush.AlignmentY == AlignmentY.Center,
            "A custom wallpaper no longer uses symmetric centered cover cropping.");
        // Render the actual frozen scene brush without foreground controls obscuring sample points.
        var surface = new Grid { Background = brush, Opacity = opacity };
        Arrange(surface, width, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
        var scale = Math.Max((double)width / FixtureWidth, (double)height / FixtureHeight);
        var left = (width - FixtureWidth * scale) / 2; var top = (height - FixtureHeight * scale) / 2;
        for (var y = 7; y < height; y += 37)
        for (var x = 7; x < width; x += 41)
        {
            var sourceX = (x + 0.5 - left) / scale; var sourceY = (y + 0.5 - top) / scale;
            if (sourceX % 100 < 2 || sourceX % 100 > 98 || sourceY % 60 < 2 || sourceY % 60 > 58) continue;
            var sourceOffset = ((int)sourceY * FixtureWidth + (int)sourceX) * 4;
            var destinationOffset = (y * width + x) * 4;
            Require(Math.Abs(pixels[destinationOffset + 3] - 255 * opacity) <= 1, "Custom wallpaper coverage leaves an empty or tinted edge.");
            for (var channel = 0; channel < 3; channel++)
                Require(Math.Abs(pixels[destinationOffset + channel] - sourcePixels[sourceOffset + channel] * opacity) <= 2,
                    $"Custom wallpaper crop is not centered at {width}x{height}, ({x}, {y}).");
        }
    }

    private const int FixtureWidth = 400, FixtureHeight = 240;
    private static (byte[] Png, byte[] Pixels) FixtureImage(int width = FixtureWidth, int height = FixtureHeight)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var column = x * 4 / width; var row = y * 4 / height;
            var i = (y * width + x) * 4;
            pixels[i] = (byte)(50 + column * 40); pixels[i + 1] = (byte)(40 + row * 50);
            pixels[i + 2] = (byte)(80 + (column + row) % 2 * 70); pixels[i + 3] = 255;
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream(); encoder.Save(stream); return (stream.ToArray(), pixels);
    }

    private static void CheckCompletePreview(MainWindow window, Grid surface, Image preview, string output)
    {
        var frame = (Border)window.FindName("WallpaperPreviewFrame");
        var original = preview.Source;
        var sceneBackground = surface.Background;
        try
        {
            foreach (var (viewportWidth, viewportHeight) in new[] { (960, 600), (640, 480) })
            foreach (var (sourceWidth, sourceHeight) in new[] { (400, 240), (240, 400), (1200, 400), (400, 1200) })
            {
                var fixture = FixtureImage(sourceWidth, sourceHeight);
                var source = BitmapSource.Create(sourceWidth, sourceHeight, 96, 96, PixelFormats.Bgra32, null,
                    fixture.Pixels, sourceWidth * 4);
                source.Freeze(); preview.Source = source;
                Arrange(surface, viewportWidth, viewportHeight);
                frame.BringIntoView(); Pump(); surface.UpdateLayout();

                var viewport = (ScrollViewer)window.FindName("SettingsScroller");
                var frameInViewport = frame.TransformToAncestor(viewport).TransformBounds(new Rect(frame.RenderSize));
                Require(frame.ActualWidth >= 100 && frameInViewport.Left >= -1 && frameInViewport.Right <= viewport.ActualWidth + 1 &&
                    frameInViewport.Top >= -1 && frameInViewport.Bottom <= viewport.ActualHeight + 1,
                    "The complete wallpaper preview is clipped or unreachable in compact settings.");
                var scale = Math.Min(frame.ActualWidth / sourceWidth, frame.ActualHeight / sourceHeight);
                var displayed = preview.TransformToAncestor(frame).TransformBounds(new Rect(preview.RenderSize));
                var expected = new Rect((frame.ActualWidth - sourceWidth * scale) / 2,
                    (frame.ActualHeight - sourceHeight * scale) / 2, sourceWidth * scale, sourceHeight * scale);
                Require(Math.Abs(displayed.Left - expected.Left) <= 1 && Math.Abs(displayed.Top - expected.Top) <= 1 &&
                    Math.Abs(displayed.Width - expected.Width) <= 1 && Math.Abs(displayed.Height - expected.Height) <= 1,
                    $"Settings wallpaper preview crops or distorts {sourceWidth}x{sourceHeight} at {viewportWidth}x{viewportHeight}.");

                // Inspect actual rendered pixels from all four rows/columns, including each source corner.
                // A fill-cropped preview can retain the source reference yet omit most of the picture.
                var width = (int)Math.Ceiling(frame.ActualWidth); var height = (int)Math.Ceiling(frame.ActualHeight);
                var drawing = new DrawingVisual();
                using (var context = drawing.RenderOpen())
                    context.DrawRectangle(new VisualBrush(frame)
                    {
                        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
                        // An attached visual retains its layout offset in a VisualBrush.
                        // Crop that exact frame area so samples use the preview's local origin.
                        Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(frame), frame.RenderSize), Stretch = Stretch.Fill
                    }, null, new Rect(frame.RenderSize));
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(output,
                    $"wallpaper-preview-frame-{sourceWidth}x{sourceHeight}-{viewportWidth}x{viewportHeight}.png")))
                    encoder.Save(stream);
                var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
                for (var row = 0; row < 4; row++)
                for (var column = 0; column < 4; column++)
                {
                    var sourceX = (column + 0.5) * sourceWidth / 4;
                    var sourceY = (row + 0.5) * sourceHeight / 4;
                    var x = (int)(expected.Left + sourceX * scale); var y = (int)(expected.Top + sourceY * scale);
                    var actualOffset = (y * width + x) * 4;
                    var sourceOffset = ((int)sourceY * sourceWidth + (int)sourceX) * 4;
                    Require(pixels[actualOffset + 3] == 255,
                        $"Settings wallpaper preview unexpectedly fades the image at ({x},{y}), alpha {pixels[actualOffset + 3]}.");
                    for (var channel = 0; channel < 3; channel++)
                        Require(Math.Abs(pixels[actualOffset + channel] - fixture.Pixels[sourceOffset + channel]) <= 2,
                            $"Settings wallpaper preview lost image region {column},{row} for {sourceWidth}x{sourceHeight} at {viewportWidth}x{viewportHeight}.");
                }
                Capture(surface, viewportWidth, viewportHeight,
                    Path.Combine(output, $"wallpaper-preview-{sourceWidth}x{sourceHeight}-settings-{viewportWidth}x{viewportHeight}.png"));
            }
            Require(ReferenceEquals(surface.Background, sceneBackground), "Preview layout testing replaced the main scene's centered cover background.");
        }
        finally { preview.Source = original; Arrange(surface, 960, 600); }
    }

    private static void AssertAccessible(MainWindow window, Button button)
    {
        var viewport = (ScrollViewer)window.FindName("SettingsScroller");
        var bounds = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
        Require(button.IsEnabled && button.ActualWidth >= 48 && button.ActualHeight >= 28 && bounds.Left >= -1 &&
            bounds.Right <= viewport.ActualWidth + 1 && bounds.Top >= -1 && bounds.Bottom <= viewport.ActualHeight + 1,
            "Wallpaper action is clipped or inaccessible in compact settings.");
    }
    private static void SelectAppearance(MainWindow window) { ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true; Pump(); }
    private static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
    private static void Arrange(FrameworkElement surface, int width, int height) { surface.Width = width; surface.Height = height; surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout(); }
    private static RenderTargetBitmap Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height); var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream); return bitmap;
    }
    private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    private static void Until(Func<bool> predicate) { var end = DateTime.UtcNow.AddSeconds(5); while (!predicate() && DateTime.UtcNow < end) { Pump(); Thread.Sleep(1); } Require(predicate(), "Wallpaper fixture did not finish."); Pump(); }
    private static void Complete(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
    private sealed class WallpaperStore(byte[] png) : IWallpaperStore
    {
        public int Captures;
        public string Path = "wallpapers/fixture-1.png";
        public List<string> Deleted { get; } = [];
        public Task<string> CaptureAsync(string sourcePath, CancellationToken token = default) { Captures++; return Task.FromResult(Captures == 1 ? Path : $"wallpapers/fixture-{Captures}.png"); }
        public Task<byte[]?> ReadAsync(string storedPath, CancellationToken token = default) => Task.FromResult<byte[]?>(png.ToArray());
        public Task DeleteAsync(string storedPath, CancellationToken token = default) { Deleted.Add(storedPath); return Task.CompletedTask; }
    }
    private sealed class MissingWallpaperStore : IWallpaperStore
    {
        public Task<string> CaptureAsync(string sourcePath, CancellationToken token = default) => throw new InvalidOperationException("Missing-resource checks must not capture.");
        public Task<byte[]?> ReadAsync(string storedPath, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public Task DeleteAsync(string storedPath, CancellationToken token = default) => throw new InvalidOperationException("Missing-resource checks must not delete.");
    }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Wallpaper checks must not launch applications."); }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Wallpaper checks must not move the pointer."); }
}
