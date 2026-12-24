using System.Windows;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.App.Widgets;

internal enum SystemStatusMetric { Cpu, Memory, Upload, Download }

/// <summary>Small time-based graphs. Missing samples split paths instead of implying measured zero.</summary>
internal sealed class SystemStatusHistoryChart : FrameworkElement
{
    private static readonly Brush Surface = FrozenBrush(Color.FromArgb(8, 130, 182, 190));
    private static readonly Pen GridPen = FrozenPen(Color.FromArgb(18, 163, 197, 205), .6);
    private readonly SystemStatusMetric _metric;
    private readonly Pen _line;
    private readonly Brush _area;
    private IReadOnlyList<SystemStatusHistoryPoint> _points = [];
    private DateTimeOffset _now;
    private double _maximum = 100;

    internal SystemStatusHistoryChart(SystemStatusMetric metric, Color color)
    {
        _metric = metric; _line = FrozenPen(color, 1.1);
        _area = FrozenBrush(Color.FromArgb(16, color.R, color.G, color.B));
        ClipToBounds = true; IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    internal void SetHistory(IReadOnlyList<SystemStatusHistoryPoint> points, DateTimeOffset now, double maximum)
    {
        _points = points; _now = now;
        _maximum = double.IsFinite(maximum) && maximum > 0 ? maximum : 100;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth < 2 || ActualHeight < 2) return;
        var bounds = new Rect(.5, .5, ActualWidth - 1, ActualHeight - 1);
        drawing.DrawRectangle(Surface, null, bounds);
        drawing.DrawLine(GridPen, new(bounds.Left, bounds.Bottom), new(bounds.Right, bounds.Bottom));
        for (var index = 1; index < 6; index++)
        {
            var x = bounds.Left + bounds.Width * index / 6;
            drawing.DrawLine(GridPen, new(x, bounds.Top), new(x, bounds.Bottom));
        }
        drawing.DrawLine(GridPen, new(bounds.Left, bounds.Top + bounds.Height / 2), new(bounds.Right, bounds.Top + bounds.Height / 2));
        foreach (var segment in Project(_points, _metric, _now, _maximum, bounds))
        {
            if (segment.Count == 1) { drawing.DrawRectangle(_line.Brush, null, new Rect(segment[0].X - 1, segment[0].Y - 1, 2, 2)); continue; }
            var line = new StreamGeometry(); var fill = new StreamGeometry();
            using (var path = line.Open())
            { path.BeginFigure(segment[0], false, false); path.PolyLineTo(segment.Skip(1).ToArray(), true, false); }
            using (var path = fill.Open())
            {
                path.BeginFigure(new(segment[0].X, bounds.Bottom), true, true);
                path.PolyLineTo(segment.ToArray(), true, false);
                path.LineTo(new(segment[^1].X, bounds.Bottom), true, false);
            }
            line.Freeze(); fill.Freeze();
            drawing.DrawGeometry(_area, null, fill); drawing.DrawGeometry(null, _line, line);
        }
    }

    internal static IReadOnlyList<IReadOnlyList<Point>> Project(IReadOnlyList<SystemStatusHistoryPoint> points,
        SystemStatusMetric metric, DateTimeOffset now, double maximum, Rect bounds)
    {
        var result = new List<IReadOnlyList<Point>>();
        if (!double.IsFinite(maximum) || maximum <= 0 || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return result;
        var duration = SystemStatusHistory.Window.TotalSeconds;
        List<Point>? current = null; DateTimeOffset? previous = null;
        foreach (var point in points)
        {
            var seconds = (now - point.Timestamp).TotalSeconds;
            var value = Value(point.Snapshot, metric);
            if (seconds < 0 || seconds > duration || value is null || !double.IsFinite(value.Value) || value < 0)
            { current = null; previous = null; continue; }
            if (previous is not { } before || point.Timestamp <= before || point.Timestamp - before > SystemStatusHistory.MaximumSampleGap)
                current = null;
            if (current is null) { current = []; result.Add(current); }
            current.Add(new(bounds.Left + (1 - seconds / duration) * bounds.Width,
                bounds.Bottom - Math.Clamp(value.Value / maximum, 0, 1) * bounds.Height));
            previous = point.Timestamp;
        }
        return result;
    }

    private static double? Value(SystemStatusSnapshot snapshot, SystemStatusMetric metric) => metric switch
    {
        SystemStatusMetric.Cpu => snapshot.CpuPercent is >= 0 and <= 100 ? snapshot.CpuPercent : null,
        SystemStatusMetric.Memory => snapshot.MemoryTotalBytes is > 0 && snapshot.MemoryUsedBytes is { } used && used <= snapshot.MemoryTotalBytes
            ? used / (double)snapshot.MemoryTotalBytes.Value * 100 : null,
        SystemStatusMetric.Upload => snapshot.UploadBytesPerSecond,
        _ => snapshot.DownloadBytesPerSecond
    };
    private static SolidColorBrush FrozenBrush(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private static Pen FrozenPen(Color color, double width) { var pen = new Pen(FrozenBrush(color), width); pen.Freeze(); return pen; }
}
