using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Interaction;

public enum TilePressDecision { Pending, Hold, Cancelled }

// The caller owns the clock, pointer capture and scene identity; this policy never launches or moves a tile.
public sealed class TilePressGesture
{
    private readonly TimeSpan _holdDelay;
    private TimeSpan _lastElapsed;

    public TilePressGesture(LayoutPoint start, TimeSpan holdDelay)
    {
        if (!Finite(start)) throw new ArgumentOutOfRangeException(nameof(start));
        if (holdDelay <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(holdDelay));
        Start = start;
        _holdDelay = holdDelay;
    }

    public LayoutPoint Start { get; }
    public bool IsPending { get; private set; } = true;

    public TilePressDecision Advance(TimeSpan elapsed, LayoutPoint pointer, bool leftPressed,
        bool contextValid, double horizontalThreshold, double verticalThreshold)
    {
        if (!IsPending) return TilePressDecision.Cancelled;
        if (!leftPressed || !contextValid || !ValidSample(elapsed, pointer, horizontalThreshold, verticalThreshold))
        {
            Cancel();
            return TilePressDecision.Cancelled;
        }

        _lastElapsed = elapsed;
        if (elapsed < _holdDelay) return TilePressDecision.Pending;

        IsPending = false;
        return TilePressDecision.Hold;
    }

    public bool Release(TimeSpan elapsed, LayoutPoint pointer, bool contextValid, bool insideTile,
        double horizontalThreshold, double verticalThreshold)
    {
        if (!IsPending) return false;
        var click = contextValid && insideTile && elapsed < _holdDelay &&
            ValidSample(elapsed, pointer, horizontalThreshold, verticalThreshold);
        Cancel();
        return click;
    }

    public void Cancel() => IsPending = false;

    private bool ValidSample(TimeSpan elapsed, LayoutPoint pointer, double horizontalThreshold, double verticalThreshold) =>
        elapsed >= _lastElapsed && Finite(pointer) &&
        double.IsFinite(horizontalThreshold) && horizontalThreshold > 0 &&
        double.IsFinite(verticalThreshold) && verticalThreshold > 0 &&
        Math.Abs(pointer.X - Start.X) < horizontalThreshold &&
        Math.Abs(pointer.Y - Start.Y) < verticalThreshold;

    private static bool Finite(LayoutPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
}
