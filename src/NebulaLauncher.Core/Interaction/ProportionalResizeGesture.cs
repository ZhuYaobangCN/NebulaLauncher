namespace NebulaLauncher.Core.Interaction;

/// <summary>Projects total screen movement onto the aspect-ratio diagonal of the initial surface.</summary>
public sealed class ProportionalResizeGesture
{
    private readonly double _width, _height, _startScale, _x, _y, _dpiX, _dpiY, _minimum, _maximum;

    public ProportionalResizeGesture(double width, double height, double startScale, double x, double y,
        double dpiX, double dpiY, double minimum, double maximum)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0 ||
            !double.IsFinite(dpiX) || dpiX <= 0 || !double.IsFinite(dpiY) || dpiY <= 0 ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(startScale) ||
            !double.IsFinite(minimum) || minimum <= 0 || !double.IsFinite(maximum) || maximum < minimum)
            throw new ArgumentException("Invalid resize origin or dimensions.");
        _width = width; _height = height; _startScale = Math.Clamp(startScale, minimum, maximum);
        _x = x; _y = y; _dpiX = dpiX; _dpiY = dpiY; _minimum = minimum; _maximum = maximum;
    }

    public double ScaleAt(double screenX, double screenY)
    {
        if (!double.IsFinite(screenX) || !double.IsFinite(screenY)) throw new ArgumentException("Invalid resize position.");
        var horizontal = (screenX - _x) / _dpiX;
        var vertical = (screenY - _y) / _dpiY;
        var change = (horizontal * _width + vertical * _height) / (_width * _width + _height * _height);
        return Math.Clamp(_startScale + change, _minimum, _maximum);
    }
}
