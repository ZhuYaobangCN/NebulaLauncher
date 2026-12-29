using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Features;
using NebulaLauncher.Application.Display;
using NebulaLauncher.App.Controls;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Shell;
using NebulaLauncher.Infrastructure.Windows.Input;

namespace NebulaLauncher.DesktopChecks;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var output = Path.GetFullPath(args.FirstOrDefault(argument => argument != "--widget-visuals") ?? "work/desktop-checks");
            Directory.CreateDirectory(output);
            var app = new NebulaLauncher.App.App { IsVerificationHost = true };
            app.InitializeComponent();
            if (args.Contains("--widget-visuals"))
            {
                WidgetChecks.Run(output);
                DesktopWidgetPresentationChecks.Run();
                DesktopWidgetProjectionChecks.Run();
                SystemStatusWidgetChecks.Run(output);
                AudioSpectrumWidgetChecks.Run(output);
                AudioSpectrumSkinChecks.Run(output);
                AiUsageWidgetChecks.Run(output);
                ExternalPluginChecks.Run(output);
                SystemStatusHistoryChartChecks.Run(output);
                WidgetResizeGestureChecks.Run();
                WidgetInstrumentStyleChecks.Run(output);
                WidgetShortcutScopedModelChecks.Run();
                WidgetShortcutInlineChecks.Run(output);
                app.Shutdown();
                Console.WriteLine($"Widget snapshots: {output}");
                return 0;
            }
            var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new ShellApplicationLauncher(), true);
            var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), animationsEnabled: false);
            model.Open();
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "overview.png"));
            if (model.Tiles.Count != 4) throw new InvalidOperationException("Overview category count is incorrect.");
            CheckWallpaperPresentation(window, output);
            WallpaperChecks.Run(output);
            Capture(window.SnapshotSurface, 1920, 1080, Path.Combine(output, "wallpaper-overview.png"));
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "overview.png"));
            model.Expand("create");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "expanded.png"));
            if (model.Tiles.Count != 9 || model.Tiles.Count(x => x.IsCategory) != 1)
                throw new InvalidOperationException("Expanded scene does not match the interaction contract.");
            RaiseRightClick(Descendants<HexTileButton>(window.SnapshotSurface).First());
            if (model.Session.Stage != LauncherStage.Overview) throw new InvalidOperationException("Right-click did not return to overview.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "compact.png"));
            RaiseRightClick(Descendants<HexTileButton>(window.SnapshotSurface).First());
            if (model.Session.Stage != LauncherStage.Hidden) throw new InvalidOperationException("Overview right-click did not hide.");
            CheckIconRendering(output);
            IconSceneStabilityChecks.Run();
            TileAppearanceChecks.Run(output);
            ApplicationSizingChecks.Run(output);
            LaunchMotionChecks.Run();
            CategoryExpansionMotionChecks.Run();
            CheckFunctionalOverview(output);
            CheckLayoutEditing(output);
            CheckRemovalAndTransparency(output);
            CheckCategoryTransfer(output);
            CheckCustomCategorySettings(output);
            CategorySourceChecks.Run(output);
            TilePointerActionsChecks.Run(output);
            ApplicationContextMenuChecks.Run(output);
            MediaLibraryChecks.Run(output);
            CustomIconChecks.Run(output);
            ShortcutCustomizationChecks.Run(output);
            CheckUnifiedSettings(output);
            CheckNetworkSettings(output);
            CheckInitialSearchAndInputSettings(output);
            CheckKeyboardNavigation(output);
            SymbolSearchChecks.Run(output);
            CheckApplicationLaunch(output);
            CheckLayoutHistory(output);
            CheckBackupSettings(output);
            CheckAutoStartAndBrandIcon(output);
            TaskbarSettingsChecks.Run(output);
            RecentApplicationsChecks.Run(output);
            RecentCompactChromeChecks.Run(output);
            AuxiliaryFeatureSwitchChecks.Run();
            SettingsRefinementChecks.Run(output);
            WidgetChecks.Run(output);
            DesktopWidgetPresentationChecks.Run();
            DesktopWidgetProjectionChecks.Run();
            SystemStatusWidgetChecks.Run(output);
            AudioSpectrumWidgetChecks.Run(output);
            AudioSpectrumSkinChecks.Run(output);
            AiUsageWidgetChecks.Run(output);
            SystemStatusHistoryChartChecks.Run(output);
            WidgetResizeGestureChecks.Run();
            WidgetInstrumentStyleChecks.Run(output);
            WidgetShortcutRuntimeChecks.Run();
            WidgetShortcutUiChecks.Run(output);
            WidgetShortcutScopedModelChecks.Run();
            WidgetShortcutInlineChecks.Run(output);
            FrequencySkinAndComponentChecks.Run(output);
            ExternalPluginChecks.Run(output);
            CheckHotkeyLifecycle();
            CheckScreenFlipFeature();
            CheckScreenLockFeature(output, (ImageBrush)((Grid)window.SnapshotSurface).Background);
            CheckNetworkScreenLockIntegration();
            CheckDisplayPreflight();
            window.Quit();
            app.Shutdown();
            Console.WriteLine("PASS: WPF wallpaper, settings, tile editing, network launch guard, native hotkeys, screen-flip and screen-lock lifecycle. Proxy and input locking used fixtures; desktop input and orientation unchanged.");
            Console.WriteLine($"Snapshots: {output}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void RaiseRightClick(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
    { RoutedEvent = Mouse.PreviewMouseUpEvent });

    private static void CheckWallpaperPresentation(NebulaLauncher.App.MainWindow window, string output)
    {
        var surface = (Grid)window.SnapshotSurface;
        if (surface.Background is not ImageBrush wallpaper ||
            wallpaper.ImageSource is not BitmapSource { PixelWidth: 1920, PixelHeight: 1080 })
            throw new InvalidOperationException("Packaged wallpaper did not load at its original dimensions.");
        if (!window.AllowsTransparency || window.Background is not SolidColorBrush { Color.A: 0 } || window.Opacity != 1)
            throw new InvalidOperationException("The window must allow the composited surface to remain transparent.");

        // Distinct opaque blocks expose asymmetric crops and edge tints hidden by the dark wallpaper.
        const int sourceWidth = 960, sourceHeight = 540;
        var sourcePixels = new byte[sourceWidth * sourceHeight * 4];
        for (var y = 0; y < sourceHeight; y++)
        for (var x = 0; x < sourceWidth; x++)
        {
            var offset = (y * sourceWidth + x) * 4;
            sourcePixels[offset] = (byte)(100 + ((x / 160 + y / 135) % 2) * 80);
            sourcePixels[offset + 1] = (byte)(40 + y / 135 * 50);
            sourcePixels[offset + 2] = (byte)(40 + x / 160 * 30);
            sourcePixels[offset + 3] = 255;
        }
        var fixture = wallpaper.Clone();
        fixture.ImageSource = BitmapSource.Create(sourceWidth, sourceHeight, 96, 96, PixelFormats.Bgra32,
            null, sourcePixels, sourceWidth * 4);
        surface.Background = fixture;
        try
        {
            foreach (var (width, height) in new[] { (1920, 1080), (1280, 800), (2560, 1080), (900, 1200) })
            {
                var frame = Capture(surface, width, height, Path.Combine(output, $"wallpaper-check-{width}x{height}.png"));
                var pixels = new byte[width * height * 4];
                frame.CopyPixels(pixels, width * 4, 0);
                for (var offset = 3; offset < pixels.Length; offset += 4)
                    if (Math.Abs(pixels[offset] - 204) > 1)
                        throw new InvalidOperationException($"Whole-scene transparency is not 20% at {width}x{height}, pixel {offset / 4}.");

                // A cover image uses the larger scale and removes equal overflow on opposing edges.
                var scale = Math.Max((double)width / sourceWidth, (double)height / sourceHeight);
                var left = (width - sourceWidth * scale) / 2;
                var top = (height - sourceHeight * scale) / 2;
                var samples = Enumerable.Range(0, (width - 8) / 64 + 1).SelectMany(i => new[] { (4 + i * 64, 4), (4 + i * 64, height - 5) })
                    .Concat(Enumerable.Range(0, (height - 8) / 64 + 1).SelectMany(i => new[] { (4, 4 + i * 64), (width - 5, 4 + i * 64) }));
                foreach (var (x, y) in samples)
                {
                    var sourceX = (x + 0.5 - left) / scale;
                    var sourceY = (y + 0.5 - top) / scale;
                    if (sourceX % 160 < 2 || sourceX % 160 > 158 || sourceY % 135 < 2 || sourceY % 135 > 133) continue;
                    var sourceOffset = ((int)sourceY * sourceWidth + (int)sourceX) * 4;
                    var destinationOffset = (y * width + x) * 4;
                    for (var channel = 0; channel < 3; channel++)
                        if (Math.Abs(pixels[destinationOffset + channel] - sourcePixels[sourceOffset + channel] * 0.8) > 2)
                            throw new InvalidOperationException($"Wallpaper crop or tint differs at {width}x{height}, ({x}, {y}).");
                }
            }
        }
        finally { surface.Background = wallpaper; }
        Capture(surface, 2560, 1080, Path.Combine(output, "wallpaper-ultrawide.png"));
        Capture(surface, 900, 1200, Path.Combine(output, "wallpaper-portrait.png"));
    }

    private static void CheckLayoutEditing(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open();
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "editing-overview.png"));
        var edit = Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "EditButton");
        Click(window.SnapshotSurface, "SettingsButton");
        ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true;
        Click(window.SnapshotSurface, "SettingsEditButton");
        if (!model.IsEditing || !Equals(edit.Content, "完成调整")) throw new InvalidOperationException("Edit toggle is not bound.");
        var tile = model.Tiles[0];
        var button = Descendants<HexTileButton>(window.SnapshotSurface).First();
        var start = new Point(tile.Placement.Center.X + 10, tile.Placement.Center.Y + 8);
        // The initial upper-left category can touch the safe boundary. Move inward so the
        // pointer-offset assertion measures dragging rather than intentional boundary clamping.
        var expectedCenter = new LayoutPoint(tile.Placement.Center.X + 22, tile.Placement.Center.Y + 10);
        if (model.PreviewMove(tile, expectedCenter)?.Center != expectedCenter)
            throw new InvalidOperationException("The category drag fixture must use an unclamped legal destination.");
        var destination = new Point(expectedCenter.X + 10, expectedCenter.Y + 8);
        window.BeginTileDrag(button, tile, start);
        var blockedBy = model.Tiles[1];
        window.UpdateTileDrag(new(blockedBy.Placement.Center.X + 10, blockedBy.Placement.Center.Y + 8));
        if (!model.Status.Contains(blockedBy.Name, StringComparison.Ordinal) || !model.Status.Contains("距离太近", StringComparison.Ordinal))
            throw new InvalidOperationException("Category rejection must identify the visible overlapping category.");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "category-placement-blocked.png"));
        window.CancelDrag();
        window.BeginTileDrag(button, tile, start);
        window.UpdateTileDrag(destination);
        RaiseRightClick(button);
        if (model.Session.Stage != LauncherStage.Overview || model.Tiles[0] != tile ||
            Math.Abs(Canvas.GetLeft(button) - (tile.Placement.Center.X - tile.Placement.Radius)) > 0.01)
            throw new InvalidOperationException("Right-click during drag must cancel without navigation or displacement.");
        window.BeginTileDrag(button, tile, start);
        window.UpdateTileDrag(destination);
        window.FinishTileDragAsync().GetAwaiter().GetResult();
        if (model.Tiles[0].Placement.Center.DistanceTo(expectedCenter) > 0.01)
            throw new InvalidOperationException("WPF category drag did not retain its pointer offset.");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "editing-overview.png"));
        edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        model.Expand(tile.Id);
        Click(window.SnapshotSurface, "SettingsButton");
        ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true;
        Click(window.SnapshotSurface, "SettingsEditButton");
        var apps = model.Tiles.Where(t => !t.IsCategory).ToArray();
        var appButtons = Descendants<HexTileButton>(window.SnapshotSurface).Skip(1).ToArray();
        appButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // NoApplicationLaunch throws if editing leaks a click.
        var from = new Point(apps[0].Placement.Center.X, apps[0].Placement.Center.Y);
        var to = new Point(apps[1].Placement.Center.X, apps[1].Placement.Center.Y);
        window.BeginTileDrag(appButtons[0], apps[0], from);
        window.UpdateTileDrag(to);
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "editing-drag-preview.png"));
        using (var source = new HwndSource(new HwndSourceParameters("Nebula drag key test") { Width = 0, Height = 0, WindowStyle = 0 }))
            appButtons[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (model.Session.Stage != LauncherStage.Category || model.Tiles.First(t => t.Id == apps[0].Id) != apps[0])
            throw new InvalidOperationException("Escape during drag must cancel without hiding.");
        window.BeginTileDrag(appButtons[0], apps[0], from);
        window.UpdateTileDrag(new(from.X + 1, from.Y + 1));
        window.FinishTileDragAsync().GetAwaiter().GetResult();
        if (model.Tiles.First(t => t.Id == apps[0].Id) != apps[0]) throw new InvalidOperationException("Pointer jitter changed layout.");
        window.BeginTileDrag(appButtons[0], apps[0], from);
        window.UpdateTileDrag(to);
        window.FinishTileDragAsync().GetAwaiter().GetResult();
        if (model.Tiles.Single(t => t.Id == apps[0].Id).Placement.Center != apps[1].Placement.Center ||
            model.Tiles.Single(t => t.Id == apps[1].Id).Placement.Center != apps[0].Placement.Center)
            throw new InvalidOperationException("WPF application drop did not swap the occupied cell.");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "editing-applications.png"));
        Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "editing-compact.png"));
        window.Quit();
    }

    private static void CheckFunctionalOverview(string output)
    {
        string[] names = ["Steam", "Word", "Blender", "Spotify", "Visual Studio", "微信", "文件管理", "未识别的工具"];
        var items = names.Select((name, index) => new LauncherItem($"fixture:{index}", name,
            ApplicationCategoryClassifier.Classify(name, new()), "fixture", new(LaunchTargetKind.Shortcut, ""), true)).ToArray();
        var catalog = new CatalogSnapshot([.. FunctionalCategories.All, new("manual", "我的快捷方式", "#B7A7ED")], items);
        var model = new MainViewModel(CatalogProjector.Apply(catalog, []), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open();
        Capture(window.SnapshotSurface, 1920, 1080, Path.Combine(output, "functional-overview.png"));
        if (model.Tiles.Count != 9) throw new InvalidOperationException("Functional category projection lost a group.");
        model.Expand(FunctionalCategories.Games);
        if (model.Tiles.Count != 2 || !model.Tiles.Any(t => t.Name == "Steam"))
            throw new InvalidOperationException("Functional game category did not expand.");
        window.Quit();
    }

    private static void CheckRemovalAndTransparency(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open(); model.ToggleEditing();
        Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "editing-controls.png"));
        var surface = window.SnapshotSurface;
        var canvas = Descendants<Canvas>(surface).Single(c => c.Name == "SceneCanvas");
        var target = Descendants<Border>(surface).Single(b => b.Name == "RemoveTarget");
        var drop = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), canvas);
        var tile = model.Tiles[0];
        var button = Descendants<HexTileButton>(surface).First();
        var start = new Point(tile.Placement.Center.X, tile.Placement.Center.Y);
        window.BeginTileDrag(button, tile, start); window.UpdateTileDrag(drop);
        Capture(surface, 960, 600, Path.Combine(output, "remove-drop-preview.png"));
        RaiseRightClick(button);
        if (model.HiddenEntries.Count != 0) throw new InvalidOperationException("Cancelled removal changed visibility.");
        window.BeginTileDrag(button, tile, start); window.UpdateTileDrag(drop);
        window.FinishTileDragAsync().GetAwaiter().GetResult();
        if (model.HiddenEntries.Count != 1 || model.Tiles.Any(t => t.Id == tile.Id))
            throw new InvalidOperationException("Dropping a category on the footer did not hide it.");
        Descendants<Button>(surface).Single(b => b.Name == "HiddenButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Capture(surface, 960, 600, Path.Combine(output, "restore-icons.png"));
        Descendants<Button>(surface).Single(b => Equals(b.Content, "恢复选中")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (model.HiddenEntries.Count != 0 || !model.Tiles.Any(t => t.Id == tile.Id))
            throw new InvalidOperationException("Restore button did not recover the removed category.");
        RaiseRightClick(Descendants<ListBox>(surface).Single(l => l.Name == "HiddenList"));
        if (!model.IsEditing) throw new InvalidOperationException("Closing restore panel left editing.");
        Click(surface, "SettingsButton");
        ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true;
        var slider = Descendants<Slider>(surface).Single(control => control.Name == "TransparencySlider");
        foreach (var percent in new[] { 0, 45, 80 })
        {
            slider.SetCurrentValue(Slider.ValueProperty, (double)percent);
            var frame = Capture(surface, 960, 600, Path.Combine(output, $"transparency-{percent}.png"));
            var pixel = new byte[4]; frame.CopyPixels(new Int32Rect(2, 2, 1, 1), pixel, 4, 0);
            if (Math.Abs(pixel[3] - 255 * (1 - percent / 100d)) > 1 || model.Settings.TransparencyPercent != percent)
                throw new InvalidOperationException("Transparency slider did not update and save the composited opacity.");
        }
        window.Quit();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) yield return found;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void CheckCategoryTransfer(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open(); Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "transfer-before.png"));
        model.Expand("create"); model.ToggleEditing();
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "transfer-editing.png"));
        var tile = model.Tiles.First(t => !t.IsCategory);
        var button = Descendants<HexTileButton>(window.SnapshotSurface).Skip(1).First();
        var start = new Point(tile.Placement.Center.X, tile.Placement.Center.Y);
        window.BeginTileDrag(button, tile, start); window.UpdateTileDrag(new(start.X + 10, start.Y));
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "transfer-targets.png"));
        var target = Descendants<Border>(window.SnapshotSurface).Single(b => Equals(b.Tag, "build"));
        var canvas = Descendants<Canvas>(window.SnapshotSurface).Single(c => c.Name == "SceneCanvas");
        var drop = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), canvas);
        window.UpdateTileDrag(drop);
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "transfer-drop-preview.png"));
        RaiseRightClick(button);
        if (!model.Tiles.Contains(tile)) throw new InvalidOperationException("Cancelled category transfer lost the item.");
        window.BeginTileDrag(button, tile, start); window.UpdateTileDrag(drop);
        window.FinishTileDragAsync().GetAwaiter().GetResult();
        if (model.Tiles.Any(t => t.Id == tile.Id)) throw new InvalidOperationException("Transfer did not leave the source category.");
        model.Back(); model.Expand("build");
        if (!model.Tiles.Any(t => t.Id == tile.Id)) throw new InvalidOperationException("Transfer did not reach the target category.");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "transfer-result.png"));
        window.Quit();
    }

    private static void CheckIconRendering(string output)
    {
        using var worker = new ShellStaWorker();
        var target = new LaunchTarget(LaunchTargetKind.Executable,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        var provider = new WindowsApplicationIconProvider(worker, Path.Combine(output, "icons"));
        var png = provider.GetIconAsync(target).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("Could not extract a Windows application icon.");
        var fixtureIcons = new Dictionary<string, byte[]?> { [target.Value] = png };
        var items = new List<LauncherItem> { new("explorer", "文件管理", "test", "fixture", target) };
        foreach (var (path, name) in new[] { ("notepad.exe", "记事本"), ("cmd.exe", "命令提示符"),
            (@"WindowsPowerShell\v1.0\powershell.exe", "PowerShell"), ("Taskmgr.exe", "任务管理器") })
        {
            var executable = Path.Combine(Environment.SystemDirectory, path);
            var itemTarget = new LaunchTarget(LaunchTargetKind.Executable, executable);
            fixtureIcons[executable] = provider.GetIconAsync(itemTarget).GetAwaiter().GetResult();
            items.Add(new(path, name, "test", "fixture", itemTarget));
        }
        items.Add(new("fallback", "未提供图标的应用", "test", "fixture", new(LaunchTargetKind.Executable, "missing")));
        var model = new MainViewModel(new([new("test", "图标验证", "#87CBB7")], items),
            new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), false);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false, new FixtureIcons(fixtureIcons));
        model.Open();
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "icon-overview.png"));
        model.Expand("test");
        Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "real-icon.png"));
        if (!Descendants<HexTileButton>(window.SnapshotSurface).SelectMany(Descendants<Image>).Any(x => x.Source is BitmapSource))
            throw new InvalidOperationException("The tile did not display the extracted icon.");
        foreach (var button in Descendants<HexTileButton>(window.SnapshotSurface).Skip(1))
        {
            if (Descendants<TextBlock>(button).Any() || string.IsNullOrWhiteSpace(button.ToolTip as string) ||
                string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button)))
                throw new InvalidOperationException("Application tiles must be icon-only while retaining tooltip and accessible names.");
            foreach (var image in Descendants<Image>(button))
            {
                var center = image.TranslatePoint(new Point(image.ActualWidth / 2, image.ActualHeight / 2), button);
                if (Math.Abs(center.X - button.ActualWidth / 2) > 1 || Math.Abs(center.Y - button.ActualHeight / 2) > 1 || image.Width <= 32)
                    throw new InvalidOperationException("Application icons are not enlarged and centered.");
            }
        }
        Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "icon-only-compact.png"));
        window.Quit();
    }

    private static void CheckCustomCategorySettings(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open(); model.Expand("create");
        var surface = window.SnapshotSurface;
        Capture(surface, 960, 600, Path.Combine(output, "settings-before.png"));
        Descendants<Button>(surface).Single(b => b.Name == "SettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((RadioButton)window.FindName("CategoriesTab")).IsChecked = true;
        var box = Descendants<TextBox>(surface).Single(b => b.Name == "CategoryNameBox");
        box.Text = "  我的游戏  ";
        using var source = new HwndSource(new HwndSourceParameters("Category input check") { Width = 0, Height = 0, WindowStyle = 0 });
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Back)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        box.RaiseEvent(key);
        if (model.Session.ActiveCategoryId != "create")
            throw new InvalidOperationException("Backspace in the category editor navigated away.");
        Descendants<Button>(surface).Single(b => b.Name == "CreateCategoryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!model.TransferCategories.Any(c => c.Name == "我的游戏") || box.Text != "")
            throw new InvalidOperationException("The settings button did not create a category.");
        box.Text = "我的游戏";
        Descendants<Button>(surface).Single(b => b.Name == "CreateCategoryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (model.TransferCategories.Count(c => c.Name == "我的游戏") != 1 || box.Text != "我的游戏")
            throw new InvalidOperationException("Duplicate category feedback did not retain the input.");
        Capture(surface, 960, 600, Path.Combine(output, "custom-category-settings.png"));
        RaiseRightClick(box);
        if (model.Session.ActiveCategoryId != "create" || !Descendants<ScrollViewer>(surface).Single(s => s.Name == "SceneScroller").IsEnabled)
            throw new InvalidOperationException("Closing settings did not preserve the scene.");
        model.Back(); Capture(surface, 960, 600, Path.Combine(output, "custom-category-overview.png"));
        if (!model.Tiles.Any(t => t.Name == "我的游戏")) throw new InvalidOperationException("Empty custom category was hidden.");
        window.Quit();
    }

    private sealed class FixtureIcons(IReadOnlyDictionary<string, byte[]?> icons) : IApplicationIconProvider
    {
        public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken cancellationToken = default) => Task.FromResult(icons.GetValueOrDefault(target.Value));
    }

    private static void Click(DependencyObject surface, string name) =>
        Descendants<Button>(surface).Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void CheckUnifiedSettings(string output)
    {
        var catalog = DemoCatalog.Create();
        var hiddenKey = VisibilityCustomizations.CategoryKey("focus");
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true,
            [new(hiddenKey, Hidden: true)]);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open(); var surface = window.SnapshotSurface;
        Capture(surface, 1280, 800, Path.Combine(output, "polished-overview.png"));
        Click(surface, "SettingsButton");
        ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true;
        foreach (var (width, height) in new[] { (1280, 800), (960, 600), (640, 480) })
        {
            Capture(surface, width, height, Path.Combine(output, $"settings-appearance-{width}.png"));
            var panel = Descendants<Border>(surface).Single(b => b.Name == "SettingsPanel");
            var point = panel.TranslatePoint(new Point(0, 0), surface);
            if (point.X < 0 || point.Y < 0 || point.X + panel.ActualWidth > width || point.Y + panel.ActualHeight > height)
                throw new InvalidOperationException("Settings overflow the viewport.");
        }
        Capture(surface, 1280, 800, Path.Combine(output, "settings-appearance.png"));
        if (!model.IsSettingsOpen || model.IsEditing || Descendants<ScrollViewer>(surface).Single(s => s.Name == "SceneScroller").IsEnabled)
            throw new InvalidOperationException("Settings did not isolate the scene.");
        Descendants<Slider>(surface).Single(control => control.Name == "TransparencySlider").SetCurrentValue(Slider.ValueProperty, 35d);
        if (model.Settings.TransparencyPercent != 35 || model.IsEditing) throw new InvalidOperationException("Appearance requires editing.");
        Descendants<Button>(surface).Single(b => Equals(b.Content, "恢复默认 20%")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (model.Settings.TransparencyPercent != 20) throw new InvalidOperationException("Appearance default was not restored.");
        ((RadioButton)window.FindName("CategoriesTab")).IsChecked = true;
        Capture(surface, 1280, 800, Path.Combine(output, "settings-categories.png"));
        var hiddenList = Descendants<ListBox>(surface).Single(l => l.Name == "HiddenList");
        hiddenList.SelectedIndex = 0; Click(surface, "RestoreButton");
        if (model.IsEditing || model.HiddenEntries.Count != 0 || !model.ManagedCategories.Any(c => c.Id == "focus"))
            throw new InvalidOperationException("Settings restoration required editing or lost the category.");
        var categories = Descendants<ListBox>(surface).Single(l => l.Name == "CategoryList");
        categories.SelectedValue = "build";
        Click(surface, "EditCategoryButton");
        if (model.IsSettingsOpen || !model.IsEditing || model.Session.ActiveCategoryId != "build")
            throw new InvalidOperationException("Category settings did not open the selected category for editing.");
        Capture(surface, 1280, 800, Path.Combine(output, "settings-to-edit.png"));
        Click(surface, "SettingsButton");
        ((RadioButton)window.FindName("ShortcutsTab")).IsChecked = true;
        Capture(surface, 1280, 800, Path.Combine(output, "settings-shortcuts.png"));
        using var source = new HwndSource(new HwndSourceParameters("Settings Escape check") { Width = 0, Height = 0, WindowStyle = 0 });
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (model.IsSettingsOpen || !model.IsEditing || model.Session.ActiveCategoryId != "build")
            throw new InvalidOperationException("Escape did not close settings while preserving editing.");
        Click(surface, "SettingsButton");
        model.Hide(); model.Open();
        if (model.IsSettingsOpen || model.IsEditing) throw new InvalidOperationException("Reopening leaked settings state.");
        window.Quit();
    }

    private sealed class NoApplicationLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Checks must not launch applications.");
    }

    private static void CheckNetworkSettings(string output)
    {
        var catalog = DemoCatalog.Create(); var item = catalog.Items[0];
        var environment = new DesktopNetworkFixture(); var launcher = new DesktopCountingLauncher();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), launcher, true, networkEnvironment: environment);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        model.Open(); var surface = window.SnapshotSurface;
        Capture(surface, 1280, 800, Path.Combine(output, "network-before.png"));
        Click(surface, "SettingsButton");
        ((RadioButton)window.FindName("NetworkTab")).IsChecked = true;
        Click(surface, "SaveNetworkConnectionButton"); Click(surface, "TestNetworkConnectionButton");
        if (!model.Network.Status.Contains("已连接") || environment.Reads != 1)
            throw new InvalidOperationException("Network connection controls did not read the fixture.");
        Capture(surface, 1280, 800, Path.Combine(output, "network-connection.png"));
        var endpoint = Descendants<TextBox>(surface).Single(b => b.Name == "ControllerEndpointBox");
        if (endpoint.Text != model.Network.Connection.Endpoint) throw new InvalidOperationException("Controller address binding is missing.");
        var textView = Descendants<FrameworkElement>(endpoint).Single(v => v.GetType().Name == "TextBoxView");
        if (textView.ActualHeight < 14) throw new InvalidOperationException("Text input padding clips the saved controller address.");
        Descendants<TextBlock>(surface).Single(b => b.Name == "NetworkConnectionStatus").BringIntoView();
        surface.UpdateLayout();
        Capture(surface, 1280, 800, Path.Combine(output, "network-connection-status.png"));
        Capture(surface, 640, 480, Path.Combine(output, "network-connection-compact.png"));
        ((RadioButton)window.FindName("CategoriesTab")).IsChecked = true;
        Capture(surface, 1280, 800, Path.Combine(output, "network-rule-before.png"));
        model.CloseSettings(); model.Expand(item.CategoryId);
        var applicationButton = Descendants<HexTileButton>(surface).Single(b => ((SceneTile)b.Tag).Id == item.Id);
        RaiseRightClick(applicationButton);
        if (!model.IsApplicationSettingsOpen || !model.IsApplicationContextMenuOpen || model.Session.Stage != LauncherStage.Category || model.IsSceneInteractive)
            throw new InvalidOperationException("Application right-click did not open its compact context menu.");
        Click(surface, "OpenNetworkSettingsButton");
        if (!model.IsApplicationDetailSettingsOpen || !model.IsNetworkDetailSection)
            throw new InvalidOperationException("Network entry did not expand the dedicated network detail window.");
        Descendants<ComboBox>(surface).Single(c => c.Name == "NetworkConditionBox").SelectedValue = NetworkConditionKind.SelectedProxy;
        Descendants<ComboBox>(surface).Single(c => c.Name == "NetworkGroupBox").SelectedItem = "工作";
        Descendants<ComboBox>(surface).Single(c => c.Name == "NetworkSelectionBox").SelectedItem = "节点 B";
        Click(surface, "SaveNetworkRuleButton");
        if (!model.Network.Applications.Single(a => a.Id == item.Id).Rule.Contains("节点 B"))
            throw new InvalidOperationException("ComboBox selection did not save the network rule.");
        Descendants<TextBlock>(surface).Single(b => b.Name == "NetworkRuleStatus").BringIntoView(); surface.UpdateLayout();
        Capture(surface, 1280, 800, Path.Combine(output, "network-application-rule.png"));
        var conditionBox = Descendants<ComboBox>(surface).Single(c => c.Name == "NetworkConditionBox");
        if (!Descendants<TextBlock>(conditionBox).Any(t => t.Text == "要求代理组选择指定节点"))
            throw new InvalidOperationException("Condition selector does not display its user-facing name.");
        RaiseRightClick(applicationButton);
        if (model.IsApplicationSettingsOpen || model.Session.Stage != LauncherStage.Category)
            throw new InvalidOperationException("Closing application settings changed the scene.");
        model.Activate(model.Tiles.Single(t => t.Id == item.Id));
        Capture(surface, 1280, 800, Path.Combine(output, "network-launch-check.png"));
        Capture(surface, 640, 480, Path.Combine(output, "network-launch-check-compact.png"));
        var launchPanel = Descendants<Border>(surface).Single(b => b.Name == "NetworkLaunchPanel");
        if (launchPanel.ActualHeight > 432) throw new InvalidOperationException("Launch prompt overflows the compact window.");
        if (!model.IsLaunchPromptOpen || launcher.Count != 0 || !model.CanSwitchNetwork || model.IsSceneInteractive)
            throw new InvalidOperationException("Launch mismatch did not pause the scene.");
        RaiseRightClick(Descendants<Button>(surface).Single(b => b.Name == "LaunchCancelButton"));
        if (model.IsLaunchPromptOpen || model.Session.Stage != LauncherStage.Category)
            throw new InvalidOperationException("Right-click did not cancel the launch check in place.");
        model.Activate(model.Tiles.Single(t => t.Id == item.Id));
        Click(surface, "LaunchSwitchButton");
        if (launcher.Count != 1 || environment.Switches != 1 || model.Session.Stage != LauncherStage.Hidden)
            throw new InvalidOperationException("Switch action did not recheck before the fixture launch.");
        window.Quit();
    }

    private sealed class DesktopCountingLauncher : IApplicationLauncher
    { public int Count { get; private set; } public void Launch(LauncherItem item) => Count++; }

    private static void CheckInitialSearchAndInputSettings(string output)
    {
        var categories = new[] { new Category("work", "办公学习", "#73A6BB"), new Category("network", "网络通讯", "#79BDAD") };
        var items = Enumerable.Range(0, 72).Select(i => new LauncherItem($"w{i}", $"Word {i}", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\word.exe"), true))
            .Append(new("wechat", "微信", "network", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\wechat.exe"), true)).ToArray();
        var input = new DesktopInputFixture(); var launcher = new DesktopCountingLauncher();
        var model = new MainViewModel(new(categories, items), new(), new HoneycombLayoutEngine(), launcher, true, inputMethods: input);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false, inputMethods: input);
        model.Open(); var surface = window.SnapshotSurface; Capture(surface, 1280, 800, Path.Combine(output, "search-before.png"));
        var source = new HwndSource(new HwndSourceParameters("initial-search-fixture") { Width = 0, Height = 0 });
        try
        {
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.W) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            if (model.Session.Stage != LauncherStage.Search || model.Tiles.Count != 73 || model.SearchGroups.Count != 2 || launcher.Count != 0)
                throw new InvalidOperationException("Letter and pinyin search did not group every matching application.");
            Capture(surface, 1280, 800, Path.Combine(output, "initial-search.png"));
            Capture(surface, 640, 480, Path.Combine(output, "initial-search-compact.png"));
            var canvas = Descendants<Canvas>(surface).Single(c => c.Name == "SceneCanvas");
            var scroller = Descendants<ScrollViewer>(surface).Single(c => c.Name == "SceneScroller");
            scroller.ScrollToBottom(); Capture(surface, 640, 480, Path.Combine(output, "initial-search-last-category.png"));
            var button = Descendants<HexTileButton>(canvas).Single(b => ((SceneTile)b.Tag).Id == "wechat");
            RaiseRightClick(Descendants<System.Windows.Shapes.Path>(button).First());
            if (!model.IsApplicationSettingsOpen || !model.IsApplicationContextMenuOpen || model.ApplicationSettingsName != "微信" || launcher.Count != 0)
                throw new InvalidOperationException("Right-click from a tile child did not select that application.");
            Click(surface, "OpenInputSettingsButton");
            if (!model.IsApplicationDetailSettingsOpen || !model.IsInputDetailSection)
                throw new InvalidOperationException("Input entry did not expand the dedicated input detail window.");
            var profiles = Descendants<ComboBox>(surface).Single(c => c.Name == "InputProfileBox"); profiles.SelectedIndex = 1;
            var path = Descendants<TextBox>(surface).Single(c => c.Name == "InputExecutableBox"); path.Text = @"C:\Fixture\wechat.exe";
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Back) { RoutedEvent = Keyboard.PreviewKeyDownEvent }; path.RaiseEvent(key);
            if (key.Handled || model.Session.Stage != LauncherStage.Search) throw new InvalidOperationException("Application settings lost keyboard editing semantics.");
            Click(surface, "SaveInputRuleButton");
            if (model.InputBindings.Count != 1 || model.InputBindings[0].Rule.ProfileId != "fixture-english")
                throw new InvalidOperationException("Input method editor did not save the selected profile.");
            Capture(surface, 1280, 800, Path.Combine(output, "application-settings.png"));
            Capture(surface, 640, 480, Path.Combine(output, "application-settings-compact.png"));
            // Model the editor's logical focus without activating a desktop window or changing real input.
            FocusManager.SetFocusedElement(window, path);
            path.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            if (model.IsApplicationSettingsOpen || model.Session.Stage != LauncherStage.Search) throw new InvalidOperationException("Editor closing did not preserve search.");
            CompleteDispatcherTask(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task, "editor focus restoration");
            if (!ReferenceEquals(FocusManager.GetFocusedElement(window), surface) || !surface.Focusable)
                throw new InvalidOperationException("Closing application settings left keyboard focus in the collapsed editor.");
            ((UIElement)FocusManager.GetFocusedElement(window)).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Z) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            if (model.Tiles.Count != 0 || !model.Status.Contains("没有")) throw new InvalidOperationException("Empty search lacks a usable state.");
            Capture(surface, 640, 480, Path.Combine(output, "initial-search-empty.png"));
            RaiseRightClick(canvas); if (model.Session.Stage != LauncherStage.Overview) throw new InvalidOperationException("Blank right-click did not return from search.");

            foreach (var close in new[] { "button", "right-click", "escape" })
            {
                model.Expand("network");
                CompleteDispatcherTask(model.OpenApplicationSettingsAsync(model.Tiles.Single(t => t.Id == "wechat")), "reopen application settings");
                Click(surface, "OpenInputSettingsButton");
                FocusManager.SetFocusedElement(window, path);
                var editingKey = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.W) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                path.RaiseEvent(editingKey);
                if (editingKey.Handled || !InputMethod.GetIsInputMethodEnabled(path) || model.Session.Stage != LauncherStage.Category)
                    throw new InvalidOperationException("Repeated editor entry intercepted typing or disabled text composition.");
                if (close == "button") Click(surface, "CloseApplicationSettingsButton");
                else if (close == "right-click") RaiseRightClick(path);
                else path.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                CompleteDispatcherTask(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task, $"{close} focus restoration");
                if (model.IsApplicationSettingsOpen || model.Session.Stage != LauncherStage.Category || !ReferenceEquals(FocusManager.GetFocusedElement(window), surface))
                    throw new InvalidOperationException($"{close} lost the category or retained editor focus.");
                RaiseRightClick(canvas);
                surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.W) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                if (model.Session.Stage != LauncherStage.Search || model.Tiles.Count != 73 || launcher.Count != 0)
                    throw new InvalidOperationException($"Letter search stopped after closing application settings with {close}.");
                RaiseRightClick(canvas);
            }

            model.Expand("network");
            var applicationTile = model.Tiles.Single(t => t.Id == "wechat");
            CompleteDispatcherTask(model.OpenApplicationSettingsAsync(applicationTile), "first editor entry");
            model.CloseApplicationSettings();
            CompleteDispatcherTask(model.OpenApplicationSettingsAsync(applicationTile), "rapid editor reentry");
            model.OpenApplicationDetailSettings(ApplicationDetailSection.Input);
            FocusManager.SetFocusedElement(window, path);
            CompleteDispatcherTask(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task, "stale editor close callback");
            if (!model.IsApplicationSettingsOpen || !ReferenceEquals(FocusManager.GetFocusedElement(window), path))
                throw new InvalidOperationException("A stale close callback stole focus from a reopened editor.");
            model.CloseApplicationSettings(); model.Hide();
            CompleteDispatcherTask(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task, "hidden scene callback");
            if (model.Session.Stage != LauncherStage.Hidden || !ReferenceEquals(FocusManager.GetFocusedElement(window), path))
                throw new InvalidOperationException("A stale close callback refocused a hidden scene.");
            model.Open();

            var settingsButton = Descendants<Button>(surface).Single(b => b.Name == "SettingsButton");
            // Explicitly enable IME on a fixture recipient, so ancestor values cannot hide this regression.
            InputMethod.SetIsInputMethodEnabled(settingsButton, true);
            var buttonImeBefore = InputMethod.GetIsInputMethodEnabled(settingsButton);
            FocusManager.SetFocusedElement(window, settingsButton);
            window.ApplyInputMode(true); window.ApplyInputMode(true);
            if (input.Begun != 1 || InputMethod.GetIsInputMethodEnabled(surface) || InputMethod.GetIsInputMethodEnabled(window) || InputMethod.GetIsInputMethodEnabled(settingsButton))
                throw new InvalidOperationException("Launcher English mode did not disable IME on its actual focused control.");
            surface.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, settingsButton, surface)
                { RoutedEvent = Keyboard.PreviewGotKeyboardFocusEvent });
            if (InputMethod.GetIsInputMethodEnabled(settingsButton) != buttonImeBefore || InputMethod.GetIsInputMethodEnabled(surface))
                throw new InvalidOperationException("Moving scene focus did not restore the previous recipient while keeping the scene in direct-key mode.");
            window.ApplyInputMode(false);
            if (input.Ended != 1 || !InputMethod.GetIsInputMethodEnabled(surface) || !InputMethod.GetIsInputMethodEnabled(window) || InputMethod.GetIsInputMethodEnabled(settingsButton) != buttonImeBefore)
                throw new InvalidOperationException($"Leaving the scene did not restore IME: ended={input.Ended}, surface={InputMethod.GetIsInputMethodEnabled(surface)}, window={InputMethod.GetIsInputMethodEnabled(window)}, button={InputMethod.GetIsInputMethodEnabled(settingsButton)}.");
            Console.WriteLine("PASS: application settings focus returns after button/right-click/Esc; repeated search works; stale callbacks preserve editing and hiding.");
            // Native read-only preflight: never activate a real profile during automated checks.
            var installed = new WindowsInputMethods().GetProfiles();
            if (installed.Count == 0 || installed.Any(p => string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name)))
                throw new InvalidOperationException("Installed Windows input profiles could not be enumerated.");
            Console.WriteLine($"INPUT PREFLIGHT: {installed.Count} installed profiles read; no input method switched.");
        }
        finally { source.Dispose(); window.Quit(); }
    }

    private static void CheckKeyboardNavigation(string output)
    {
        var categories = new[] { new Category("work", "办公", "#73A6BB"), new Category("network", "通讯", "#79BDAD") };
        var items = Enumerable.Range(0, 72).Select(i => new LauncherItem($"word{i:00}", $"Word {i:00}", "work", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")))
            .Append(new("wechat", "微信", "network", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))).ToArray();
        var launcher = new DesktopCountingLauncher(); var input = new DesktopInputFixture();
        var model = new MainViewModel(new(categories, items), new(), new HoneycombLayoutEngine(), launcher, true,
            [new("wechat", NetworkRule: new(NetworkConditionKind.ProxyOff))], inputMethods: input);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false, inputMethods: input);
        using var source = new HwndSource(new HwndSourceParameters("keyboard-navigation-fixture") { Width = 0, Height = 0 });
        var surface = window.SnapshotSurface;
        void Key(Key key)
        {
            surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
        void ReleaseEnter() => surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Enter) { RoutedEvent = Keyboard.PreviewKeyUpEvent });
        try
        {
            model.Open(); Capture(surface, 640, 480, Path.Combine(output, "keyboard-before.png"));
            Key(System.Windows.Input.Key.W);
            Capture(surface, 640, 480, Path.Combine(output, "keyboard-search-first.png"));
            if (model.KeyboardTileId != "word00") throw new InvalidOperationException("Initial query did not select its first result.");
            var firstButton = Descendants<HexTileButton>(surface).Single(b => b.IsKeyboardSelected);
            Key(System.Windows.Input.Key.W);
            if (model.KeyboardTileId != "word01" || firstButton.IsKeyboardSelected || !Descendants<HexTileButton>(surface).Contains(firstButton))
                throw new InvalidOperationException("Repeated query rebuilt the scene or did not advance selection.");
            window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.Shift, false);
            if (model.KeyboardTileId != "word00") throw new InvalidOperationException("Shift query did not move backward.");
            if (!window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.None, true) || model.KeyboardTileId != "word00" ||
                window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.Control, false))
                throw new InvalidOperationException("Held letters or modified system keys changed the selection.");
            Key(System.Windows.Input.Key.Left);
            if (model.KeyboardTileId != "word00") throw new InvalidOperationException("Horizontal navigation wrapped beyond its visual row.");
            window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.Shift, false);
            Key(System.Windows.Input.Key.W);
            Capture(surface, 640, 480, Path.Combine(output, "keyboard-search-rapid-wrap.png"));
            var scroller = Descendants<ScrollViewer>(surface).Single(s => s.Name == "SceneScroller");
            if (model.KeyboardTileId != "word00" || scroller.VerticalOffset > 1)
                throw new InvalidOperationException("Rapid selection wrap applied an obsolete pending scroll.");
            window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.Shift, false);
            Capture(surface, 640, 480, Path.Combine(output, "keyboard-search-last.png"));
            var selected = Descendants<HexTileButton>(surface).Single(b => b.IsKeyboardSelected);
            var hexagon = (System.Windows.Shapes.Path)selected.Template.FindName("Hexagon", selected);
            if (model.KeyboardTileId != "wechat" || scroller.VerticalOffset <= 0 || hexagon.StrokeThickness != 3 ||
                hexagon.Stroke is not SolidColorBrush { Color.R: 146, Color.G: 240, Color.B: 220 })
                throw new InvalidOperationException("Keyboard selection lacks its visible outline or did not scroll into view.");
            if (!Descendants<TextBlock>(surface).Any(t => t.Name == "KeyboardSelectionText" && t.Text.Contains("微信")))
                throw new InvalidOperationException("Keyboard users cannot read the selected application's name.");
            Key(System.Windows.Input.Key.Up);
            if (model.KeyboardTile?.Item?.CategoryId != "work") throw new InvalidOperationException("Up did not cross to the previous category.");
            Key(System.Windows.Input.Key.Down);
            if (model.KeyboardTileId != "wechat") throw new InvalidOperationException("Down did not cross the category heading.");
            var selectedId = model.KeyboardTileId;
            CompleteDispatcherTask(model.OpenApplicationSettingsAsync(model.KeyboardTile!), "keyboard selection editor");
            model.OpenApplicationDetailSettings(ApplicationDetailSection.Input);
            var path = Descendants<TextBox>(surface).Single(t => t.Name == "InputExecutableBox");
            var editingKey = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Down) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            path.RaiseEvent(editingKey);
            if (editingKey.Handled || model.KeyboardTileId != selectedId) throw new InvalidOperationException("Scene arrows intercepted an editor key.");
            Key(System.Windows.Input.Key.Escape);
            CompleteDispatcherTask(window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task, "keyboard editor return");
            if (model.KeyboardTileId != selectedId || !model.HasKeyboardSelection || model.Session.Stage != LauncherStage.Search)
                throw new InvalidOperationException("Editor closing lost the selected search result.");
            Key(System.Windows.Input.Key.Enter);
            if (!model.IsLaunchPromptOpen || launcher.Count != 0) throw new InvalidOperationException("Keyboard Enter bypassed the network guard.");
            var heldEnter = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            surface.RaiseEvent(heldEnter);
            if (!heldEnter.Handled || launcher.Count != 0 || !model.IsLaunchPromptOpen) throw new InvalidOperationException("Held scene Enter leaked into the launch prompt.");
            ReleaseEnter(); Key(System.Windows.Input.Key.Escape);
            Key(System.Windows.Input.Key.W); Key(System.Windows.Input.Key.Enter); ReleaseEnter();
            if (launcher.Count != 1 || model.Session.Stage != LauncherStage.Hidden) throw new InvalidOperationException("Keyboard Enter did not launch exactly once through the existing launcher.");
            model.Open(); Key(System.Windows.Input.Key.Up); Key(System.Windows.Input.Key.Enter); ReleaseEnter();
            if (model.Session.Stage != LauncherStage.Category || model.KeyboardTile is null || model.KeyboardTile.IsCategory)
                throw new InvalidOperationException("Keyboard overview navigation did not expand and select an application.");
            Key(System.Windows.Input.Key.Back); Key(System.Windows.Input.Key.Escape);
            if (model.Session.Stage != LauncherStage.Hidden || launcher.Count != 1) throw new InvalidOperationException("Keyboard back/hide changed the launch count.");
            Console.WriteLine("PASS: keyboard query/cycle/Shift/arrows, category crossing, outline, scrolling, editor return, guarded Enter and held-key protection; no physical keys injected.");
        }
        finally { window.Quit(); }
    }

    private static void CheckApplicationLaunch(string output)
    {
        var runtime = new DesktopRuntimeFixture(); var launcher = new DesktopCountingLauncher();
        var model = new MainViewModel(new([new("g", "办公", "#73A6BB")], [new("word", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]),
            new(), new HoneycombLayoutEngine(), launcher, true, runtime: runtime);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        try
        {
            model.Open(); model.SearchInitial('w');
            CompleteDispatcherTask(model.RefreshRuntimeStateAsync(), "visible-window state");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "runtime-presence-scene.png"));
            var tile = Descendants<HexTileButton>(window.SnapshotSurface).Single(b => ((SceneTile)b.Tag).Id == "word");
            if (tile.ToolTip is not string hint || !hint.Contains("2 个可切回窗口") || !System.Windows.Automation.AutomationProperties.GetHelpText(tile).Contains("窗口"))
                throw new InvalidOperationException("Running windows are not explained in tile tooltip/accessibility metadata.");
            var mark = (System.Windows.Shapes.Path)tile.Template.FindName("EdgeRails", tile);
            if (tile.RuntimeKind != 1 ||
                ((SolidColorBrush)mark.Stroke).Color != Color.FromRgb(93, 242, 218))
                throw new InvalidOperationException("Visible-window marker is missing or indistinguishable.");
            CompleteDispatcherTask(model.OpenApplicationSettingsAsync(model.KeyboardTile!), "launch options editor");
            Click(window.SnapshotSurface, "OpenLaunchSettingsButton");
            runtime.Windows = 0;
            Click(window.SnapshotSurface, "RefreshApplicationRuntimeButton");
            var runtimeText = Descendants<TextBlock>(window.SnapshotSurface).Single(b => b.Name == "ApplicationRuntimeStatusText");
            if (!runtimeText.Text.Contains("后台") || !runtimeText.Text.Contains("fixture.exe") || !model.IsApplicationSettingsOpen || model.Session.Stage != LauncherStage.Search)
                throw new InvalidOperationException("Runtime refresh lacks background state/program identity or changes the editor context.");
            if (tile.ToolTip is not string backgroundHint || !backgroundHint.Contains("后台") || tile.RuntimeKind != 2 ||
                ((SolidColorBrush)mark.Stroke).Color != Color.FromRgb(255, 178, 84))
                throw new InvalidOperationException("Background-only state is not distinct from an activatable window.");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "runtime-presence-settings.png"));
            runtime.Windows = 2; Click(window.SnapshotSurface, "RefreshApplicationRuntimeButton");
            model.OverrideLaunchArguments = true; model.LaunchArguments = "--profile work";
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "launch-options-compact.png"));
            Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "SaveLaunchOptionsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!model.LaunchOptionsStatus.Contains("已保存")) throw new InvalidOperationException("Launch options save button did not persist its settings.");
            model.CloseApplicationSettings();
            CompleteDispatcherTask(model.ActivateKeyboardSelectionAsync(), "window choices");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "window-picker.png"));
            var list = Descendants<ListBox>(window.SnapshotSurface).Single(b => b.Name == "WindowChoicesList");
            if (list.Items.Count != 2) throw new InvalidOperationException("Running window choices are missing.");
            list.SelectedIndex = 1;
            Descendants<Button>(window.SnapshotSurface).Single(b => b.Content is string text && text == "切回窗口  Enter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (runtime.Activated != "2" || launcher.Count != 0 || model.Session.Stage != LauncherStage.Hidden) throw new InvalidOperationException("Window picker did not switch through its actual action.");
            model.Open();
            if (!model.Status.Contains("直接切回")) throw new InvalidOperationException("The last activation route is not visible on reopening.");
            Console.WriteLine("PASS: running/background markers, tooltip/accessibility state, editor refresh/program identity, launch options, window picker and last action; fixture activation only.");
        }
        finally { window.Quit(); }
    }

    private sealed class DesktopRuntimeFixture : IApplicationRuntime
    {
        public string? Activated;
        public int Windows = 2;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Task.FromResult(new PreparedApplication(item, "fixture.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>(
            Enumerable.Range(1, Windows).Select(i => new ApplicationWindow(i.ToString(), "Word · 文档 " + i, path, 1)).ToArray());
        public bool TryActivate(ApplicationWindow window) { Activated = window.Token; return true; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "word" });
        public Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(new Dictionary<string, ApplicationRuntimePresence> { ["word"] = new("fixture.exe", Windows, true) });
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static void CheckLayoutHistory(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new DesktopCountingLauncher(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        try
        {
            model.Open(); Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "layout-history-before.png"));
            var quickUndo = Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "QuickUndoButton");
            if (quickUndo.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Quick undo appears before a saved operation.");
            model.ToggleEditing(); var tile = model.Tiles[0]; var center = tile.Placement.Center;
            var destination = new LayoutPoint(center.X + 20, center.Y + 8);
            if (model.PreviewMove(tile, destination)?.Center != destination)
                throw new InvalidOperationException("The history fixture must move inward to an unclamped legal destination.");
            CompleteDispatcherTask(model.MoveTileAsync(tile, destination), "history move");
            model.ToggleEditing();
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "quick-undo-overview.png"));
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "quick-undo-compact.png"));
            if (quickUndo.Visibility != Visibility.Visible || !quickUndo.IsEnabled || model.IsSettingsOpen || model.IsEditing)
                throw new InvalidOperationException("Quick undo is unavailable after completing layout editing.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "quick-undo.png"));
            quickUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PumpDispatcher();
            if (model.Tiles.First(t => t.Id == tile.Id).Placement.Center != center || quickUndo.Visibility != Visibility.Visible || quickUndo.IsEnabled || model.IsSettingsOpen)
                throw new InvalidOperationException("Quick undo does not restore the layout or keep an exhausted button visible.");
            if (!ReferenceEquals(FocusManager.GetFocusedElement(window), window.SnapshotSurface))
                throw new InvalidOperationException("Quick undo did not return logical focus to the scene.");
            model.Hide(); model.Open();
            Capture(window.SnapshotSurface, 640, 480, Path.Combine(output, "quick-undo-reopened.png"));
            if (quickUndo.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Quick undo reappeared after hiding without a new operation.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "quick-undo-reopened-normal.png"));
            model.ToggleEditing(); tile = model.Tiles.First(t => t.Id == tile.Id);
            center = tile.Placement.Center;
            destination = new(center.X + 20, center.Y + 8);
            if (model.PreviewMove(tile, destination)?.Center != destination)
                throw new InvalidOperationException("The reopened history fixture must use an unclamped legal destination.");
            CompleteDispatcherTask(model.MoveTileAsync(tile, destination), "history move after reopening");
            model.OpenSettings();
            ((RadioButton)window.FindName("AppearanceTab")).IsChecked = true;
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "layout-history-settings.png"));
            var undo = Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "UndoLayoutButton");
            if (!undo.IsEnabled) throw new InvalidOperationException("History undo action is unavailable.");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (model.Tiles.First(t => t.Id == tile.Id).Placement.Center != center || !model.IsSettingsOpen) throw new InvalidOperationException("Undo button lost layout or settings context.");
            Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "RedoLayoutButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "ResetLayoutButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (model.Tiles.First(t => t.Id == tile.Id).Placement.Center != center || !model.CanUndoLayout) throw new InvalidOperationException("Reset cannot be undone.");
            model.CloseSettings(); CompleteDispatcherTask(model.RemoveTileAsync(model.Tiles[0]), "hide before restoration");
            model.OpenSettings();
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.SaveLayoutAsync = _ => saved.Task;
            var previousContext = SynchronizationContext.Current;
            Task<bool> restoring;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
                restoring = model.RestoreEntryAsync(model.HiddenEntries[0]);
            }
            finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "layout-history-saving.png"));
            if (undo.IsEnabled) throw new InvalidOperationException("Undo button remains enabled during restoration save.");
            saved.SetResult(); CompleteDispatcherTask(restoring, "asynchronous restoration");
            PumpDispatcher();
            if (!restoring.GetAwaiter().GetResult() || model.HiddenEntries.Count != 0) throw new InvalidOperationException("Asynchronous restoration did not complete on the UI dispatcher.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "layout-history-restored.png"));
            if (!undo.IsEnabled) throw new InvalidOperationException($"Undo button was not reenabled after restoration save: model={model.CanUndoLayout}, saving={model.IsSavingLayout}, status={model.Status}.");
            model.CloseSettings(); model.ToggleEditing(); model.Expand("create");
            var applicationTile = model.Tiles.First(t => t.Item is not null);
            CompleteDispatcherTask(model.OpenApplicationSettingsAsync(applicationTile), "application editor after layout change");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "quick-undo-editor.png"));
            if (quickUndo.IsEnabled) throw new InvalidOperationException("Quick undo remains enabled behind the application editor.");
            model.CloseApplicationSettings(); PumpDispatcher();
            if (!quickUndo.IsEnabled) throw new InvalidOperationException("Quick undo did not reenable after closing the application editor.");
            model.Back();
            if (!window.SearchByKey(System.Windows.Input.Key.W, ModifierKeys.None, false)) throw new InvalidOperationException("Search did not resume after closing the application editor.");
            quickUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PumpDispatcher();
            if (model.Session.Stage != LauncherStage.Search || model.Session.SearchInitial != 'W' || !ReferenceEquals(FocusManager.GetFocusedElement(window), window.SnapshotSurface))
                throw new InvalidOperationException("Quick undo lost the search or its keyboard focus.");
            Console.WriteLine("PASS: quick undo appears beside settings after saved changes, works outside editing, keeps exhausted state, clears on hide, restores scene focus and suspends for editors; settings history retained; no desktop input injected.");
        }
        finally { window.Quit(); }
    }

    private static void CheckBackupSettings(string output)
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new DesktopCountingLauncher(), true) { BackupService = new DesktopBackupFixture() };
        CatalogSnapshot? published = null; model.CatalogDataChanged += catalog => published = catalog;
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        try
        {
            model.Open(); model.OpenSettings();
            ((RadioButton)window.FindName("LibraryTab")).IsChecked = true;
            CompleteDispatcherTask(model.InspectBackupAsync("fixture.zip"), "backup preview");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "backup-settings-before.png"));
            Descendants<Border>(window.SnapshotSurface).Single(b => b.Name == "BackupCard").BringIntoView();
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "backup-settings-preview.png"));
            var button = Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "ImportBackupButton");
            if (!button.IsEnabled || !model.HasBackupPreview) throw new InvalidOperationException("Backup preview does not offer its explicit import action.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (model.HasBackupPreview || !model.IsSettingsOpen || published is null || !published.Items.Any(i => i.Id == "backup-item"))
                throw new InvalidOperationException("Backup import did not synchronize data or preserve settings.");
            Console.WriteLine("PASS: backup preview and explicit import UI; file dialogs, storage and launch use fixtures.");
        }
        finally { window.Quit(); }
    }

    private sealed class DesktopBackupFixture : ILauncherBackup
    {
        private readonly LauncherBackupSnapshot _snapshot = new(new([new("custom:backup", "迁移分类", "#73A6BB")], [new("backup-item", "迁移应用", "custom:backup", "manual", new(LaunchTargetKind.Executable, "fixture.exe"))]), []);
        public Task<IReadOnlyList<string>> ExportAsync(string path, LauncherBackupSnapshot snapshot, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<BackupPreview> InspectAsync(string path, CancellationToken token) => Task.FromResult(new BackupPreview(path, "digest", new(1, _snapshot.Catalog, _snapshot.Customizations, [], [])));
        public Task<BackupImportResult> ImportAsync(BackupPreview preview, LauncherBackupSnapshot current, CancellationToken token) => Task.FromResult(BackupCatalogMerge.Merge(current, _snapshot));
    }

    private static void CheckAutoStartAndBrandIcon(string output)
    {
        var fixture = new DesktopAutoStartFixture();
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new DesktopCountingLauncher(), true)
        { AutoStartController = fixture, BuildStatus = "锁定恢复 v2 · Debug · fixture-build", DiagnosticsPath = "fixture-data/logs" };
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false);
        try
        {
            model.Open(); model.OpenSettings();
            ((RadioButton)window.FindName("GeneralTab")).IsChecked = true;
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "startup-settings-before.png"));
            Descendants<Border>(window.SnapshotSurface).Single(t => t.Name == "AutoStartCard").BringIntoView();
            PumpDispatcher(); window.SnapshotSurface.UpdateLayout();
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "startup-settings-before.png"));
            var box = Descendants<CheckBox>(window.SnapshotSurface).Single(b => b.Name == "AutoStartBox");
            var button = Descendants<Button>(window.SnapshotSurface).Single(b => b.Name == "ApplyAutoStartButton");
            if (!box.IsEnabled || !button.IsEnabled || fixture.State.Enabled) throw new InvalidOperationException("Startup setting initial state is incorrect.");
            box.IsChecked = true; if (fixture.State.Enabled) throw new InvalidOperationException("Startup checkbox wrote before the explicit apply action.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!fixture.State.Enabled || !model.IsSettingsOpen) throw new InvalidOperationException("Startup apply button did not save or preserve settings.");
            Capture(window.SnapshotSurface, 960, 600, Path.Combine(output, "startup-settings.png"));
            Descendants<Expander>(window.SnapshotSurface).Single(t => t.Name == "DiagnosticsDetails").IsExpanded = true;
            PumpDispatcher(); window.SnapshotSurface.UpdateLayout();
            var buildStatus = Descendants<TextBlock>(window.SnapshotSurface).Single(t => t.Name == "BuildStatusText");
            var diagnosticsPath = Descendants<TextBox>(window.SnapshotSurface).Single(t => t.Name == "DiagnosticsPathBox");
            if (buildStatus.Text != model.BuildStatus || diagnosticsPath.Text != model.DiagnosticsPath || !diagnosticsPath.IsReadOnly)
                throw new InvalidOperationException("Build identity or copyable diagnostic directory binding is missing.");
            var settingsScroller = Descendants<ScrollViewer>(window.SnapshotSurface).Single(s => s.Name == "SettingsScroller");
            CaptureDiagnosticsSettings(960, 600, "lock-diagnostics-settings.png");
            CaptureDiagnosticsSettings(640, 480, "lock-diagnostics-settings-compact.png");

            void CaptureDiagnosticsSettings(int width, int height, string name)
            {
                var surface = window.SnapshotSurface;
                surface.Width = width; surface.Height = height;
                surface.Measure(new Size(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout();
                settingsScroller.ScrollToEnd(); PumpDispatcher();
                Capture(surface, width, height, Path.Combine(output, name));
            }
            using var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/NebulaLauncher.App;component/Assets/nebula.ico")).Stream;
            var decoder = new IconBitmapDecoder(resource, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            if (!decoder.Frames.Select(f => f.PixelWidth).SequenceEqual(new[] { 16, 24, 32, 48, 64, 128, 256 }) || decoder.Frames.Any(f => f.PixelWidth != f.PixelHeight) || window.Icon is null)
                throw new InvalidOperationException("Application icon frames or window branding are missing.");
            var icon = decoder.Frames.Single(f => f.PixelWidth == 32);
            byte[] pixels = new byte[32 * 32 * 4]; new FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 128, 0);
            if (pixels[3] != 0 || pixels[(16 * 32 + 16) * 4 + 3] == 0) throw new InvalidOperationException("Icon transparency or center was lost.");
            Capture(new Image { Source = Descendants<Image>(window.SnapshotSurface).Single(i => i.Name == "BrandIcon").Source }, 256, 256, Path.Combine(output, "application-icon.png"));
            var configuration = typeof(NebulaLauncher.App.App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyConfigurationAttribute), false).Cast<System.Reflection.AssemblyConfigurationAttribute>().Single().Configuration;
            var executable = Path.GetFullPath(Path.Combine("src/NebulaLauncher.App/bin", configuration, "net10.0-windows/NebulaLauncher.App.exe"));
            using var extracted = System.Drawing.Icon.ExtractAssociatedIcon(executable) ?? throw new InvalidOperationException("Executable application icon not embedded.");
            using var bitmap = extracted.ToBitmap(); var nativeCenter = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            var resourceCenter = (16 * 32 + 16) * 4;
            if (nativeCenter.R != pixels[resourceCenter + 2] || nativeCenter.G != pixels[resourceCenter + 1] || nativeCenter.B != pixels[resourceCenter])
                throw new InvalidOperationException("Executable icon pixels do not match the packaged branding.");
            Console.WriteLine("PASS: startup option and explicit apply UI use fixtures; multi-size icon resources, transparent corners and executable icon verified. No user startup entry changed.");
        }
        finally { window.Quit(); }
    }

    private sealed class DesktopAutoStartFixture : IAutoStartController
    {
        public AutoStartState State = new(false, false, true, "已关闭。启用后在登录时进入托盘，通过快捷键呼出。");
        public AutoStartState Read() => State;
        public Task<AutoStartState> SetEnabledAsync(bool enabled, AutoStartState expected, CancellationToken token) => Task.FromResult(State = new(enabled, enabled, true, enabled ? "已启用：登录后在托盘后台运行。" : "已关闭。"));
    }

    private sealed class DesktopInputFixture : IInputMethodController
    {
        public int Begun, Ended;
        public IReadOnlyList<InputMethodProfile> GetProfiles() => [new("fixture-english", "英语 · US"), new("fixture-pinyin", "中文 · 微软拼音")];
        public IDisposable BeginLauncherEnglish() { Begun++; return new Scope(this); }
        public bool Apply(ForegroundApplication foreground, string profileId, out string? error) { error = null; throw new InvalidOperationException("Native switching is forbidden in these checks."); }
        private sealed class Scope(DesktopInputFixture owner) : IDisposable { public void Dispose() => owner.Ended++; }
    }
    private sealed class DesktopNetworkFixture : INetworkEnvironment
    {
        private string _selected = "节点 A";
        public int Reads { get; private set; } public int Switches { get; private set; }
        public Func<CancellationToken, Task<NetworkEnvironmentState>>? ReadOverride { get; set; }
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
        { Reads++; return ReadOverride?.Invoke(cancellationToken) ?? Task.FromResult(new NetworkEnvironmentState(true, false, "rule", [new("工作", "Selector", _selected, ["节点 A", "节点 B"])], Version: "fixture")); }
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default)
        { Switches++; _selected = selection; return Task.CompletedTask; }
    }

    private static void CheckNetworkScreenLockIntegration()
    {
        // Exercise the composition used by App with pure guards; never lock actual desktop input.
        var catalog = DemoCatalog.Create(); var item = catalog.Items[0];
        var environment = new DesktopNetworkFixture(); var launcher = new DesktopCountingLauncher();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), launcher, true,
            [new(item.Id, NetworkRule: new(NetworkConditionKind.ProxyOff, AllowBypass: true))], environment);
        var input = new LockInputFixture(); var presentation = new LockPresentationFixture(); var hotkey = new FakeFlipHotkey();
        using var feature = new ScreenLockFeature(hotkey, new ScreenLockService(input, presentation, new ShortcutUnlockVerifier()));
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false) { ScreenLocked = () => feature.IsLocked };
        feature.Locking += model.Hide;
        model.Open(); model.Expand(item.CategoryId);
        var waiting = new TaskCompletionSource<NetworkEnvironmentState>();
        environment.ReadOverride = _ => waiting.Task; // Simulate a controller that ignores cancellation.
        var activation = model.ActivateAsync(model.Tiles.Single(t => t.Id == item.Id));
        if (!model.IsCheckingNetwork) throw new InvalidOperationException("Network lock fixture did not begin a pending check.");
        hotkey.Press();
        if (!feature.IsLocked || model.IsLaunchPromptOpen || model.Session.Stage != LauncherStage.Hidden)
            throw new InvalidOperationException("Locking did not cancel the pending network launch.");
        window.OpenOverlay(); window.ToggleOverlay();
        waiting.SetResult(new(false, false, "rule", []));
        CompleteDispatcherTask(activation, "cancelled network launch");
        if (launcher.Count != 0 || window.IsVisible || !feature.IsLocked)
            throw new InvalidOperationException("Late network result opened an application or launcher while locked.");
        CompleteDispatcherTask(feature.ToggleAsync(), "network lock fixture unlock");
        if (model.Session.Stage != LauncherStage.Hidden || model.IsLaunchPromptOpen)
            throw new InvalidOperationException("Unlock restored a cancelled network launch.");

        // A displayed mismatch/bypass prompt must also be cancelled by locking.
        environment.ReadOverride = null; model.Open(); model.Expand(item.CategoryId);
        CompleteDispatcherTask(model.ActivateAsync(model.Tiles.Single(t => t.Id == item.Id)), "network mismatch prompt");
        if (!model.CanBypassNetwork) throw new InvalidOperationException("Network mismatch fixture did not show the explicit bypass.");
        hotkey.Press(); model.BypassNetworkOnce(); CompleteDispatcherTask(model.RecheckNetworkAsync(), "cancelled recheck");
        if (model.IsLaunchPromptOpen || launcher.Count != 0) throw new InvalidOperationException("Lock retained a usable launch prompt.");
        CompleteDispatcherTask(feature.ToggleAsync(), "network mismatch fixture unlock");
        window.Quit();
    }

    private static void CompleteDispatcherTask(Task task, string operation)
    {
        if (!task.IsCompleted)
        {
            // Await continuations on the WPF dispatcher instead of blocking its thread.
            var frame = new DispatcherFrame(); var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { if (task.IsCompleted || elapsed.Elapsed > TimeSpan.FromSeconds(5)) frame.Continue = false; };
            try { timer.Start(); Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
        }
        if (!task.IsCompleted) throw new InvalidOperationException($"Timed out waiting for {operation}.");
        task.GetAwaiter().GetResult();
    }

    private static RenderTargetBitmap Capture(FrameworkElement surface, int width, int height, string path)
    {
        surface.Width = width;
        surface.Height = height;
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return bitmap;
    }

    private static void CheckHotkeyLifecycle()
    {
        // Hidden message windows only: no key injection, foreground changes, or cursor movement.
        using var source1 = new HwndSource(new HwndSourceParameters("Nebula native test 1") { Width = 0, Height = 0, WindowStyle = 0 });
        using var source2 = new HwndSource(new HwndSourceParameters("Nebula native test 2") { Width = 0, Height = 0, WindowStyle = 0 });
        using var first = new WindowsGlobalHotkey();
        using var second = new WindowsGlobalHotkey();
        var gesture = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x7A);
        if (!first.TryRegister(source1.Handle, gesture, out var error)) throw new InvalidOperationException(error);
        if (second.TryRegister(source2.Handle, gesture, out _)) throw new InvalidOperationException("Hotkey conflict was not detected.");
        first.Dispose();
        if (!second.TryRegister(source2.Handle, gesture, out error)) throw new InvalidOperationException($"Hotkey was not released: {error}");
        source2.Dispose();
        second.Dispose(); // Closing the WPF window before disposing services must also be safe.
        using var sameWindow = new HwndSource(new HwndSourceParameters("Nebula two hotkeys") { Width = 0, Height = 0, WindowStyle = 0 });
        using var firstKey = new WindowsGlobalHotkey();
        using var secondKey = new WindowsGlobalHotkey();
        using var probe = new WindowsGlobalHotkey();
        var otherGesture = gesture with { VirtualKey = 0x79 };
        if (!firstKey.TryRegister(sameWindow.Handle, gesture, out error) || !secondKey.TryRegister(sameWindow.Handle, otherGesture, out error))
            throw new InvalidOperationException(error);
        firstKey.Dispose();
        if (probe.TryRegister(source1.Handle, otherGesture, out _))
            throw new InvalidOperationException("Releasing one hotkey also released the independent second registration.");
        secondKey.Dispose();
        if (!probe.TryRegister(source1.Handle, otherGesture, out error)) throw new InvalidOperationException(error);
    }

    private static void CheckDisplayPreflight()
    {
        var controller = new WindowsDisplayOrientationController();
        try
        {
            var before = controller.GetAtPointer();
            var accepted = controller.CanApply(before, (before.QuarterTurns + 2) % 4, out var error);
            if (controller.Read(before.DeviceName) != before) throw new Exception("CDS_TEST changed the desktop orientation.");
            Console.WriteLine(accepted ? "PASS: native display read and 180-degree driver preflight; desktop unchanged."
                : $"DISPLAY LIMITATION: {error} Desktop unchanged; actual rotation not tested.");
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine($"DISPLAY LIMITATION: {exception.Message} Native rotation unavailable in this environment.");
        }
    }

    private static void CheckScreenFlipFeature()
    {
        var hotkey = new FakeFlipHotkey();
        var driver = new FakeFlipDisplay();
        using (var feature = new ScreenFlipFeature(hotkey, new ScreenFlipService(driver)))
        {
            if (hotkey.Gesture != HotkeyGesture.ScreenFlip) throw new InvalidOperationException("Screen flip gesture is incorrect.");
            hotkey.Press();
            if (driver.State.QuarterTurns != 2) throw new InvalidOperationException("Feature did not handle its independent hotkey.");
            hotkey.Press();
            if (driver.State.QuarterTurns != 0) throw new InvalidOperationException("Feature did not restore after its second hotkey.");
            feature.CanExecute = () => false;
            if (feature.Toggle().Success || driver.State.QuarterTurns != 0) throw new InvalidOperationException("Lock guard did not block screen rotation.");
            feature.CanExecute = null;
            feature.Toggle();
            feature.CanExecute = () => false;
            if (!feature.RestoreForExit() || feature.HasPendingRestore || driver.State.QuarterTurns != 0)
                throw new InvalidOperationException("Exit restoration was blocked by the suspended user-action guard.");
            feature.CanExecute = null; feature.Toggle(); driver.FailRestoration = true;
            if (feature.RestoreForExit() || !feature.HasPendingRestore)
                throw new InvalidOperationException("Failed exit restoration falsely confirmed completion or lost recovery state.");
            driver.FailRestoration = false;
        }
        if (!hotkey.Disposed || driver.State.QuarterTurns != 0) throw new InvalidOperationException("Feature cleanup did not restore and release hotkey.");
        var conflicting = new FakeFlipHotkey { Conflict = true };
        using var fallback = new ScreenFlipFeature(conflicting, new ScreenFlipService(driver));
        if (fallback.HotkeyError is null || !fallback.Toggle().Success || !fallback.Restore().Success)
            throw new InvalidOperationException("Hotkey conflict blocked the direct tray operation.");
    }

    private static void CheckScreenLockFeature(string output, ImageBrush wallpaper)
    {
        // No native input guard or visible overlay windows are created by desktop verification.
        foreach (var (width, height) in new[] { (1920, 1080), (640, 480), (900, 1200), (2560, 1080), (320, 240) })
        {
            var barrier = new LockBarrierBorder(false);
            var idle = Capture(barrier, width, height, Path.Combine(output, $"lock-idle-{width}x{height}.png"));
            var idlePixels = new byte[width * height * 4]; idle.CopyPixels(idlePixels, width * 4, 0);
            var badgeVisible = false;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var alpha = idlePixels[(y * width + x) * 4 + 3];
                if (alpha != 0 && (x < 11 || x > 129 || y < 7 || y > 29))
                    throw new InvalidOperationException("Idle lock shows decoration outside the upper-left badge.");
                if (alpha > 77) throw new InvalidOperationException("Screen Lock badge exceeds 30% visibility.");
                var pixel = (y * width + x) * 4;
                if (alpha != 0 && (idlePixels[pixel + 2] <= idlePixels[pixel + 1] || idlePixels[pixel + 2] <= idlePixels[pixel]))
                    throw new InvalidOperationException("Screen Lock badge is not red.");
                badgeVisible |= alpha != 0;
            }
            if (!badgeVisible || barrier.HasWarningTimer || barrier.IsAnimating) throw new InvalidOperationException("Idle lock is invisible or still animating.");
            var idlePreview = new Grid { Background = wallpaper }; idlePreview.Children.Add(new LockBarrierBorder(false));
            Capture(idlePreview, width, height, Path.Combine(output, $"lock-idle-preview-{width}x{height}.png"));
            barrier.NotifyActivity();
            var bitmap = Capture(barrier, width, height, Path.Combine(output, $"barrier-edge-{width}x{height}.png"));
            var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
            var depth = (int)Math.Ceiling(LockBarrierBorder.EdgeDepth(new(width, height)));
            var visibleEdges = new int[4];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var alpha = pixels[(y * width + x) * 4 + 3];
                if (x > depth && x < width - depth && y > depth && y < height - depth && alpha != 0)
                    throw new InvalidOperationException("Lock barrier changes the center of the desktop.");
                if (alpha < 60) continue;
                if (y < depth) visibleEdges[0]++;
                if (x >= width - depth) visibleEdges[1]++;
                if (y >= height - depth) visibleEdges[2]++;
                if (x < depth) visibleEdges[3]++;
            }
            if (visibleEdges.Any(count => count < 100)) throw new InvalidOperationException("A lock barrier edge is not recognizable.");
            var warning = new LockBarrierBorder(false); warning.NotifyActivity();
            var preview = new Grid { Background = wallpaper }; preview.Children.Add(warning);
            Capture(preview, width, height, Path.Combine(output, $"barrier-lock-preview-{width}x{height}.png"));
            var mask = Capture(new Border { Background = LockBarrierBorder.CreateEdgeMask(new(width, height)) },
                width, height, Path.Combine(output, $"lock-edge-fade-{width}x{height}.png"));
            var maskPixels = new byte[width * height * 4]; mask.CopyPixels(maskPixels, width * 4, 0);
            byte Alpha(int x, int y) => maskPixels[(y * width + x) * 4 + 3];
            var previous = 256;
            foreach (var distance in new[] { 2, depth / 4, depth / 2, depth * 3 / 4, depth - 2 })
            {
                var alpha = Alpha(width / 2, distance);
                if (alpha >= previous) throw new InvalidOperationException("Edge transparency does not decrease inward.");
                previous = alpha;
                foreach (var (x, y) in new[] { (distance, height / 2), (width - distance - 1, height / 2), (width / 2, height - distance - 1),
                    (distance, distance), (width - distance - 1, distance), (width - distance - 1, height - distance - 1), (distance, height - distance - 1) })
                    if (Math.Abs(Alpha(x, y) - alpha) > 10) throw new InvalidOperationException("Corner/side fade has overlapping or discontinuous opacity.");
            }
            if (Alpha(width / 2, depth - 2) > 8 || Alpha(width / 2, depth + 1) != 0)
                throw new InvalidOperationException("Warning is cut off before becoming transparent.");
            barrier.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            warning.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        }
        var lightPreview = new Grid { Background = new SolidColorBrush(Color.FromRgb(237, 241, 245)) };
        lightPreview.Children.Add(new TextBlock { Text = "桌面内容保持可见", Foreground = Brushes.DimGray,
            FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var lightWarning = new LockBarrierBorder(false); lightWarning.NotifyActivity(); lightPreview.Children.Add(lightWarning);
        Capture(lightPreview, 1280, 800, Path.Combine(output, "barrier-lock-preview-light.png"));
        lightWarning.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        var animated = new LockBarrierBorder();
        animated.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        if (animated.IsAnimating || animated.HasWarningTimer) throw new InvalidOperationException("Idle lock started a warning.");
        animated.NotifyActivity();
        if (SystemParameters.ClientAreaAnimation && !animated.IsAnimating) throw new InvalidOperationException("Barrier animation did not start.");
        animated.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        animated.NotifyActivity();
        if (animated.IsAnimating || animated.HasWarningTimer || animated.IsWarningVisible) throw new InvalidOperationException("Warning survived unloading or a stale notification.");
        var still = new LockBarrierBorder(false); still.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        still.NotifyActivity();
        if (still.IsAnimating || !still.IsWarningVisible) throw new InvalidOperationException("Static mode lost input feedback.");
        var expiry = System.Diagnostics.Stopwatch.StartNew();
        while (still.HasWarningTimer && expiry.Elapsed < LockBarrierBorder.WarningDuration + TimeSpan.FromSeconds(1))
        { PumpDispatcher(); Thread.Sleep(15); }
        if (still.IsWarningVisible || still.HasWarningTimer) throw new InvalidOperationException("Warning did not return to the idle badge.");
        var input = new LockInputFixture(); var presentation = new LockPresentationFixture(); var hotkey = new FakeFlipHotkey();
        using (var feature = new ScreenLockFeature(hotkey, new ScreenLockService(input, presentation, new ShortcutUnlockVerifier())))
        {
            var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoApplicationLaunch(), true);
            var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), false) { ScreenLocked = () => feature.IsLocked };
            model.Open(); feature.Locking += model.Hide;
            if (hotkey.Gesture != HotkeyGesture.ScreenLock || HotkeyGesture.ScreenLock.ToString() != "Ctrl + Shift + L")
                throw new InvalidOperationException("Screen lock uses the wrong gesture.");
            hotkey.Press();
            if (!feature.IsLocked || !input.Active || !presentation.Visible) throw new InvalidOperationException("Hotkey did not lock fixtures.");
            if (presentation.Warnings != 0) throw new InvalidOperationException("Lock starts with an input warning.");
            input.ReportMouse(0x0200); PumpDispatcher();
            if (presentation.Warnings != 0) throw new InvalidOperationException("Pointer motion triggered a lock warning.");
            input.ReportMouse(0x0201); PumpDispatcher();
            if (presentation.Warnings != 1) throw new InvalidOperationException("Input activity did not reach the warning presentation.");
            input.ReportMouse(0x0200); PumpDispatcher();
            if (presentation.Warnings != 1) throw new InvalidOperationException("Pointer motion extended a lock warning.");
            window.OpenOverlay(); window.ToggleOverlay();
            if (window.IsVisible || model.Session.Stage != LauncherStage.Hidden)
                throw new InvalidOperationException("Launcher opened while the screen was locked.");
            input.RequestUnlock(); PumpDispatcher();
            if (feature.IsLocked || input.Active || presentation.Visible) throw new InvalidOperationException("Input shortcut did not unlock.");
            hotkey.Press(); input.ReportActivity();
            feature.ToggleAsync().GetAwaiter().GetResult(); hotkey.Press(); PumpDispatcher();
            if (presentation.Warnings != 1 || !feature.IsLocked) throw new InvalidOperationException("Old activity warned a newer lock.");
            feature.ToggleAsync().GetAwaiter().GetResult();
            hotkey.Press(); input.RequestUnlock();
            feature.ToggleAsync().GetAwaiter().GetResult(); hotkey.Press(); // Begin another lock before queued old unlock runs.
            PumpDispatcher();
            if (!feature.IsLocked) throw new InvalidOperationException("Stale shortcut unlocked a newer session.");
            input.Fail(); PumpDispatcher();
            if (feature.IsLocked || input.Active || presentation.Visible) throw new InvalidOperationException("Input failure did not release.");
            hotkey.Press();
            feature.ReleaseForExit();
            if (feature.IsLocked || input.Active || presentation.Visible)
                throw new InvalidOperationException("Maintenance preparation did not end fixture input protection.");
            hotkey.Press();
            if (!feature.IsLocked || !input.Active)
                throw new InvalidOperationException("Failed maintenance cannot return to a reusable lock module.");
            window.Quit();
        }
        if (input.Active || presentation.Visible || !hotkey.Disposed) throw new InvalidOperationException("Lock disposal leaked protection.");
        var conflict = new FakeFlipHotkey { Conflict = true }; var blockedInput = new LockInputFixture();
        using var unavailable = new ScreenLockFeature(conflict, new ScreenLockService(blockedInput, new LockPresentationFixture(), new ShortcutUnlockVerifier()));
        if (unavailable.ToggleAsync().GetAwaiter().GetResult().Success || blockedInput.Active)
            throw new InvalidOperationException("A conflicting unlock shortcut must prevent locking.");

        var session = new DesktopSessionFixture(); var sessionInput = new LockInputFixture(); var sessionPresentation = new LockPresentationFixture();
        using var sessionFeature = new ScreenLockFeature(new FakeFlipHotkey(), new ScreenLockService(sessionInput, sessionPresentation, new ShortcutUnlockVerifier()), session);
        var sessionModel = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new DesktopCountingLauncher(), true);
        var sessionWindow = new NebulaLauncher.App.MainWindow(sessionModel, new NoPointerMovement(), false) { ScreenLocked = () => sessionFeature.IsBlocking };
        try
        {
            sessionFeature.Locking += sessionModel.Hide;
            sessionModel.Open(); CompleteDispatcherTask(sessionFeature.ToggleAsync(), "lock before system takeover");
            Task.Run(() => session.Emit(new(false, 1, "fixture Windows lock", true))).GetAwaiter().GetResult();
            if (sessionInput.Active) throw new InvalidOperationException("System takeover waited for WPF before releasing input.");
            PumpDispatcher();
            if (sessionFeature.IsLocked || !sessionFeature.IsBlocking || sessionPresentation.Visible)
                throw new InvalidOperationException("System lock did not remove the old overlay and temporary lock.");
            sessionWindow.OpenOverlay(); sessionWindow.ToggleOverlay();
            if (sessionWindow.IsVisible || sessionModel.Session.Stage != LauncherStage.Hidden)
                throw new InvalidOperationException("Launcher reopened while Windows owned the locked session.");
            session.Emit(new(true, 2, "fixture Windows return")); PumpDispatcher();
            if (sessionFeature.IsBlocking || sessionFeature.IsLocked || sessionInput.Active || sessionPresentation.Visible || sessionWindow.IsVisible)
                throw new InvalidOperationException("Windows return automatically restored input interception or the launcher.");
            CompleteDispatcherTask(sessionFeature.ToggleAsync(), "new explicit temporary lock after return");
            if (!sessionFeature.IsLocked || !sessionInput.Active) throw new InvalidOperationException("Explicit locking is unavailable after system return.");
            Console.WriteLine("PASS: fixture system lock releases input before WPF, removes overlays, blocks reopening and never relocks on return; no real system lock invoked.");
        }
        finally { sessionWindow.Quit(); }

        // Read-only listener preflight: register/unregister our hidden notification HWND only.
        // Never request LockWorkStation, switch desktops, install input hooks or inject keys.
        var nativeSession = new WindowsSystemSessionMonitor();
        try
        {
            CompleteDispatcherTask(Task.Run(async () =>
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (nativeSession.State.Version == 0 && elapsed.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(20);
            }), "system-session listener preflight");
            if (nativeSession.State.Version == 0) throw new InvalidOperationException("Native session listener did not report its initialization state.");
            Console.WriteLine($"SESSION PREFLIGHT: {nativeSession.State.Message} No system lock or desktop input change requested.");
        }
        finally { nativeSession.Dispose(); }
        if (!nativeSession.State.Message.Contains("监测已停止")) throw new InvalidOperationException("Native session listener did not finish hidden-window cleanup.");
    }

    private sealed class DesktopSessionFixture : ISystemSessionMonitor
    {
        public SystemSessionState State { get; private set; } = new(true, 0, "fixture interactive session");
        public event Action<SystemSessionState>? Changed;
        public void Emit(SystemSessionState state) { State = state; Changed?.Invoke(state); }
        public void Dispose() { }
    }

    private static void PumpDispatcher() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private sealed class LockInputFixture : IScreenInputGuard
    {
        private readonly ScreenLockInputFilter _filter = new();
        public bool Active { get; private set; }
        public event Action? UnlockRequested;
        public event Action? ActivityDetected;
        public event Action<string>? Faulted;
        public void Engage() => Active = true;
        public void Release() => Active = false;
        public void Dispose() => Release();
        public void RequestUnlock() => UnlockRequested?.Invoke();
        public void ReportActivity() => ActivityDetected?.Invoke();
        public void ReportMouse(uint message) { if (_filter.Mouse(message).ReportActivity) ReportActivity(); }
        public void Fail() => Faulted?.Invoke("fixture guard failure");
    }
    private sealed class LockPresentationFixture : IScreenLockPresentation
    {
        public bool Visible { get; private set; }
        public int Warnings { get; private set; }
        public event Action<string>? Faulted { add { } remove { } }
        public void Show() => Visible = true;
        public void NotifyActivity() => Warnings++;
        public void Hide() => Visible = false;
        public void Dispose() => Hide();
    }

    private sealed class FakeFlipHotkey : IGlobalHotkey
    {
        public HotkeyGesture? Gesture { get; private set; }
        public bool Disposed { get; private set; }
        public bool Conflict { get; init; }
        public event EventHandler? Pressed;
        public bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error)
        { Gesture = gesture; error = Conflict ? "fixture conflict" : null; return !Conflict; }
        public void Press() => Pressed?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeFlipDisplay : IDisplayOrientationController
    {
        public DisplayOrientation State { get; private set; } = new("fixture", "fixture-id", 0);
        public bool FailRestoration { get; set; }
        public DisplayOrientation GetAtPointer() => State;
        public DisplayOrientation Read(string deviceName) => State;
        public void Apply(DisplayOrientation expected, uint quarterTurns)
        {
            if (FailRestoration && quarterTurns == 0) throw new IOException("fixture driver refused restoration");
            State = expected with { QuarterTurns = quarterTurns };
        }
    }

    private sealed class NoPointerMovement : IPointerController
    {
        public bool MoveTo(int physicalX, int physicalY) => throw new InvalidOperationException("Checks must not move the user's cursor.");
    }
}
