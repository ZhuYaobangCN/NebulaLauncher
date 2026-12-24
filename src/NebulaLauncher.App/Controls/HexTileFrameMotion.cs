using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NebulaLauncher.App.Controls;

// Only the existing decorative fragments move; the icon, layout and hit geometry stay fixed.
internal sealed class HexTileFrameMotion
{
    private const double RestingScale = 0.975;
    private const double ExpandedScale = 1.02;
    private long _generation;
    private bool _animating;
    private bool _expanded;
    private double _targetScale = RestingScale;

    public ScaleTransform Transform { get; } = new(RestingScale, RestingScale);
    public bool IsAnimating => _animating && Transform.HasAnimatedProperties;
    public bool IsExpanded => _expanded;

    public HexTileFrameMotion(double diameter)
    {
        if (!double.IsFinite(diameter) || diameter <= 0)
            throw new ArgumentOutOfRangeException(nameof(diameter));
    }

    // The owner supplies effective load/visibility/enabled state, including off-screen fixtures.
    public void SetState(bool hovered, bool allowAnimation, bool loaded)
    {
        if (!loaded)
        {
            Reset();
            return;
        }

        _expanded = hovered;
        var target = hovered ? ExpandedScale : RestingScale;
        if (!allowAnimation || !SystemParameters.ClientAreaAnimation)
        {
            SetImmediate(target);
            return;
        }

        // A repeated owner notification must not restart either the outward or return transition.
        if (_targetScale == target && (IsAnimating ||
            (Math.Abs(Transform.ScaleX - target) < 0.000001 &&
             Math.Abs(Transform.ScaleY - target) < 0.000001)))
            return;

        var currentX = Transform.ScaleX;
        var currentY = Transform.ScaleY;
        SetImmediate(target);
        var generation = _generation;
        _animating = true;
        var duration = TimeSpan.FromMilliseconds(hovered ? 180 : 140);
        var horizontal = Transition(currentX, target, duration);
        var vertical = Transition(currentY, target, duration);
        vertical.Completed += (_, _) =>
        {
            if (generation == _generation && _animating)
                SetImmediate(_targetScale);
        };
        vertical.CurrentTimeInvalidated += (_, _) =>
        {
            // Recheck only while a clock runs, without a global subscription or an idle timer.
            if (generation == _generation && _animating && !SystemParameters.ClientAreaAnimation)
                SetImmediate(_targetScale);
        };
        Transform.BeginAnimation(ScaleTransform.ScaleXProperty, horizontal, HandoffBehavior.SnapshotAndReplace);
        Transform.BeginAnimation(ScaleTransform.ScaleYProperty, vertical, HandoffBehavior.SnapshotAndReplace);
    }

    public void Reset()
    {
        _expanded = false;
        SetImmediate(RestingScale);
    }

    private void SetImmediate(double target)
    {
        // Invalidate completion callbacks before removing either clock.
        _generation++;
        _animating = false;
        _targetScale = target;
        Transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        Transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Transform.ScaleX = target;
        Transform.ScaleY = target;
    }

    private static DoubleAnimation Transition(double current, double target, TimeSpan duration) => new(current, target, duration)
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.HoldEnd
    };
}
