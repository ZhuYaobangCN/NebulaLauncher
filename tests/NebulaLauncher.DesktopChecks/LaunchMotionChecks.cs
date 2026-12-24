using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.DesktopChecks;

internal static class LaunchMotionChecks
{
    internal static void Run()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckFiniteTransitionAndOpacityBinding();
            CheckPreparedFirstFrame();
            CheckStaggerDelay();
            CheckCancellationAndDisabledMotion();
            CheckPreparedOpeningLifecycle();
            CheckSceneLifecycle();
            CheckLaunchPanelCancellation();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: transparent prepared first frame, layout-stable single-fade/staggered tile entrance, rebuild/stale-opening protection, finite category/launch-panel transitions, preserved opacity binding, immediate reduced-motion endpoints and completion/panel/hide/exit clock cleanup; no desktop input or external applications used.");
    }

    private static void CheckPreparedFirstFrame()
    {
        var source = new OpacitySource();
        var element = new Border { Width = 96, Height = 96, Background = Brushes.White };
        BindingOperations.SetBinding(element, UIElement.OpacityProperty, new Binding(nameof(OpacitySource.Opacity)) { Source = source });
        element.Measure(new Size(96, 96)); element.Arrange(new Rect(0, 0, 96, 96));
        using var motion = new SceneElementMotion(element);
        motion.Prepare(0, blockHitTesting: true);
        Require(motion.IsPrepared && element.Opacity == 0 && !element.IsHitTestVisible && IsFullyTransparent(element, 96, 96),
            "The prepared frame flashed its base opacity before the first dispatcher/render tick.");
        source.Opacity = 0.35;
        Require(element.Opacity == 0 && BindingOperations.IsDataBound(element, UIElement.OpacityProperty),
            "Preparing replaced the opacity binding or exposed its updated base value.");
        motion.Start(0, source.Opacity, 80, true);
        if (SystemParameters.ClientAreaAnimation)
            Require(element.Opacity == 0 && IsFullyTransparent(element, 96, 96),
                "Starting the entrance exposed a complete frame before its first animation tick.");
        WaitForMotion(motion);
        Require(!motion.IsPrepared && !motion.HasAnimationClocks && element.IsHitTestVisible &&
            Math.Abs(element.Opacity - 0.35) < 0.000001 && BindingOperations.IsDataBound(element, UIElement.OpacityProperty),
            "The prepared entrance did not restore the live opacity binding and pointer state.");
    }

    private static bool IsFullyTransparent(FrameworkElement element, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        for (var index = 3; index < pixels.Length; index += 4)
            if (pixels[index] != 0) return false;
        return true;
    }

    private static void CheckStaggerDelay()
    {
        var element = new Border { Width = 96, Height = 96 };
        using var motion = new SceneElementMotion(element);
        const int delay = 140;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        motion.Start(1, 1, 180, true, 0.92, new Vector(10, 0), delayMilliseconds: delay, animateOpacity: false);
        if (!SystemParameters.ClientAreaAnimation) return;
        var transform = (TransformGroup)element.RenderTransform;
        var scale = transform.Children.OfType<ScaleTransform>().Single();
        var translation = transform.Children.OfType<TranslateTransform>().Single();
        Require(scale.ScaleX == 0.92 && translation.X == 10 && element.Opacity == 1,
            "A delayed tile showed its final frame before the delay began.");
        long? firstMovement = null;
        var opacityStayedFixed = true;
        var observedIntermediateTransform = false;
        var sampler = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(5) };
        sampler.Tick += (_, _) =>
        {
            opacityStayedFixed &= element.Opacity == 1;
            if (scale.ScaleX > 0.92 || translation.X < 10) firstMovement ??= elapsed.ElapsedMilliseconds;
            observedIntermediateTransform |= scale.ScaleX > 0.92 && scale.ScaleX < 1 && translation.X < 10 && translation.X > 0;
        };
        // Observe elapsed time instead of assuming a 20 ms dispatcher pump actually
        // returns in 20 ms. WPF's last-tick alignment can differ by one display frame.
        sampler.Start();
        try { WaitForMotion(motion); }
        finally { sampler.Stop(); }
        Require(firstMovement >= delay - 25,
            $"The stagger delay was bypassed: first movement at {firstMovement?.ToString() ?? "none"} ms, expected at least {delay - 25} ms.");
        Require(observedIntermediateTransform && opacityStayedFixed,
            "A staggered tile did not animate its transform after the delay, or used a second opacity fade.");
        Require(!motion.HasAnimationClocks && element.RenderTransform.Value.IsIdentity,
            "A staggered tile retained its clocks or final transform.");
    }

    private static void CheckPreparedOpeningLifecycle()
    {
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), animationsEnabled: true);
        try
        {
            var generation = window.BeginOverlayEntrance();
            model.Open();
            window.PrepareOverlayEntranceFrame();
            var surface = window.SnapshotSurface;
            var wallpaper = ((Grid)surface).Background;
            surface.Measure(new Size(1280, 800)); surface.Arrange(new Rect(0, 0, 1280, 800)); surface.UpdateLayout();
            if (!SystemParameters.ClientAreaAnimation)
            {
                Require(!window.IsOverlayEntrancePending && !surface.HasAnimatedProperties,
                    "Reduced motion left an invisible prepared frame or deferred scene input.");
                return;
            }
            Require(window.IsOverlayEntrancePending && TransitionCount(window) == 0 && surface.Opacity == 0 &&
                IsFullyTransparent(surface, 1280, 800), "Initial layout played its tiles or revealed an unprepared frame.");
            Require(wallpaper.Opacity == 0, "The background was not independently prepared for its gentle fade.");
            model.SetViewport(new Viewport(960, 660));
            Require(surface.Opacity == 0 && TransitionCount(window) == 0 && IsFullyTransparent(surface, 1280, 800),
                "A first-show viewport rebuild unmasked the root or started an obsolete tile entrance.");
            window.StartOverlayEntrance(generation, requireVisible: false);
            var wallpaperClock = (AnimationClock)(typeof(NebulaLauncher.App.MainWindow)
                .GetField("_wallpaperClock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
            // Sample the real clock at fixed times so a busy render thread cannot turn this
            // short fade-curve assertion into a wall-clock scheduling test.
            wallpaperClock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(55), TimeSeekOrigin.BeginTime);
            Require(wallpaper.Opacity is > 0.1 and < 0.2, "Wallpaper reaches full brightness too abruptly in its first quarter.");
            wallpaperClock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(110), TimeSeekOrigin.BeginTime);
            Require(wallpaper.Opacity is > 0.49 and < 0.51, "Wallpaper fade does not pass smoothly through half brightness.");
            wallpaperClock.Controller.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
            Require(window.IsOverlayEntrancePending && surface.Opacity == 0 && TransitionCount(window) > 0,
                "The shared entrance did not begin from its prepared frame.");
            var buttons = SceneButtons(window);
            Require(buttons.Values.All(button => button.Opacity == 1 && !button.HasAnimatedProperties && !button.IsHitTestVisible),
                "Opening tiles added a second opacity fade or accepted input before settling.");
            // Sample the fade deterministically, as above for the wallpaper. A
            // background dispatcher timer can resume after this short transition.
            var rootMotion = (SceneElementMotion)typeof(NebulaLauncher.App.MainWindow)
                .GetField("_overlayEntrance", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var rootClock = ((IEnumerable<AnimationClock>)typeof(SceneElementMotion)
                .GetField("_clocks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rootMotion)!).Single();
            rootClock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(65), TimeSeekOrigin.BeginTime);
            wallpaperClock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(65), TimeSeekOrigin.BeginTime);
            // Viewport rebuilds use TickCount64 for tile progress, while opacity
            // uses WPF clocks. Keep both test time sources at the same sample.
            typeof(NebulaLauncher.App.MainWindow).GetField("_overlayEntranceStarted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, Environment.TickCount64 - 65);
            var opacity = surface.Opacity;
            Require(opacity > 0 && opacity < model.SceneOpacity, "The prepared entrance skipped its gradual root fade.");
            model.SetViewport(new Viewport(1000, 680));
            Require(ReferenceEquals(wallpaper, ((Grid)surface).Background) && wallpaper.Opacity > 0,
                "A scene rebuild replaced or reset the wallpaper fade.");
            Require(surface.Opacity >= opacity - 0.000001 && window.IsOverlayEntrancePending,
                "A playing entrance restarted its root opacity after a viewport rebuild.");
            Require(SceneButtons(window).Values.All(button => button.RenderTransform is TransformGroup group &&
                    group.Children.OfType<ScaleTransform>().Single().ScaleX > 0.92 && button.Opacity == 1),
                "Rebuilt opening tiles restarted at their smallest scale or added a second fade.");
            PumpFor(340);
            Require(!window.IsOverlayEntrancePending && TransitionCount(window) == 0 && !surface.HasAnimatedProperties &&
                Math.Abs(surface.Opacity - model.SceneOpacity) < 0.000001 && BindingOperations.IsDataBound(surface, UIElement.OpacityProperty),
                "Opening completion retained clocks, opacity overrides or a pending input gate.");
            Require(SceneButtons(window).Values.All(button => button.IsHitTestVisible && button.RenderTransform.Value.IsIdentity),
                "Opening completion changed fixed hit geometry or left a tile transformed.");
            Require(wallpaper.Opacity == 1 && !wallpaper.HasAnimatedProperties,
                "The wallpaper fade retained a clock or altered the final global transparency.");

            var newer = window.BeginOverlayEntrance(); model.Open(); window.PrepareOverlayEntranceFrame();
            window.StartOverlayEntrance(generation, requireVisible: false);
            Require(window.OverlayEntranceGeneration == newer && surface.Opacity == 0 && TransitionCount(window) == 0,
                "An obsolete opening callback unmasked or animated a fresh opening.");
            window.StartOverlayEntrance(newer, requireVisible: false);
            model.Hide();
            Require(((Grid)surface).Background.Opacity == 1 && !((Grid)surface).Background.HasAnimatedProperties,
                "Hiding retained an invisible background or its animation clock.");
            Require(!window.IsOverlayEntrancePending && TransitionCount(window) == 0 && !surface.HasAnimatedProperties,
                "Hiding left the prepared/playing opening alive.");
            window.StartOverlayEntrance(newer, requireVisible: false);
            Require(!window.IsOverlayEntrancePending && TransitionCount(window) == 0,
                "A late opening callback rearmed a hidden launcher.");
        }
        finally { window.Quit(); }
    }

    private static IReadOnlyDictionary<string, HexTileButton> SceneButtons(NebulaLauncher.App.MainWindow window) =>
        (IReadOnlyDictionary<string, HexTileButton>)(typeof(NebulaLauncher.App.MainWindow).GetField("_buttons", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(window) ?? throw new InvalidOperationException("Scene button collection missing."));

    private static void PumpFor(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        EventHandler handler = (_, _) => frame.Continue = false;
        timer.Tick += handler;
        try { timer.Start(); Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); timer.Tick -= handler; }
    }

    private static void CheckFiniteTransitionAndOpacityBinding()
    {
        var source = new OpacitySource();
        var element = new Border { Width = 96, Height = 96 };
        var originalTransform = new TranslateTransform(2, 3);
        var originalOrigin = new Point(0.2, 0.4);
        element.RenderTransform = originalTransform;
        element.RenderTransformOrigin = originalOrigin;
        BindingOperations.SetBinding(element, UIElement.OpacityProperty, new Binding(nameof(OpacitySource.Opacity)) { Source = source });
        using var motion = new SceneElementMotion(element);
        var completed = 0;
        motion.Start(0, source.Opacity, 70, true, 0.86, new Vector(18, -12), true, () => completed++);
        if (SystemParameters.ClientAreaAnimation)
            Require(motion.IsAnimating && motion.HasAnimationClocks && !element.IsHitTestVisible,
                "An animated entrance did not start or allowed emerging applications to activate.");
        WaitForMotion(motion);
        Require(completed == 1 && !motion.HasAnimationClocks && element.IsHitTestVisible &&
            ReferenceEquals(element.RenderTransform, originalTransform) && element.RenderTransformOrigin == originalOrigin &&
            Math.Abs(element.Opacity - source.Opacity) < 0.000001 && BindingOperations.IsDataBound(element, UIElement.OpacityProperty),
            "Transition completion retained clocks or changed the base geometry/opacity binding.");
        source.Opacity = 0.42;
        Pump();
        Require(Math.Abs(element.Opacity - 0.42) < 0.000001, "Global transparency stopped updating after entrance.");
        motion.Start(0, source.Opacity, 2000, true, 0.9, blockHitTesting: true);
        motion.Cancel();
        Require(!motion.IsAnimating && !motion.HasAnimationClocks && element.IsHitTestVisible &&
            ReferenceEquals(element.RenderTransform, originalTransform), "Cancellation did not restore the owner's base state.");
    }

    private static void CheckCancellationAndDisabledMotion()
    {
        var element = new Border { Width = 96, Height = 96 };
        using var motion = new SceneElementMotion(element);
        var completed = 0;
        motion.Start(0, 1, 140, false, 0.965, blockHitTesting: true, completed: () => completed++);
        Require(completed == 1 && !motion.IsAnimating && !motion.HasAnimationClocks && element.Opacity == 1 && element.IsHitTestVisible,
            "Disabled animation did not use the endpoint immediately.");
        motion.Start(0.88, 1, 2000, true, 0.965, completed: () => completed++);
        element.IsEnabled = false;
        Require(!motion.IsAnimating && !motion.HasAnimationClocks && element.Opacity == 1,
            "Disabling a scene retained activation animation clocks.");
        if (SystemParameters.ClientAreaAnimation)
            Require(completed == 1, "Cancellation invoked an obsolete completion callback.");
        element.IsEnabled = true;
        motion.Start(0, 1, 2000, true, 0.86);
        element.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Require(!motion.IsAnimating && !motion.HasAnimationClocks, "Unloading retained animation clocks.");
    }

    private static void CheckSceneLifecycle()
    {
        var model = new MainViewModel(DemoCatalog.Create(), new() { Layout = new() { AnimationMilliseconds = 2000 } },
            new HoneycombLayoutEngine(), new ShellApplicationLauncher(), true);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), animationsEnabled: true);
        try
        {
            model.Open();
            Require(TransitionCount(window) > 0 || !SystemParameters.ClientAreaAnimation,
                "Overview did not use its finite transition implementation.");
            model.OpenSettings();
            Require(TransitionCount(window) == 0, "Opening settings retained scene transition clocks.");
            model.CloseSettings();
            model.Expand("create");
            Require(TransitionCount(window) > 0 || !SystemParameters.ClientAreaAnimation,
                "Category expansion did not use finite tile transitions.");
            model.Hide();
            Require(TransitionCount(window) == 0 && !window.IsVisible,
                "Hiding retained scene clocks or deferred hiding the actual window.");
            model.Open();
        }
        finally { window.Quit(); }
        Require(TransitionCount(window) == 0, "Window exit retained animation clocks.");
    }

    private static int TransitionCount(NebulaLauncher.App.MainWindow window) =>
        ((System.Collections.IDictionary)(typeof(NebulaLauncher.App.MainWindow).GetField("_tileTransitions", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(window) ?? throw new InvalidOperationException("Scene transition collection missing."))).Count;

    private static void CheckLaunchPanelCancellation()
    {
        var runtime = new PendingRuntime();
        var model = new MainViewModel(new([new("motion", "测试分类", "#73A6BB")],
                [new("motion-app", "应用", "motion", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]),
            new(), new HoneycombLayoutEngine(), new NoLaunch(), true, runtime: runtime);
        var window = new NebulaLauncher.App.MainWindow(model, new NoPointerMovement(), animationsEnabled: true);
        try
        {
            model.Open(); model.Expand("motion");
            var pending = model.ActivateAsync(model.Tiles.Single(tile => tile.Item is not null));
            Require(model.IsActivationPanelOpen && TransitionCount(window) == 0,
                "Preparing an application did not cancel scene motion before opening its launch panel.");
            model.CancelPendingLaunch();
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!pending.IsCompleted && elapsed.ElapsedMilliseconds < 750) Pump();
            Require(pending.IsCompleted, "Cancelled launch preparation did not finish within its bound.");
            pending.GetAwaiter().GetResult();
            model.Hide();
            Pump();
            Require(!model.IsActivationPanelOpen && !window.IsVisible && TransitionCount(window) == 0 &&
                PanelTransitionCount(window) == 0,
                "A cancelled/hidden launch panel started a late transition or reopened the launcher.");
        }
        finally { window.Quit(); }
    }

    private static int PanelTransitionCount(NebulaLauncher.App.MainWindow window) =>
        ((System.Collections.IDictionary)(typeof(NebulaLauncher.App.MainWindow).GetField("_launchPanelTransitions", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(window) ?? throw new InvalidOperationException("Launch panel transition collection missing."))).Count;

    private static void WaitForMotion(SceneElementMotion motion)
    {
        if (!motion.IsAnimating) return;
        var frame = new DispatcherFrame();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        EventHandler handler = (_, _) => { if (!motion.IsAnimating || elapsed.ElapsedMilliseconds >= 750) frame.Continue = false; };
        timer.Tick += handler;
        try { timer.Start(); Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); timer.Tick -= handler; }
        Require(!motion.IsAnimating, "Scene transition did not finish within its bounded duration.");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class NoPointerMovement : NebulaLauncher.Application.Contracts.IPointerController
    {
        public bool MoveTo(int x, int y) => throw new InvalidOperationException("Launch motion checks must not move the pointer.");
    }

    private sealed class NoLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Motion checks must not launch external applications.");
    }

    private sealed class PendingRuntime : IApplicationRuntime
    {
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token)
        {
            var completion = new TaskCompletionSource<PreparedApplication>();
            token.Register(() => completion.TrySetCanceled(token));
            return completion.Task;
        }
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string executablePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Cancelled preparation must not continue to window discovery.");
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Motion checks must not activate desktop windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class OpacitySource : INotifyPropertyChanged
    {
        private double _opacity = 0.8;
        public double Opacity
        {
            get => _opacity;
            set { _opacity = value; PropertyChanged?.Invoke(this, new(nameof(Opacity))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
