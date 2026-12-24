using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NebulaLauncher.App.Widgets;

/// <summary>A clipped instrument surface with two small cut corners and partial locator marks.</summary>
internal sealed class WidgetFrame : Border
{
    private static readonly Brush DefaultMark = Brush("#7195B3B9");
    private static readonly Brush CompleteMark = Brush("#9DC6A477");
    public static readonly DependencyProperty CutSizeProperty = DependencyProperty.Register(nameof(CutSize), typeof(double), typeof(WidgetFrame),
        new FrameworkPropertyMetadata(9d, FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender),
        value => value is double cut && double.IsFinite(cut) && cut >= 0);
    public static readonly DependencyProperty ShowCornerMarksProperty = DependencyProperty.Register(nameof(ShowCornerMarks), typeof(bool), typeof(WidgetFrame),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsCompleteProperty = DependencyProperty.Register(nameof(IsComplete), typeof(bool), typeof(WidgetFrame),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    private Geometry _outline = Geometry.Empty;
    private Geometry _marks = Geometry.Empty;
    private Size _geometrySize;
    private double _geometryCut = double.NaN;

    public WidgetFrame()
    {
        CornerRadius = new(0); BorderThickness = new(0); BorderBrush = DefaultMark;
        ClipToBounds = true; SnapsToDevicePixels = true;
    }

    public double CutSize { get => (double)GetValue(CutSizeProperty); set => SetValue(CutSizeProperty, value); }
    public bool ShowCornerMarks { get => (bool)GetValue(ShowCornerMarksProperty); set => SetValue(ShowCornerMarksProperty, value); }
    public bool IsComplete { get => (bool)GetValue(IsCompleteProperty); set => SetValue(IsCompleteProperty, value); }
    internal Geometry OutlineGeometry => _outline;

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        UpdateGeometry(size);
        return size;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        // Border's full-perimeter rendering is intentionally replaced by the clipped fill and local marks.
        UpdateGeometry(RenderSize);
        drawing.DrawGeometry(Background, null, _outline);
        if (!ShowCornerMarks || _marks.IsEmpty()) return;
        var pen = new Pen((IsComplete ? CompleteMark : BorderBrush ?? DefaultMark).CloneCurrentValue(), .85);
        if (pen.CanFreeze) pen.Freeze();
        drawing.DrawGeometry(null, pen, _marks);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters parameters) =>
        _outline.FillContains(parameters.HitPoint) ? new PointHitTestResult(this, parameters.HitPoint) : null;

    private void UpdateGeometry(Size size)
    {
        var cut = Math.Min(CutSize, Math.Min(size.Width, size.Height) / 4);
        if (_geometrySize == size && _geometryCut == cut) return;
        _geometrySize = size; _geometryCut = cut;
        if (size.Width <= 0 || size.Height <= 0)
        { _outline = _marks = Geometry.Empty; Clip = _outline; return; }
        var width = size.Width; var height = size.Height;
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            path.BeginFigure(new(cut, 0), true, true);
            path.PolyLineTo(new Point[] { new(width, 0), new(width, height - cut), new(width - cut, height), new(0, height), new(0, cut) }, true, false);
        }
        outline.Freeze(); _outline = outline; Clip = outline;
        var marks = new StreamGeometry();
        var arm = Math.Min(28, Math.Max(0, Math.Min(width, height) / 3));
        var offset = .75;
        using (var path = marks.Open())
        {
            path.BeginFigure(new(offset, cut + arm / 2), false, false);
            path.PolyLineTo(new Point[] { new(offset, cut), new(cut, offset), new(cut + arm, offset) }, true, false);
            path.BeginFigure(new(width - cut - arm, height - offset), false, false);
            path.PolyLineTo(new Point[] { new(width - cut, height - offset), new(width - offset, height - cut), new(width - offset, height - cut - arm / 2) }, true, false);
        }
        marks.Freeze(); _marks = marks;
    }

    private static SolidColorBrush Brush(string hex)
    { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush; }
}
