using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class CategoryExpansionMotionChecks
{
    internal static void Run()
    {
        CheckRebuildContinuity();
        CheckReducedMotion();
        Console.WriteLine("PASS: slower category expansion retains visible motion at 200 ms and survives initial/mid-motion viewport rebuilds with the original deadline, continuous opacity/position/radius, retired-control cleanup, panel/hide cancellation and reduced-motion endpoints; no real windows or input used.");
    }

    private static MainViewModel Model() => new(new([new("motion", "分类", "#73A6BB")],
        Enumerable.Range(0, 3).Select(index => new LauncherItem("app-" + index, "应用" + index, "motion", "fixture",
            new(LaunchTargetKind.Executable, "fixture-" + index + ".exe"))).ToArray()),
        new(), new HoneycombLayoutEngine(), new NoLaunch(), true);

    private static void CheckRebuildContinuity()
    {
        var model = Model();
        var window = new MainWindow(model, new NoPointerMovement(), animationsEnabled: true);
        try
        {
            model.Open();
            model.OpenSettings(); model.CloseSettings();
            var wallpaper = ((System.Windows.Controls.Grid)window.FindName("RootSurface")).Background;
            model.Expand("motion");
            var initial = Button(window, "app-0");
            if (!SystemParameters.ClientAreaAnimation)
            {
                Require(initial.Opacity == 1 && initial.IsHitTestVisible && Motions(window).Count == 0,
                    "Disabled system animation retained an expansion or blocked applications.");
                return;
            }
            var deadline = Deadline(window);
            Require(initial.Opacity < 0.2 && !initial.IsHitTestVisible && Motions(window).Count > 0,
                "Expansion did not start from a faded, noninteractive state.");
            var originalMotion = (SceneElementMotion)Motions(window)[initial]!;
            model.SetViewport(new Viewport(1250, 760));
            var rebuilt = Button(window, "app-0");
            Require(!ReferenceEquals(initial, rebuilt) && rebuilt.Opacity < 0.2 && !rebuilt.IsHitTestVisible &&
                Deadline(window) == deadline && Motions(window).Count > 0 && !originalMotion.HasAnimationClocks,
                "An initial viewport rebuild discarded the expansion, revealed its endpoint or restarted its duration.");

            var motion = (SceneElementMotion)Motions(window)[rebuilt]!;
            var clocks = (IEnumerable<AnimationClock>)Field(motion, "_clocks")!;
            foreach (var clock in clocks)
            {
                clock.Controller!.Pause();
                clock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(200), TimeSeekOrigin.BeginTime);
            }
            var before = Snapshot(rebuilt);
            Require(before.Opacity > 0.8 && before.Opacity < 0.98,
                "Default expansion already reached its visual endpoint at 200 ms instead of retaining the slower motion.");
            model.SetViewport(new Viewport(1280, 780));
            var continued = Button(window, "app-0");
            var after = Snapshot(continued);
            Require(Math.Abs(before.X - after.X) < 0.00001 && Math.Abs(before.Y - after.Y) < 0.00001 &&
                Math.Abs(before.Radius - after.Radius) < 0.00001 && Math.Abs(before.Opacity - after.Opacity) < 0.00001 &&
                Deadline(window) == deadline && !motion.HasAnimationClocks && !continued.IsHitTestVisible,
                "A mid-motion rebuild reset or jumped the displayed expansion frame, or extended its deadline.");
            rebuilt.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Require(Motions(window).Count > 0 && continued.Opacity > 0.2 &&
                ReferenceEquals(((System.Windows.Controls.Grid)window.FindName("RootSurface")).Background, wallpaper),
                "Retiring old controls cancelled the new expansion or category entry restarted the wallpaper.");

            PumpUntil(() => Motions(window).Count == 0);
            Require(continued.Opacity == 1 && continued.IsHitTestVisible && Field(window, "_categoryExpansion") is null &&
                !continued.HasAnimatedProperties, "Completed expansion retained clocks, blocking or its transient plan.");

            model.Back(); model.Expand("motion");
            model.OpenSettings();
            Require(Motions(window).Count == 0 && Field(window, "_categoryExpansion") is null,
                "Opening settings retained expansion state.");
            model.SetViewport(new Viewport(1300, 800));
            Require(Motions(window).Count == 0, "A viewport update restarted expansion behind settings.");
            model.CloseSettings(); model.Back(); model.Expand("motion");
            model.Hide();
            Require(Motions(window).Count == 0 && Field(window, "_categoryExpansion") is null && !window.IsVisible,
                "Hiding retained an expansion or opened a real window.");
        }
        finally { window.Quit(); }
    }

    private static void CheckReducedMotion()
    {
        var model = Model();
        var window = new MainWindow(model, new NoPointerMovement(), animationsEnabled: false);
        try
        {
            model.Open(); model.Expand("motion"); model.SetViewport(new Viewport(1250, 760));
            var button = Button(window, "app-0");
            Require(Motions(window).Count == 0 && button.Opacity == 1 && button.IsHitTestVisible &&
                Field(window, "_categoryExpansion") is null, "Reduced motion did not immediately display the complete category.");
        }
        finally { window.Quit(); }
    }

    private static (double X, double Y, double Radius, double Opacity) Snapshot(HexTileButton button)
    {
        var tile = (SceneTile)button.Tag;
        var transform = button.RenderTransform as TransformGroup;
        var scale = transform?.Children.OfType<ScaleTransform>().FirstOrDefault()?.ScaleX ?? 1;
        var translation = transform?.Children.OfType<TranslateTransform>().FirstOrDefault();
        return (tile.Placement.Center.X + (translation?.X ?? 0), tile.Placement.Center.Y + (translation?.Y ?? 0),
            tile.Placement.Radius * scale, button.Opacity);
    }

    private static long Deadline(MainWindow window) => (long)Field(window, "_sceneTransitionUntil")!;
    private static IDictionary Motions(MainWindow window) => (IDictionary)Field(window, "_tileTransitions")!;
    private static HexTileButton Button(MainWindow window, string id) =>
        (HexTileButton)((IDictionary)Field(window, "_buttons")!)[id]!;
    private static object? Field(object target, string name) => target.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void PumpUntil(Func<bool> completed)
    {
        var frame = new DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        EventHandler tick = (_, _) => { if (completed() || watch.ElapsedMilliseconds >= 1500) frame.Continue = false; };
        timer.Tick += tick;
        try { timer.Start(); Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); timer.Tick -= tick; }
        Require(completed(), "Category expansion did not complete within its bound.");
    }
    private sealed class NoPointerMovement : IPointerController
    {
        public bool MoveTo(int x, int y) => throw new InvalidOperationException("Do not move desktop input during expansion checks.");
    }
    private sealed class NoLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Do not launch applications during expansion checks.");
    }
}
