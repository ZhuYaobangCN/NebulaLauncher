using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NebulaLauncher.App.Controls;

/// <summary>A quiet lock badge with a transient, inward-fading input warning.</summary>
public sealed class LockBarrierBorder : FrameworkElement
{
    private static readonly Brush Red = FrozenBrush(Color.FromRgb(255, 65, 48));
    private static readonly Typeface LabelFont = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly DependencyProperty WarningStrengthProperty = DependencyProperty.Register(
        nameof(WarningStrength), typeof(double), typeof(LockBarrierBorder),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    internal static readonly TimeSpan WarningDuration = TimeSpan.FromMilliseconds(1700);
    private readonly bool _animationsEnabled;
    private readonly DispatcherTimer _warningExpiry = new(DispatcherPriority.Background) { Interval = WarningDuration };
    private DrawingGroup? _badgeDrawing, _warningDrawing;
    private double _cachedDpi;
    private bool _acceptActivity = true;

    public LockBarrierBorder() : this(true) { }
    internal LockBarrierBorder(bool animationsEnabled)
    {
        _animationsEnabled = animationsEnabled;
        IsHitTestVisible = false;
        _warningExpiry.Tick += (_, _) => ClearWarning();
        Loaded += (_, _) => _acceptActivity = true;
        Unloaded += (_, _) => { _acceptActivity = false; ClearWarning(); };
    }

    private double WarningStrength => (double)GetValue(WarningStrengthProperty);
    internal bool IsAnimating => HasAnimatedProperties;
    internal bool IsWarningVisible => WarningStrength > 0;
    internal bool HasWarningTimer => _warningExpiry.IsEnabled;
    internal static double EdgeDepth(Size size) => Math.Clamp(Math.Min(size.Width, size.Height) * 0.05, 28, 64);

    public void NotifyActivity()
    {
        if (!_acceptActivity) return;
        var from = WarningStrength;
        BeginAnimation(WarningStrengthProperty, null);
        SetCurrentValue(WarningStrengthProperty, 0.0);
        if (_animationsEnabled && SystemParameters.ClientAreaAnimation)
        {
            var warning = new DoubleAnimationUsingKeyFrames { Duration = WarningDuration, FillBehavior = FillBehavior.Stop };
            warning.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            warning.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
            warning.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000))));
            warning.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(WarningDuration))
            { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            Timeline.SetDesiredFrameRate(warning, 24);
            BeginAnimation(WarningStrengthProperty, warning);
        }
        else SetCurrentValue(WarningStrengthProperty, 1.0);
        _warningExpiry.Stop(); _warningExpiry.Start();
    }

    private void ClearWarning()
    {
        _warningExpiry.Stop();
        BeginAnimation(WarningStrengthProperty, null);
        SetCurrentValue(WarningStrengthProperty, 0.0);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        _badgeDrawing = _warningDrawing = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth < 160 || ActualHeight < 120) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_badgeDrawing is null || _cachedDpi != dpi) BuildDrawing(dpi);
        if (WarningStrength > 0)
        {
            drawing.PushOpacity(WarningStrength);
            drawing.DrawDrawing(_warningDrawing!);
            drawing.Pop();
        }
        drawing.DrawDrawing(_badgeDrawing!);
    }

    private void BuildDrawing(double dpi)
    {
        var width = ActualWidth; var height = ActualHeight;
        var depth = EdgeDepth(RenderSize);
        _warningDrawing = new DrawingGroup
        {
            ClipGeometry = new RectangleGeometry(new Rect(RenderSize)),
            OpacityMask = CreateEdgeMask(RenderSize)
        };
        using (var drawing = _warningDrawing.Open())
        {
            var cells = Honeycomb(width, height, depth);
            drawing.DrawGeometry(FrozenBrush(Color.FromArgb(16, 255, 45, 35)), FrozenPen(Color.FromArgb(30, 255, 55, 43), 3), cells);
            // One stroke operation for the whole lattice: shared sides and corners do not stack alpha.
            drawing.DrawGeometry(null, FrozenPen(Color.FromArgb(215, 255, 67, 50), 1.1), cells);
            var frame = Polygon(new(3, 16), new(16, 3), new(width - 16, 3), new(width - 3, 16),
                new(width - 3, height - 16), new(width - 16, height - 3), new(16, height - 3), new(3, height - 16));
            drawing.DrawGeometry(null, FrozenPen(Color.FromArgb(32, 255, 55, 43), 4), frame);
            drawing.DrawGeometry(null, FrozenPen(Color.FromArgb(220, 255, 75, 55), 1), frame);
            DrawWarningDetails(drawing, width, height, dpi);
        }
        _warningDrawing.Freeze();
        // Apply opacity once to the complete badge so overlapping glyphs/frame never exceed 30%.
        _badgeDrawing = new DrawingGroup { Opacity = 0.3 };
        using (var drawing = _badgeDrawing.Open())
        {
            var rect = new Rect(12, 8, 116, 20);
            var outline = Polygon(new(rect.Left + 5, rect.Top), new(rect.Right, rect.Top), new(rect.Right, rect.Bottom - 5),
                new(rect.Right - 5, rect.Bottom), new(rect.Left, rect.Bottom), new(rect.Left, rect.Top + 5));
            drawing.DrawGeometry(null, FrozenPen(Color.FromRgb(255, 65, 48), 0.8), outline);
            var label = Text("Screen Lock", 11, Red, dpi);
            drawing.DrawText(label, new(rect.Left + (rect.Width - label.Width) / 2, rect.Top + (rect.Height - label.Height) / 2));
        }
        _badgeDrawing.Freeze(); _cachedDpi = dpi;
    }

    private static StreamGeometry Honeycomb(double width, double height, double depth)
    {
        var radius = depth * 0.38; var across = Math.Sqrt(3) * radius;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            // A single canvas coordinate system continues the same cells around every corner.
            for (var row = -1; row * radius * 1.5 < height + radius; row++)
            for (var column = -1; column * across < width + across; column++)
            {
                var x = column * across + (row & 1) * across / 2; var y = row * radius * 1.5;
                if (x - across / 2 > depth && x + across / 2 < width - depth && y - radius > depth && y + radius < height - depth) continue;
                var points = Enumerable.Range(0, 6).Select(i =>
                {
                    var angle = (i * 60 - 90) * Math.PI / 180;
                    return new Point(x + Math.Cos(angle) * radius, y + Math.Sin(angle) * radius);
                }).ToArray();
                path.BeginFigure(points[0], true, true); path.PolyLineTo(points[1..], true, false);
            }
        }
        geometry.Freeze(); return geometry;
    }

    private static void DrawWarningDetails(DrawingContext drawing, double width, double height, double dpi)
    {
        // Compact warning stamps and diagonal rails echo the animation's alert panels.
        // Each edge owns its central segment; decorations never meet at the corners.
        var label = Text("WARNING", 10, Red, dpi);
        var outline = FrozenPen(Color.FromArgb(220, 255, 65, 48), 0.8);
        foreach (var (length, angle, origin) in new[]
        {
            (width, 0.0, new Point(0, 0)), (height, 90.0, new Point(width, 0)),
            (width, 180.0, new Point(width, height)), (height, 270.0, new Point(0, height))
        })
        {
            drawing.PushTransform(new TranslateTransform(origin.X, origin.Y));
            drawing.PushTransform(new RotateTransform(angle));
            var center = angle == 0 ? Math.Min(length - 55, Math.Max(length / 2, 180)) : length / 2;
            var plate = Polygon(new(center - 45, 5), new(center + 39, 5), new(center + 45, 11),
                new(center + 45, 23), new(center - 39, 23), new(center - 45, 17));
            drawing.DrawGeometry(FrozenBrush(Color.FromArgb(160, 22, 5, 5)), outline, plate);
            if (angle == 180) drawing.PushTransform(new RotateTransform(180, center, 14));
            drawing.DrawText(label, new(center - label.Width / 2, 14 - label.Height / 2));
            if (angle == 180) drawing.Pop();
            drawing.DrawGeometry(Red, null, Polygon(new(center - 38, 14), new(center - 31, 10), new(center - 31, 18)));
            drawing.DrawGeometry(Red, null, Polygon(new(center + 38, 14), new(center + 31, 10), new(center + 31, 18)));
            var reach = Math.Min(44, length / 2 - 66);
            for (var offset = 0.0; offset < reach; offset += 9)
            {
                foreach (var sign in new[] { -1, 1 })
                {
                    var x = center + sign * (54 + offset);
                    if (angle == 0 && x < 140) continue; // Leave the quiet badge separate, even in compact previews.
                    drawing.DrawGeometry(FrozenBrush(Color.FromArgb(205, 255, 65, 48)), null,
                        Polygon(new(x, 4), new(x + 4, 4), new(x - 1, 11), new(x - 5, 11)));
                }
            }
            drawing.Pop(); drawing.Pop();
        }
    }

    internal static DrawingBrush CreateEdgeMask(Size size)
    {
        var w = size.Width; var h = size.Height; var depth = EdgeDepth(size);
        var mask = new DrawingGroup();
        using (var drawing = mask.Open())
        {
            // Disjoint nearest-edge regions. Absolute coordinates keep the fade independent of content bounds.
            DrawRegion(new(0, 0), new(0, depth), new(0, 0), new(w, 0), new(w - depth, depth), new(depth, depth));
            DrawRegion(new(w, 0), new(w - depth, 0), new(w, 0), new(w, h), new(w - depth, h - depth), new(w - depth, depth));
            DrawRegion(new(0, h), new(0, h - depth), new(w, h), new(0, h), new(depth, h - depth), new(w - depth, h - depth));
            DrawRegion(new(0, 0), new(depth, 0), new(0, h), new(0, 0), new(depth, depth), new(depth, h - depth));

            void DrawRegion(Point from, Point to, params Point[] points)
            {
                var fade = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = from, EndPoint = to };
                foreach (var (offset, alpha) in new[] { (0.0, (byte)255), (0.25, (byte)190), (0.58, (byte)70), (0.82, (byte)15), (1.0, (byte)0) })
                    fade.GradientStops.Add(new(Color.FromArgb(alpha, 255, 255, 255), offset));
                fade.Freeze(); drawing.DrawGeometry(fade, null, Polygon(points));
            }
        }
        // These adjacent regions share identical alpha on their boundary. Avoid antialiasing
        // the partition itself, which would blend two half-covered pixels into a dark seam.
        RenderOptions.SetEdgeMode(mask, EdgeMode.Aliased);
        mask.Freeze();
        var brush = new DrawingBrush(mask) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size),
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(size), Stretch = Stretch.Fill };
        brush.Freeze(); return brush;
    }

    private static FormattedText Text(string value, double size, Brush brush, double dpi) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFont, size, brush, dpi);
    private static StreamGeometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open()) { path.BeginFigure(points[0], true, true); path.PolyLineTo(points[1..], true, false); }
        geometry.Freeze(); return geometry;
    }
    private static Brush FrozenBrush(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private static Pen FrozenPen(Color color, double width) { var pen = new Pen(FrozenBrush(color), width); pen.Freeze(); return pen; }
}
