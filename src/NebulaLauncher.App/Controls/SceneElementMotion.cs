using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NebulaLauncher.App.Controls;

// Finite scene transitions leave the owner's base opacity, binding and hit geometry intact.
internal sealed class SceneElementMotion : IDisposable
{
    private readonly FrameworkElement _element;
    private readonly List<AnimationClock> _clocks = [];
    private ScaleTransform? _scale;
    private TranslateTransform? _translation;
    private TransformGroup? _transform;
    private Transform? _originalTransform;
    private Point _originalOrigin;
    private bool _restoreHitTest;
    private bool _hitTestWasVisible;
    private bool _disposed;
    private long _generation;
    private Action? _completed;

    internal bool IsAnimating { get; private set; }
    internal bool IsPrepared { get; private set; }
    internal bool HasAnimationClocks => _clocks.Count > 0 || _element.HasAnimatedProperties ||
        _scale?.HasAnimatedProperties == true || _translation?.HasAnimatedProperties == true;

    internal SceneElementMotion(FrameworkElement element)
    {
        _element = element;
        _element.Unloaded += ElementUnloaded;
        _element.IsEnabledChanged += ElementEnabledChanged;
    }

    // A zero-duration held clock is applied and sought synchronously: even the first
    // render before the next dispatcher tick sees this value, while the base binding survives.
    internal void Prepare(double opacity, bool blockHitTesting = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(opacity) || opacity is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(opacity));
        Cancel();
        IsPrepared = true;
        SetHitTesting(blockHitTesting);
        ApplyClock(_element, UIElement.OpacityProperty, new DoubleAnimation(opacity, opacity, new Duration(TimeSpan.Zero))
        { FillBehavior = FillBehavior.HoldEnd });
    }

    internal void Start(double fromOpacity, double toOpacity, int milliseconds, bool allowAnimation,
        double fromScale = 1, Vector offset = default, bool blockHitTesting = false, Action? completed = null,
        int delayMilliseconds = 0, bool animateOpacity = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(fromOpacity) || !double.IsFinite(toOpacity) || fromOpacity is < 0 or > 1 ||
            toOpacity is < 0 or > 1 || !double.IsFinite(fromScale) || fromScale <= 0 ||
            !double.IsFinite(offset.X) || !double.IsFinite(offset.Y) || milliseconds < 0 || delayMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(fromOpacity));

        Cancel();
        if (!allowAnimation || !SystemParameters.ClientAreaAnimation || milliseconds == 0)
        {
            completed?.Invoke();
            return;
        }

        _completed = completed;
        IsAnimating = true;
        var generation = _generation;
        SetHitTesting(blockHitTesting);
        DoubleAnimation? completionAnimation = null;
        if (Math.Abs(fromScale - 1) > 0.000001 || offset.LengthSquared > 0.000001)
        {
            _originalTransform = _element.RenderTransform;
            _originalOrigin = _element.RenderTransformOrigin;
            _scale = new ScaleTransform(fromScale, fromScale);
            _translation = new TranslateTransform(offset.X, offset.Y);
            _transform = new TransformGroup();
            _transform.Children.Add(_scale);
            _transform.Children.Add(_translation);
            _element.RenderTransformOrigin = new Point(0.5, 0.5);
            _element.RenderTransform = _transform;
            ApplyClock(_scale, ScaleTransform.ScaleXProperty, Transition(fromScale, 1, milliseconds, delayMilliseconds));
            completionAnimation = Transition(fromScale, 1, milliseconds, delayMilliseconds);
            if (!animateOpacity) AttachCompletion(completionAnimation, generation);
            ApplyClock(_scale, ScaleTransform.ScaleYProperty, completionAnimation);
            ApplyClock(_translation, TranslateTransform.XProperty, Transition(offset.X, 0, milliseconds, delayMilliseconds));
            ApplyClock(_translation, TranslateTransform.YProperty, Transition(offset.Y, 0, milliseconds, delayMilliseconds));
        }

        if (animateOpacity)
        {
            var fade = Transition(fromOpacity, toOpacity, milliseconds, delayMilliseconds);
            AttachCompletion(fade, generation);
            ApplyClock(_element, UIElement.OpacityProperty, fade);
        }
        else if (completionAnimation is null) Complete(generation);
    }

    internal void Cancel()
    {
        _generation++;
        IsAnimating = false;
        IsPrepared = false;
        _completed = null;
        foreach (var clock in _clocks) clock.Controller?.Remove();
        _clocks.Clear();
        _element.BeginAnimation(UIElement.OpacityProperty, null);
        _scale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _translation?.BeginAnimation(TranslateTransform.XProperty, null);
        _translation?.BeginAnimation(TranslateTransform.YProperty, null);
        if (_transform is not null && ReferenceEquals(_element.RenderTransform, _transform))
        {
            _element.RenderTransform = _originalTransform!;
            _element.RenderTransformOrigin = _originalOrigin;
        }
        _scale = null;
        _translation = null;
        _transform = null;
        _originalTransform = null;
        if (_restoreHitTest)
        {
            _element.IsHitTestVisible = _hitTestWasVisible;
            _restoreHitTest = false;
        }
    }

    private void Complete(long generation)
    {
        if (generation != _generation || !IsAnimating) return;
        var completed = _completed;
        // The caller's target is its existing base opacity for entrance, or a synchronous hide.
        // Removing the animation instead of assigning Opacity preserves the data binding.
        Cancel();
        completed?.Invoke();
    }

    private void ElementUnloaded(object sender, RoutedEventArgs e) => Cancel();
    private void ElementEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Cancel();
        _element.Unloaded -= ElementUnloaded;
        _element.IsEnabledChanged -= ElementEnabledChanged;
        _disposed = true;
    }

    private void SetHitTesting(bool block)
    {
        if (!block) return;
        _restoreHitTest = true;
        _hitTestWasVisible = _element.IsHitTestVisible;
        _element.IsHitTestVisible = false;
    }

    private void AttachCompletion(DoubleAnimation animation, long generation)
    {
        animation.Completed += (_, _) => Complete(generation);
        animation.CurrentTimeInvalidated += (_, _) =>
        {
            if (generation == _generation && IsAnimating && !SystemParameters.ClientAreaAnimation)
                Complete(generation);
        };
    }

    private void ApplyClock(Animatable target, DependencyProperty property, DoubleAnimation animation)
    {
        // CreateClock joins the timing tree automatically. Controller.Begin/Seek would
        // override a positive BeginTime and remove the intended tile stagger.
        var clock = (AnimationClock)animation.CreateClock(true);
        _clocks.Add(clock);
        target.ApplyAnimationClock(property, clock, HandoffBehavior.SnapshotAndReplace);
        if (animation.BeginTime == TimeSpan.Zero)
            clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
    }

    private void ApplyClock(UIElement target, DependencyProperty property, DoubleAnimation animation)
    {
        var clock = (AnimationClock)animation.CreateClock(true);
        _clocks.Add(clock);
        target.ApplyAnimationClock(property, clock, HandoffBehavior.SnapshotAndReplace);
        if (animation.BeginTime == TimeSpan.Zero)
            clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
    }

    private static DoubleAnimation Transition(double from, double to, int milliseconds, int delayMilliseconds = 0) => new(from, to,
        new Duration(TimeSpan.FromMilliseconds(milliseconds)))
    {
        BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
        EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };
}
