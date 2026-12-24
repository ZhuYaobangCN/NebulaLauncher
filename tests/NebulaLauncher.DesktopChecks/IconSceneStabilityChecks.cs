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

internal static class IconSceneStabilityChecks
{
    internal static void Run()
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try { CheckSceneRebuilds(); CheckBoundedDecodedCache(); }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        Console.WriteLine("PASS: icon scene rebuilds retain decoded images synchronously, first reads avoid temporary fallback flashes, unchanged refreshes preserve the image visual, changed targets and missing resources refresh, stale completions are ignored and decoded memory is bounded; providers are fixtures.");
    }

    private static void CheckSceneRebuilds()
    {
        var icons = new DeferredIcons();
        var catalog = Catalog(@"C:\Fixture\original.exe");
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false, icons: icons);
        try
        {
            model.Open(); model.Expand("icon-group");
            var first = Tile(window);
            Require(Presenter(first).Visibility == Visibility.Hidden,
                "The first icon read displayed a temporary fallback symbol before its image.");
            icons.CompleteAll(Png(Colors.Lime)); Drain();
            var firstSource = Icon(first).Source;
            Require(firstSource.IsFrozen && Presenter(first).Visibility == Visibility.Visible,
                "The completed first read was not a visible frozen image.");

            model.SetViewport(new(1100, 700));
            var rebuilt = Tile(window);
            var imageVisual = Icon(rebuilt);
            Require(!ReferenceEquals(first, rebuilt) && ReferenceEquals(firstSource, imageVisual.Source) &&
                    Presenter(rebuilt).Visibility == Visibility.Visible,
                "A rebuilt tile lost its icon while its resource was being revalidated.");
            icons.CompleteAll(Png(Colors.Lime)); Drain();
            Require(ReferenceEquals(imageVisual, Icon(rebuilt)) && ReferenceEquals(firstSource, imageVisual.Source),
                "Unchanged PNG data recreated the image visual or decoded source.");

            model.SetViewport(new(1120, 720));
            var staleRequest = icons.Pending.Single();
            model.SetViewport(new(1140, 740));
            var currentRequest = icons.Pending.Last();
            currentRequest.SetResult(Png(Colors.Blue)); Drain();
            staleRequest.SetResult(Png(Colors.Red)); Drain();
            model.SetViewport(new(1160, 760));
            Require(PixelColor((BitmapSource)Icon(Tile(window)).Source) == Colors.Blue,
                "A canceled scene completion overwrote the current decoded icon cache.");
            icons.CompleteAll(Png(Colors.Blue)); Drain();

            model.SetCatalog(Catalog(@"C:\Fixture\replacement.exe")); model.Expand("icon-group");
            Require(Presenter(Tile(window)).Visibility == Visibility.Hidden,
                "Replacing the target under the same item identity reused the old application's icon.");
            icons.CompleteAll(Png(Colors.Gold)); Drain();
            Require(PixelColor((BitmapSource)Icon(Tile(window)).Source) == Colors.Gold,
                "A replacement target did not receive its own icon.");

            model.SetViewport(new(1180, 780));
            icons.CompleteAll(null); Drain();
            Require(Presenter(Tile(window)).Visibility == Visibility.Visible && Presenter(Tile(window)).Content is not Image,
                "A resource that became unavailable left a stale image or invisible fallback.");

            model.SetViewport(new(1200, 800));
            Require(Presenter(Tile(window)).Visibility == Visibility.Hidden,
                "The missing icon's old image remained in the decoded cache.");
            model.Hide(); icons.CompleteAll(Png(Colors.Red)); Drain();
            model.Open(); model.Expand("icon-group");
            Require(Presenter(Tile(window)).Visibility == Visibility.Hidden,
                "A hidden scene's late result populated the next scene's icon cache.");
            icons.CompleteAll(null); Drain();
        }
        finally { window.Quit(); }
    }

    private static void CheckBoundedDecodedCache()
    {
        var cache = new DecodedApplicationIconCache<string>(maximumEntries: 2, maximumPixels: 3);
        var first = cache.GetOrDecode("one", Png(Colors.Lime));
        cache.GetOrDecode("two", Png(Colors.Blue));
        Require(ReferenceEquals(first, cache.GetOrDecode("one", Png(Colors.Lime))),
            "Byte-equivalent PNG data did not reuse its frozen decoded image.");
        cache.GetOrDecode("three", Png(Colors.Gold));
        Require(cache.TryGet("one") is not null && cache.TryGet("two") is null,
            "The decoded icon count limit did not evict the least recently used identity.");
        Require(!ReferenceEquals(first, cache.GetOrDecode("one", Png(Colors.Red))),
            "Changed icon content reused stale pixels.");
        cache.GetOrDecode("large", Png(Colors.Magenta, 2));
        Require(cache.TryGet("large") is null && cache.TryGet("one") is not null,
            "An oversized decoded icon bypassed the pixel budget or evicted all small cached icons.");
    }

    private static CatalogSnapshot Catalog(string target) => new([new("icon-group", "Icons", "#73A6BB")],
        [new("icon-app", "Icon Fixture", "icon-group", "fixture", new(LaunchTargetKind.Executable, target), true)]);
    private static HexTileButton Tile(MainWindow window) => ((Dictionary<string, HexTileButton>)typeof(MainWindow)
        .GetField("_buttons", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!)["icon-app"];
    private static ContentControl Presenter(HexTileButton tile) => (ContentControl)typeof(HexTileButton)
        .GetField("_iconPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tile)!;
    private static Image Icon(HexTileButton tile) => Presenter(tile).Content as Image
        ?? throw new InvalidOperationException("The fixture tile does not contain a native image.");
    private static Color PixelColor(BitmapSource source)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[4]; bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }
    private static byte[] Png(Color color, int size = 1)
    {
        var pixels = Enumerable.Range(0, size * size).SelectMany(_ => new[] { color.B, color.G, color.R, color.A }).ToArray();
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class DeferredIcons : IApplicationIconProvider
    {
        internal List<TaskCompletionSource<byte[]?>> Requests { get; } = [];
        internal TaskCompletionSource<byte[]?>[] Pending => Requests.Where(request => !request.Task.IsCompleted).ToArray();
        public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken cancellationToken = default)
        {
            // Deliberately ignore cancellation to verify the view's late-result guard.
            var request = new TaskCompletionSource<byte[]?>(); Requests.Add(request); return request.Task;
        }
        internal void CompleteAll(byte[]? bytes) { foreach (var request in Pending) request.SetResult(bytes); }
    }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch icon fixtures."); }
    private sealed class NoPointer : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Never move the pointer during icon checks."); }
}
