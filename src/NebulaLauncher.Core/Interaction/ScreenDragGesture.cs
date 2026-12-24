namespace NebulaLauncher.Core.Interaction;

/// <summary>Keeps the initial pointer offset while projecting a drag in physical screen coordinates.</summary>
public sealed class ScreenDragGesture
{
    private readonly double _pointerX, _pointerY, _left, _top, _thresholdX, _thresholdY;
    private bool _started;

    public ScreenDragGesture(double screenPointerX, double screenPointerY, double windowLeft, double windowTop,
        double thresholdX, double thresholdY)
    {
        if (!double.IsFinite(screenPointerX) || !double.IsFinite(screenPointerY) ||
            !double.IsFinite(windowLeft) || !double.IsFinite(windowTop) ||
            !double.IsFinite(thresholdX) || !double.IsFinite(thresholdY) || thresholdX <= 0 || thresholdY <= 0)
            throw new ArgumentException("Invalid drag origin or thresholds.");
        _pointerX = screenPointerX; _pointerY = screenPointerY;
        _left = windowLeft; _top = windowTop; _thresholdX = thresholdX; _thresholdY = thresholdY;
    }

    public bool TryMove(double screenX, double screenY, out double left, out double top)
    {
        if (!double.IsFinite(screenX) || !double.IsFinite(screenY)) throw new ArgumentException("Invalid drag position.");
        var dx = screenX - _pointerX;
        var dy = screenY - _pointerY;
        left = _left; top = _top;
        if (!_started && Math.Abs(dx) < _thresholdX && Math.Abs(dy) < _thresholdY) return false;
        left += dx; top += dy;
        if (!double.IsFinite(left) || !double.IsFinite(top)) throw new ArgumentException("Invalid drag displacement.");
        _started = true;
        return true;
    }
}
