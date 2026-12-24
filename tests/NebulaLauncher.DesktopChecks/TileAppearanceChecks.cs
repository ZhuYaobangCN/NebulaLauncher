using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;
using ShapePath = System.Windows.Shapes.Path;

namespace NebulaLauncher.DesktopChecks;

internal static class TileAppearanceChecks
{
    public static void Run(string output)
    {
        using var worker = new ShellStaWorker();
        var provider = new WindowsApplicationIconProvider(worker, Path.Combine(output, "tile-appearance-icons"));
        var targets = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")
        };
        var icons = targets.Select(path => ReadIcon(provider.GetIconAsync(new(LaunchTargetKind.Executable, path))
            .GetAwaiter().GetResult() ?? throw new InvalidOperationException("Tile appearance fixture icon could not be read."))).ToArray();
        var colors = new[] { "#87CBB7", "#91ADEA", "#D7A8C9" };
        var names = new[] { "文件管理", "命令提示符", "PowerShell" };
        var board = new Canvas { Background = new SolidColorBrush(Color.FromRgb(7, 15, 25)) };
        AddLabel(board, "APPLICATION TILES / 六边形应用磁贴", 26, 18, 17);
        for (var column = 0; column < 4; column++)
            AddLabel(board, new[] { "默认", "悬停", "键盘选中", "按下" }[column], 172 + column * 150, 62, 12);
        for (var row = 0; row < 3; row++)
        {
            AddLabel(board, names[row], 26, 124 + row * 124, 12);
            Color normalFill = default;
            for (var column = 0; column < 4; column++)
            {
                var button = CreateTile($"tile-{row}-{column}", names[row], colors[row], 104);
                button.SetIcon(icons[row]);
                Canvas.SetLeft(button, 150 + column * 150);
                Canvas.SetTop(button, 92 + row * 124);
                board.Children.Add(button);
                Prepare(button, 104);
                switch (column)
                {
                    // Read-only input flags are changed on this unattached fixture only; no mouse or keyboard events are injected.
                    case 1:
                        SetFixtureFlag(button, typeof(UIElement), "IsMouseOverPropertyKey");
                        button.FrameMotion?.SetState(true, false, true);
                        break;
                    case 2: button.IsKeyboardSelected = true; break;
                    case 3: SetFixtureFlag(button, typeof(ButtonBase), "IsPressedPropertyKey"); break;
                }
                CheckTile(button, names[row], 104);
                var frame = Render(button, 104, 104);
                CheckTransparentCorners(frame);
                var hexagon = (ShapePath)button.Template.FindName("Hexagon", button);
                if (((SolidColorBrush)hexagon.Fill).Color.A != (column == 1 ? 102 : column == 3 ? 68 : 76))
                    throw new InvalidOperationException("Tile state fills must retain the requested stronger translucency.");
                if (column == 0) normalFill = ((SolidColorBrush)hexagon.Fill).Color;
                if (column == 1 && hexagon.StrokeThickness != 2 || column == 2 && hexagon.StrokeThickness != 3)
                    throw new InvalidOperationException("Tile appearance input-state outlines did not update.");
                if (column == 3 && hexagon.Fill is SolidColorBrush pressed && pressed.Color == normalFill)
                    throw new InvalidOperationException("Pressed tile did not provide distinct visual feedback.");
            }
        }
        Save(Render(board, 790, 490), Path.Combine(output, "application-tile-states.png"));
        var fallback = CreateTile("fallback-visual", "无图标应用", "#87CBB7", 64);
        Prepare(fallback, 64);
        CheckTile(fallback, "无图标应用", 64);
        CheckTransparentCorners(Render(fallback, 64, 64));
        Save(Render(fallback, 64, 64), Path.Combine(output, "application-tile-compact.png"));
        var repeated = CreateTile("same-size", "共享框架", "#91ADEA", 104);
        Prepare(repeated, 104);
        var original = (HexTileButton)board.Children.OfType<HexTileButton>().First();
        if (!ReferenceEquals(original.Clip, repeated.Clip) || original.Clip?.IsFrozen != true)
            throw new InvalidOperationException("Equal-size tiles should reuse frozen frame geometry.");
        CheckRuntimeFragments(output, icons[0]);
        CheckCompactRuntimeFragments(output);
        CheckGlassComposition(output, icons);
        CheckCategoryGlass();
        CheckHoverExpansion(output, icons[0]);
        Console.WriteLine("PASS: translucent tile fills, native centered icons, window/background colors on existing frame fragments, compact icon protection, wallpaper/light/dark composition, finite hover expansion and animation cleanup. No applications launched or input injected.");
    }

    private static HexTileButton CreateTile(string id, string name, string color, double diameter) =>
        new(new SceneTile(id, name, string.Empty, color, new(id, new(0, 0), diameter / 2), false, false), animationsEnabled: false);

    private static void CheckTile(HexTileButton button, string name, double diameter)
    {
        Prepare(button, diameter);
        if (button.Opacity != 1 || button.Effect is not null || button.Width != diameter || button.Height != diameter)
            throw new InvalidOperationException("Tile visuals changed whole-scene opacity or interaction bounds.");
        var hexagon = (ShapePath)button.Template.FindName("Hexagon", button);
        if (hexagon.Fill is not SolidColorBrush fill || fill.Color.A is 0 or 255 || !fill.IsFrozen)
            throw new InvalidOperationException("Application tiles must use a frozen translucent fill without dimming native icons.");
        if (Descendants<TextBlock>(button).Any() || AutomationProperties.GetName(button) != name || button.ToolTip as string != name)
            throw new InvalidOperationException("Application names must remain in tooltip/accessibility metadata only.");
        // Visual hit testing works without a presentation source; InputHitTest requires a visible window.
        var cornerHit = VisualTreeHelper.HitTest(button, new Point(0, 0));
        var centerHit = VisualTreeHelper.HitTest(button, new Point(diameter / 2, diameter / 2));
        if (cornerHit is not null || centerHit is null)
            throw new InvalidOperationException("Tile decoration altered hexagonal visual hit testing.");
        foreach (var image in Descendants<Image>(button))
        {
            var center = image.TranslatePoint(new Point(image.ActualWidth / 2, image.ActualHeight / 2), button);
            if (Math.Abs(center.X - diameter / 2) > 0.5 || Math.Abs(center.Y - diameter / 2) > 0.5)
                throw new InvalidOperationException("Native application icon was displaced by the new frame.");
        }
        foreach (var frame in new[] { "InnerFrame", "EdgeRails", "CornerBrackets", "IndexMarks" })
        {
            var path = (ShapePath)button.Template.FindName(frame, button);
            if (path.IsHitTestVisible || path.Data?.IsFrozen != true || path.Stroke?.IsFrozen != true)
                throw new InvalidOperationException("Tile decoration must use frozen geometry/brushes without handling input.");
        }
    }

    private static readonly string[] FragmentNames = ["EdgeRails", "CornerBrackets", "IndexMarks"];

    private static ShapePath[] FragmentPaths(HexTileButton tile) =>
        FragmentNames.Select(name => (ShapePath)tile.Template.FindName(name, tile)).ToArray();

    private static void CheckRuntimeFragments(string output, BitmapSource icon)
    {
        var tile = CreateTile("runtime-fragments", "运行状态", "#87CBB7", 104);
        tile.SetIcon(icon); Prepare(tile, 104);
        var fragments = FragmentPaths(tile); var originalGeometry = fragments.Select(path => path.Data).ToArray();
        var originalBrushes = fragments.Select(path => path.Stroke).ToArray();
        if (tile.RuntimeKind != 0 || Descendants<ShapePath>(tile).Count() != 5 ||
            tile.Template.FindName("FragmentFrame", tile) is not Grid frame || frame.IsHitTestVisible)
            throw new InvalidOperationException("Runtime styling must reuse the existing five paths without adding a ring or input surface.");
        var idle = Render(tile, 104, 104);
        var samples = new List<BitmapSource> { idle };
        foreach (var hasWindows in new[] { true, false })
        {
            tile.SetRuntimePresence(new(null, hasWindows ? 1 : 0, true), hasWindows ? "已有窗口" : "仅后台运行");
            CheckFragmentState(tile, hasWindows ? 1 : 2, originalGeometry);
            var running = Render(tile, 104, 104);
            CheckFragmentIconProtection(idle, running, (int)(tile.Width * new LayoutOptions().ApplicationIconScalePercent / 100));
            CheckTransparentCorners(running); samples.Add(running);
            // Hover, pressed and keyboard feedback must preserve the runtime state color.
            SetFixtureFlag(tile, typeof(UIElement), "IsMouseOverPropertyKey");
            SetFixtureFlag(tile, typeof(UIElement), "IsKeyboardFocusedPropertyKey");
            SetFixtureFlag(tile, typeof(ButtonBase), "IsPressedPropertyKey");
            tile.IsKeyboardSelected = true;
            CheckFragmentState(tile, hasWindows ? 1 : 2, originalGeometry);
            SetFixtureFlag(tile, typeof(UIElement), "IsMouseOverPropertyKey", false);
            SetFixtureFlag(tile, typeof(UIElement), "IsKeyboardFocusedPropertyKey", false);
            SetFixtureFlag(tile, typeof(ButtonBase), "IsPressedPropertyKey", false);
            tile.IsKeyboardSelected = false;
        }
        if (ChangedPixels(samples[1], samples[2], new Rect(0, 0, 104, 104)) < 40)
            throw new InvalidOperationException("Window and background state must visibly differ across the existing frame fragments.");
        tile.SetRuntimePresence(null, "未运行");
        if (tile.RuntimeKind != 0 || fragments.Where((path, index) => !ReferenceEquals(path.Stroke, originalBrushes[index])).Any() ||
            ChangedPixels(idle, Render(tile, 104, 104), new Rect(0, 0, 104, 104)) != 0)
            throw new InvalidOperationException("Clearing runtime state must restore the original category-colored fragments.");
        tile.SetRunning(true);
        if (tile.RuntimeKind == 0) throw new InvalidOperationException("Legacy running-state entry point lost its frame highlight.");
        tile.SetRunning(false);
        if (tile.RuntimeKind != 0) throw new InvalidOperationException("Stopping runtime presence did not clear its frame highlight.");
        var board = new Canvas { Background = new SolidColorBrush(Color.FromRgb(7, 15, 25)) };
        for (var index = 0; index < samples.Count; index++)
        {
            AddLabel(board, new[] { "未运行 · 分类色", "已有窗口 · 青色", "后台运行 · 橙色" }[index], 30 + 180 * index, 20, 13);
            var image = new Image { Source = samples[index], Width = 104, Height = 104 };
            Canvas.SetLeft(image, 50 + 180 * index); Canvas.SetTop(image, 58); board.Children.Add(image);
        }
        Save(Render(board, 560, 186), Path.Combine(output, "fragment-runtime-states.png"));
    }

    private static void CheckFragmentState(HexTileButton tile, int expectedKind, IReadOnlyList<Geometry> originalGeometry)
    {
        var expectedColor = expectedKind == 1 ? Color.FromRgb(93, 242, 218) : Color.FromRgb(255, 178, 84);
        if (tile.RuntimeKind != expectedKind)
            throw new InvalidOperationException("Tile runtime state did not match window/background presence.");
        var fragments = FragmentPaths(tile);
        for (var index = 0; index < fragments.Length; index++)
            if (!ReferenceEquals(fragments[index].Data, originalGeometry[index]) ||
                fragments[index].Stroke is not SolidColorBrush brush || !brush.IsFrozen ||
                brush.Color.R != expectedColor.R || brush.Color.G != expectedColor.G || brush.Color.B != expectedColor.B ||
                fragments[index].StrokeDashArray is { Count: > 0 } || fragments[index].IsHitTestVisible)
                throw new InvalidOperationException($"Runtime state must recolor the original {FragmentNames[index]} geometry without extra dashes or input.");
    }

    private static void CheckCompactRuntimeFragments(string output)
    {
        var board = new Canvas { Background = new SolidColorBrush(Color.FromRgb(7, 15, 25)) };
        for (var column = 0; column < 3; column++)
            AddLabel(board, new[] { "未运行", "已有窗口 · 青色", "后台运行 · 橙色" }[column], 170 + column * 132, 18, 12);
        var diameters = new[] { 32, 48, 64 };
        for (var row = 0; row < diameters.Length; row++)
        {
            var diameter = diameters[row]; var iconSize = diameter / 2;
            var tile = CreateTile($"compact-fragments-{diameter}", "紧凑运行碎片", "#87CBB7", diameter);
            // Opaque pixels occupy the complete native image square, exposing even outer-edge overlap.
            tile.SetIcon(CreateOpaqueIcon(iconSize)); Prepare(tile, diameter);
            var originalGeometry = FragmentPaths(tile).Select(path => path.Data).ToArray();
            var idle = Render(tile, diameter, diameter); var samples = new List<BitmapSource> { idle };
            foreach (var hasWindows in new[] { true, false })
            {
                tile.SetRuntimePresence(new(null, hasWindows ? 1 : 0, true), hasWindows ? "已有窗口" : "仅后台运行");
                CheckFragmentState(tile, hasWindows ? 1 : 2, originalGeometry);
                var running = Render(tile, diameter, diameter);
                CheckFragmentIconProtection(idle, running, iconSize);
                CheckTransparentCorners(running); samples.Add(running);
            }
            tile.SetRuntimePresence(null, "未运行");
            if (tile.RuntimeKind != 0 || ChangedPixels(idle, Render(tile, diameter, diameter), new Rect(0, 0, diameter, diameter)) != 0)
                throw new InvalidOperationException($"Compact {diameter}-DIP fragments retained their running color after clearing runtime state.");
            Save(samples[1], Path.Combine(output, $"fragment-runtime-compact-{diameter:00}.png"));
            AddLabel(board, $"{diameter} DIP / {iconSize} px icon", 22, 72 + row * 78, 12);
            for (var column = 0; column < samples.Count; column++)
            {
                var image = new Image { Source = samples[column], Width = diameter, Height = diameter };
                Canvas.SetLeft(image, 190 + column * 132 + (64 - diameter) / 2.0);
                Canvas.SetTop(image, 48 + row * 78 + (64 - diameter) / 2.0); board.Children.Add(image);
            }
        }
        Save(Render(board, 568, 284), Path.Combine(output, "fragment-runtime-compact-states.png"));
    }

    private static void CheckFragmentIconProtection(BitmapSource idle, BitmapSource running, int iconSize)
    {
        var diameter = idle.PixelWidth; var iconStart = (diameter - iconSize) / 2;
        var protectedIcon = new Rect(iconStart, iconStart, iconSize, iconSize);
        var centerChanges = ChangedPixels(idle, running, protectedIcon);
        if (centerChanges != 0)
            throw new InvalidOperationException($"{diameter}-DIP frame recoloring changed {centerChanges} pixels inside the complete native icon square.");
        foreach (var side in new[]
        {
            new Rect(0, 0, diameter, iconStart), new Rect(0, iconStart + iconSize, diameter, iconStart),
            new Rect(0, 0, iconStart, diameter), new Rect(iconStart + iconSize, 0, iconStart, diameter)
        })
            if (ChangedPixels(idle, running, side) < 4)
                throw new InvalidOperationException($"{diameter}-DIP runtime fragments must remain visible around every side of the icon.");
    }

    private static BitmapSource CreateOpaqueIcon(int size)
    {
        var pixels = new byte[size * size * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 230; pixels[offset + 1] = 186; pixels[offset + 2] = 142; pixels[offset + 3] = 255;
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        bitmap.Freeze(); return bitmap;
    }

    private static void CheckGlassComposition(string output, IReadOnlyList<BitmapSource> icons)
    {
        var wallpaper = new BitmapImage(new Uri("pack://application:,,,/NebulaLauncher.App;component/Assets/nebula-wallpaper.png"));
        wallpaper.Freeze();
        var backgrounds = new Brush[]
        {
            new ImageBrush(wallpaper) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center },
            new SolidColorBrush(Color.FromRgb(6, 12, 23)), new SolidColorBrush(Color.FromRgb(230, 235, 239))
        };
        var colors = new[] { "#87CBB7", "#91ADEA", "#D7A8C9" };
        var composition = new Canvas { Background = Brushes.Black };
        for (var column = 0; column < backgrounds.Length; column++)
        {
            var pane = new Canvas { Background = backgrounds[column], Width = 300, Height = 250 };
            AddLabel(pane, new[] { "壁纸背景", "深色背景", "浅色背景" }[column], 20, 15, 14);
            if (column == 2) pane.Children.OfType<TextBlock>().Single().Foreground = new SolidColorBrush(Color.FromRgb(34, 47, 65));
            for (var row = 0; row < icons.Count; row++)
            {
                var tile = CreateTile($"glass-{column}-{row}", "合成预览", colors[row], 104);
                tile.SetIcon(icons[row]);
                if (row == 1) tile.SetRuntimePresence(new(null, 1, true), "已有窗口");
                if (row == 2) tile.SetRuntimePresence(new(null, 0, true), "后台运行");
                Canvas.SetLeft(tile, 20 + row * 85); Canvas.SetTop(tile, 66 + row * 31); pane.Children.Add(tile);
            }
            Canvas.SetLeft(pane, 302 * column); composition.Children.Add(pane);
        }
        Save(Render(composition, 906, 250), Path.Combine(output, "application-glass-backgrounds.png"));
        // The same fill visibly blends with both extremes while the tile control remains fully opaque.
        var dark = CompositeTile(icons[0], Brushes.Black);
        var light = CompositeTile(icons[0], Brushes.White);
        var blackPixel = Pixel(dark, 52, 23); var whitePixel = Pixel(light, 52, 23);
        if (whitePixel.R - blackPixel.R < 30 || whitePixel.G - blackPixel.G < 30 || whitePixel.B - blackPixel.B < 30)
            throw new InvalidOperationException("Tile background did not reveal its backdrop after translucent styling.");
    }

    private static BitmapSource CompositeTile(BitmapSource icon, Brush background)
    {
        var tile = CreateTile("glass-extreme", "半透明", "#87CBB7", 104); tile.SetIcon(icon);
        var surface = new Grid { Background = background }; surface.Children.Add(tile);
        return Render(surface, 104, 104);
    }

    private static void CheckCategoryGlass()
    {
        var category = new HexTileButton(new SceneTile("category-glass", "分类", "12 个应用", "#87CBB7",
            new("category-glass", new(0, 0), 70), true, false), animationsEnabled: false);
        Prepare(category, 140);
        if (category.Opacity != 1 || category.FrameMotion is not null ||
            ((ShapePath)category.Template.FindName("Hexagon", category)).Fill is not SolidColorBrush fill || fill.Color.A != 88)
            throw new InvalidOperationException("Category tiles must use translucent fill while retaining static labels and full control opacity.");
        CheckTransparentCorners(Render(category, 140, 140));
    }

    private static void CheckHoverExpansion(string output, BitmapSource icon)
    {
        var tile = CreateTile("hover-fragments", "碎片外扩", "#87CBB7", 104);
        tile.SetIcon(icon); Prepare(tile, 104);
        var motion = tile.FrameMotion ?? throw new InvalidOperationException("Application tile did not contain its fragment motion controller.");
        var fragmentFrame = (Grid)tile.Template.FindName("FragmentFrame", tile);
        var inner = (ShapePath)tile.Template.FindName("InnerFrame", tile);
        var clip = tile.Clip; var nativeImage = Descendants<Image>(tile).Single();
        var expectedIconSize = tile.Width * new LayoutOptions().ApplicationIconScalePercent / 100;
        var originalIconBounds = new Rect(nativeImage.TranslatePoint(new Point(0, 0), tile), nativeImage.RenderSize);
        var originalInnerTransform = inner.RenderTransform;
        if (!ReferenceEquals(fragmentFrame.RenderTransform, motion.Transform) || fragmentFrame.IsHitTestVisible ||
            motion.IsAnimating || motion.IsExpanded || motion.Transform.HasAnimatedProperties)
            throw new InvalidOperationException("Existing fragments must start contracted without an animation clock or input surface.");
        CheckMotionScale(motion, 0.975, "idle");
        var idle = Render(tile, 104, 104);
        motion.SetState(true, false, true);
        if (!motion.IsExpanded || motion.IsAnimating || motion.Transform.HasAnimatedProperties)
            throw new InvalidOperationException("Reduced animation must apply the terminal hover expansion without clocks.");
        CheckMotionScale(motion, 1.02, "static hover");
        var expanded = Render(tile, 104, 104);
        if (ChangedPixels(idle, expanded, new Rect(0, 0, 104, 104)) < 12 ||
            ChangedPixels(idle, expanded, originalIconBounds) != 0)
            throw new InvalidOperationException("Hover must move existing perimeter fragments while leaving the native icon square untouched.");
        if (tile.Width != 104 || tile.Height != 104 || !ReferenceEquals(tile.Clip, clip) ||
            !ReferenceEquals(inner.RenderTransform, originalInnerTransform) ||
            nativeImage.ActualWidth != expectedIconSize || nativeImage.ActualHeight != expectedIconSize ||
            new Rect(nativeImage.TranslatePoint(new Point(0, 0), tile), nativeImage.RenderSize) != originalIconBounds)
            throw new InvalidOperationException("Fragment expansion altered tile bounds, the static inner frame or native icon size.");
        var center = nativeImage.TranslatePoint(new Point(nativeImage.ActualWidth / 2, nativeImage.ActualHeight / 2), tile);
        if (Math.Abs(center.X - 52) > 0.5 || Math.Abs(center.Y - 52) > 0.5)
            throw new InvalidOperationException("Fragment expansion displaced the centered application icon.");
        CheckTransparentCorners(expanded);
        Save(idle, Path.Combine(output, "fragment-hover-idle.png"));
        Save(expanded, Path.Combine(output, "fragment-hover-expanded.png"));
        var board = new Canvas { Background = new SolidColorBrush(Color.FromRgb(7, 15, 25)) };
        for (var index = 0; index < 2; index++)
        {
            AddLabel(board, new[] { "未悬停 · 碎片收拢", "悬停 · 轻微外扩" }[index], 26 + index * 190, 18, 12);
            var image = new Image { Source = index == 0 ? idle : expanded, Width = 104, Height = 104 };
            Canvas.SetLeft(image, 46 + index * 190); Canvas.SetTop(image, 48); board.Children.Add(image);
        }
        Save(Render(board, 398, 177), Path.Combine(output, "fragment-hover-expansion.png"));
        motion.SetState(false, false, true); CheckMotionSettled(motion, false, "static return");

        motion.SetState(true, true, true);
        if (SystemParameters.ClientAreaAnimation)
        {
            if (!motion.IsAnimating) throw new InvalidOperationException("Enabled hover motion did not begin its finite transition.");
            WaitForMotionCompletion(motion, true, "animated hover");
        }
        else CheckMotionSettled(motion, true, "Windows animation disabled");
        motion.SetState(false, true, true);
        if (SystemParameters.ClientAreaAnimation) WaitForMotionCompletion(motion, false, "animated return");
        else CheckMotionSettled(motion, false, "static reduced-motion return");

        motion.SetState(true, true, true); motion.SetState(true, true, false);
        CheckMotionSettled(motion, false, "hidden/unloaded owner");
        motion.SetState(true, true, true); tile.IsEnabled = false;
        CheckMotionSettled(motion, false, "disabled tile");
        tile.IsEnabled = true;
        motion.SetState(true, true, true); tile.Visibility = Visibility.Hidden;
        CheckMotionSettled(motion, false, "hidden tile");
        tile.Visibility = Visibility.Visible;
        motion.SetState(true, true, true); tile.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        CheckMotionSettled(motion, false, "unloaded tile");
        // Repeated and rapidly reversed requests finish without a forever clock or stale completion.
        motion.SetState(true, true, true); motion.SetState(false, true, true); motion.SetState(true, true, true);
        if (SystemParameters.ClientAreaAnimation) WaitForMotionCompletion(motion, true, "rapid hover reversal");
        else CheckMotionSettled(motion, true, "static hover reversal");
        motion.SetState(false, false, false); CheckMotionSettled(motion, false, "final cleanup");
    }

    private static void WaitForMotionCompletion(HexTileFrameMotion motion, bool expanded, string context)
    {
        if (motion.IsAnimating)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            EventHandler handler = (_, _) =>
            {
                if (!motion.IsAnimating || elapsed.ElapsedMilliseconds >= 750) frame.Continue = false;
            };
            timer.Tick += handler;
            try { timer.Start(); Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); timer.Tick -= handler; }
        }
        CheckMotionSettled(motion, expanded, context);
    }

    private static void CheckMotionSettled(HexTileFrameMotion motion, bool expanded, string context)
    {
        if (motion.IsAnimating || motion.Transform.HasAnimatedProperties || motion.IsExpanded != expanded)
            throw new InvalidOperationException($"Fragment transition did not finish and remove its animation clocks: {context}.");
        CheckMotionScale(motion, expanded ? 1.02 : 0.975, context);
    }

    private static void CheckMotionScale(HexTileFrameMotion motion, double expected, string context)
    {
        if (Math.Abs(motion.Transform.ScaleX - expected) > 1e-8 ||
            Math.Abs(motion.Transform.ScaleY - expected) > 1e-8)
            throw new InvalidOperationException($"Unexpected fragment scale for {context}: {motion.Transform.ScaleX}/{motion.Transform.ScaleY}, expected {expected}.");
    }

    private static int ChangedPixels(BitmapSource first, BitmapSource second, Rect area)
    {
        var a = Pixels(first); var b = Pixels(second); var count = 0;
        for (var y = Math.Max(0, (int)area.Top); y < Math.Min(first.PixelHeight, (int)Math.Ceiling(area.Bottom)); y++)
            for (var x = Math.Max(0, (int)area.Left); x < Math.Min(first.PixelWidth, (int)Math.Ceiling(area.Right)); x++)
            {
                var offset = (y * first.PixelWidth + x) * 4;
                if (Enumerable.Range(0, 4).Any(channel => a[offset + channel] != b[offset + channel])) count++;
            }
        return count;
    }

    private static byte[] Pixels(BitmapSource frame)
    {
        var result = new byte[frame.PixelWidth * frame.PixelHeight * 4]; frame.CopyPixels(result, frame.PixelWidth * 4, 0); return result;
    }

    private static Color Pixel(BitmapSource frame, int x, int y)
    {
        var pixels = Pixels(frame); var offset = (y * frame.PixelWidth + x) * 4;
        return Color.FromArgb(pixels[offset + 3], pixels[offset + 2], pixels[offset + 1], pixels[offset]);
    }

    private static void SetFixtureFlag(DependencyObject target, Type owner, string field, bool value = true)
    {
        var key = owner.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?.GetValue(null) as DependencyPropertyKey ?? throw new InvalidOperationException($"Could not obtain fixture flag {field}.");
        target.SetValue(key, value);
    }

    private static BitmapSource ReadIcon(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    private static void CheckTransparentCorners(BitmapSource frame)
    {
        var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        foreach (var (x, y) in new[] { (0, 0), (frame.PixelWidth - 1, 0), (0, frame.PixelHeight - 1), (frame.PixelWidth - 1, frame.PixelHeight - 1) })
            if (pixels[(y * frame.PixelWidth + x) * 4 + 3] != 0)
                throw new InvalidOperationException("Application tile corners must remain transparent.");
    }

    private static void AddLabel(Canvas canvas, string text, double left, double top, double fontSize)
    {
        var label = new TextBlock { Text = text, Foreground = Brushes.LightSteelBlue, FontSize = fontSize,
            FontFamily = new FontFamily("Microsoft YaHei UI") };
        Canvas.SetLeft(label, left); Canvas.SetTop(label, top); canvas.Children.Add(label);
    }

    private static void Prepare(FrameworkElement surface, double diameter)
    {
        surface.ApplyTemplate();
        surface.Measure(new Size(diameter, diameter));
        surface.Arrange(new Rect(0, 0, diameter, diameter));
        surface.UpdateLayout();
    }

    private static RenderTargetBitmap Render(FrameworkElement surface, int width, int height)
    {
        surface.Width = width; surface.Height = height;
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
