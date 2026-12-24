using System.Windows;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.App.Widgets;

/// <summary>Built-in spectrum renderers share measured levels; no skin owns an animation or clock.</summary>
internal class AudioSpectrumSkinVisual : FrameworkElement
{
    private const int SilkLayerCount = 7;
    private const string ClassicBars = "classic-bars";
    private readonly double[] _levels = new double[AudioSpectrumProcessor.BandCount];
    private readonly Geometry?[] _silk = new Geometry?[SilkLayerCount];
    private static readonly Pen[] SilkPens = Enumerable.Range(0, SilkLayerCount).Select(CreateSilkPen).ToArray();
    private static readonly Pen ShadowPen = CreateShadowPen();
    private static readonly Pen IdlePen = CreateIdlePen();
    private static readonly Brush Baseline = Frozen(Color.FromArgb(50, 120, 158, 180));
    private static readonly Brush[] BarColors = Enumerable.Range(0, AudioSpectrumProcessor.BandCount)
        .Select(index => Frozen(Color.FromRgb((byte)(108 + index * 14 / 31),
            (byte)(191 - index * 51 / 31), (byte)(204 - index * 5 / 31)))).ToArray();
    private string _effectiveSkin = "silver-silk";
    private bool _dirty = true;
    private Size _geometrySize;

    public bool IsTransparentSkin => _effectiveSkin != ClassicBars;
    internal string EffectiveSkinId => _effectiveSkin;

    public void SetSkin(string? id)
    {
        var effective = string.Equals(id, ClassicBars, StringComparison.Ordinal) ? ClassicBars : "silver-silk";
        if (_effectiveSkin == effective) return;
        _effectiveSkin = effective;
        InvalidateVisual();
    }

    public void SetBars(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var changed = false;
        for (var index = 0; index < _levels.Length; index++)
        {
            var value = index < values.Count && double.IsFinite(values[index]) ? Math.Clamp(values[index], 0, 1) : 0;
            if (Math.Abs(_levels[index] - value) < 1d / 1024 && !(value == 0 && _levels[index] != 0)) continue;
            _levels[index] = value; changed = true;
        }
        if (!changed) return;
        _dirty = true; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var size = RenderSize;
        if (!Valid(size)) return;
        if (_effectiveSkin == ClassicBars) { DrawClassic(drawing, size); return; }
        if (_dirty || _geometrySize != size)
        {
            for (var layer = 0; layer < _silk.Length; layer++)
                _silk[layer] = BuildSilkGeometry(BuildSilkPoints(_levels, size, layer), size);
            _dirty = false; _geometrySize = size;
        }
        if (_levels.All(value => value <= .002)) { drawing.DrawGeometry(null, IdlePen, _silk[3]); return; }
        // A narrow neutral silhouette preserves the light thread over bright wallpaper.
        // It is a pen, not a blur/glow effect, and remains bounded to the same curve.
        drawing.DrawGeometry(null, ShadowPen, _silk[3]);
        for (var layer = 0; layer < _silk.Length; layer++) drawing.DrawGeometry(null, SilkPens[layer], _silk[layer]);
    }

    private void DrawClassic(DrawingContext drawing, Size size)
    {
        var step = size.Width / _levels.Length;
        var width = Math.Min(step, Math.Max(.5, step - Math.Min(3, step * .32)));
        for (var index = 0; index < _levels.Length; index++)
        {
            var height = Math.Min(size.Height, Math.Max(1, _levels[index] * size.Height));
            drawing.DrawRectangle(_levels[index] <= .002 ? Baseline : BarColors[index], null,
                new Rect(index * step + (step - width) / 2, size.Height - height, width, height));
        }
    }

    /// <summary>Maps real frequency-band energy to a fixed signed envelope, not a synthetic time waveform.</summary>
    internal static IReadOnlyList<Point> BuildSilkPoints(IReadOnlyList<double> values, Size size, int layer)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!Valid(size)) return Array.Empty<Point>();
        layer = Math.Clamp(layer, 0, SilkLayerCount - 1);
        var levels = new double[AudioSpectrumProcessor.BandCount];
        double sumSquares = 0, peak = 0;
        for (var index = 0; index < levels.Length; index++)
        {
            levels[index] = index < values.Count && double.IsFinite(values[index]) ? Math.Clamp(values[index], 0, 1) : 0;
            sumSquares += levels[index] * levels[index];
            peak = Math.Max(peak, levels[index]);
        }
        var energy = .55 * peak + .45 * Math.Sqrt(sumSquares / levels.Length);
        var points = new Point[levels.Length + 2];
        var center = size.Height / 2;
        var layerOffset = layer - (SilkLayerCount - 1) / 2d;
        for (var index = 0; index < points.Length; index++)
        {
            var u = index / (double)(points.Length - 1) * 2 - 1;
            var edge = Math.Pow(Math.Max(0, 1 - u * u), 1.25);
            var band = index - 1 + layerOffset * .55;
            var local = SmoothBand(levels, band);
            var contrast = SmoothBand(levels, band + 2.5) - SmoothBand(levels, band - 2.5);
            // This stationary two-sided envelope supplies composition only. Every displacement
            // is multiplied by measured band energy, so silence is exactly one still thread.
            var envelope = 1 - 6 * u * u + 5 * u * u * u * u;
            var shape = Math.Clamp(envelope * (.30 * energy + .70 * local) + contrast * .22, -1, 1);
            var displacement = edge * (shape * (.58 + layer * .095) + layerOffset * .024 * energy);
            points[index] = new(index * size.Width / (points.Length - 1),
                Math.Clamp(center - displacement * size.Height * .43, size.Height * .05, size.Height * .95));
        }
        return Array.AsReadOnly(points);
    }

    internal static Geometry BuildSilkGeometry(IReadOnlyList<Point> points, Size size)
    {
        if (points.Count < 2 || !Valid(size)) return Geometry.Empty;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], false, false);
            for (var index = 0; index < points.Count - 1; index++)
            {
                var before = points[Math.Max(0, index - 1)]; var from = points[index];
                var to = points[index + 1]; var after = points[Math.Min(points.Count - 1, index + 2)];
                var first = from + (to - before) / 6;
                var second = to - (after - from) / 6;
                first = new(Math.Clamp(first.X, from.X, to.X), Math.Clamp(first.Y, 0, size.Height));
                second = new(Math.Clamp(second.X, from.X, to.X), Math.Clamp(second.Y, 0, size.Height));
                path.BezierTo(first, second, to, true, false);
            }
        }
        geometry.Freeze(); return geometry;
    }

    private static double SmoothBand(IReadOnlyList<double> levels, double band)
    {
        double value = 0;
        for (var offset = -2; offset <= 2; offset++)
        {
            var position = Math.Clamp(band + offset, 0, levels.Count - 1);
            var lower = (int)position; var upper = Math.Min(levels.Count - 1, lower + 1); var mix = position - lower;
            value += (levels[lower] * (1 - mix) + levels[upper] * mix) * (3 - Math.Abs(offset));
        }
        return value / 9;
    }

    private static bool Valid(Size size) => double.IsFinite(size.Width) && double.IsFinite(size.Height) && size.Width > 0 && size.Height > 0;
    private static Pen CreateSilkPen(int layer)
    {
        double[] opacity = [.11, .15, .22, .90, .32, .23, .14];
        double[] widths = [.55, .6, .65, 1.1, .75, .6, .55];
        var brush = Fade(Color.FromRgb(228, 237, 244), opacity[layer]);
        var pen = new Pen(brush, widths[layer]) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze(); return pen;
    }
    private static Pen CreateShadowPen()
    { var pen = new Pen(Fade(Color.FromRgb(11, 17, 25), .34), 2.3); pen.Freeze(); return pen; }
    private static Pen CreateIdlePen()
    { var pen = new Pen(Fade(Color.FromRgb(228, 237, 244), .24), .65); pen.Freeze(); return pen; }
    private static LinearGradientBrush Fade(Color color, double opacity)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5), Opacity = opacity };
        brush.GradientStops.Add(new(Color.FromArgb(0, color.R, color.G, color.B), 0));
        brush.GradientStops.Add(new(color, .16)); brush.GradientStops.Add(new(color, .84));
        brush.GradientStops.Add(new(Color.FromArgb(0, color.R, color.G, color.B), 1));
        brush.Freeze(); return brush;
    }
    private static SolidColorBrush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
}
