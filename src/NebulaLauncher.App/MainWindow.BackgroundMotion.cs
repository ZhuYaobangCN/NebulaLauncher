using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private Brush? _enteringWallpaper;
    private AnimationClock? _wallpaperClock;
    private long _wallpaperGeneration;

    private void PrepareWallpaperEntrance()
    {
        StopWallpaperEntrance();
        if (!CanAnimateScene || RootSurface.Background is null) return;
        // Keep the image/cover geometry intact; only this opening's brush is mutable.
        _enteringWallpaper = RootSurface.Background.CloneCurrentValue();
        RootSurface.Background = _enteringWallpaper;
        ApplyWallpaperClock(new DoubleAnimation(0, 0, new Duration(TimeSpan.Zero))
        { FillBehavior = FillBehavior.HoldEnd });
    }

    private void StartWallpaperEntrance()
    {
        if (_enteringWallpaper is null) return;
        if (!CanAnimateScene) { StopWallpaperEntrance(); return; }
        var generation = _wallpaperGeneration;
        var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(220)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) => { if (generation == _wallpaperGeneration) StopWallpaperEntrance(); };
        fade.CurrentTimeInvalidated += (_, _) =>
        {
            if (generation == _wallpaperGeneration && !CanAnimateScene) StopWallpaperEntrance();
        };
        ApplyWallpaperClock(fade);
    }

    private void ApplyWallpaperClock(DoubleAnimation animation)
    {
        _wallpaperClock?.Controller?.Remove();
        _wallpaperClock = (AnimationClock)animation.CreateClock(true);
        _enteringWallpaper!.ApplyAnimationClock(Brush.OpacityProperty, _wallpaperClock, HandoffBehavior.SnapshotAndReplace);
        _wallpaperClock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
    }

    private void StopWallpaperEntrance()
    {
        _wallpaperGeneration++;
        _wallpaperClock?.Controller?.Remove();
        _wallpaperClock = null;
        _enteringWallpaper?.BeginAnimation(Brush.OpacityProperty, null);
        _enteringWallpaper = null;
    }
}
