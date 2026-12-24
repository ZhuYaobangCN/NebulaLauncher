using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

/// <summary>Readouts and four recent-history graphs; Lua owns values and units.</summary>
internal sealed class SystemStatusWidgetFace : Grid
{
    internal const double BaseHeight = 270;
    private static readonly Brush Ink = Brush("#DFE9EC");
    private static readonly Brush Muted = Brush("#8DA3AE");
    private readonly TextBlock _title = Text(11, Brush("#ADC1C8"));
    private readonly TextBlock _cpu = Text(30, Ink, "SystemStatusCpu");
    private readonly TextBlock _memory = Text(30, Ink, "SystemStatusMemory");
    private readonly TextBlock _memoryDetail = Text(9, Muted, "SystemStatusMemoryDetail");
    private readonly TextBlock _upload = Text(17, Ink, "SystemStatusUpload");
    private readonly TextBlock _download = Text(17, Ink, "SystemStatusDownload");
    private readonly TextBlock _uploadScale = Text(9, Muted, "SystemStatusUploadScale");
    private readonly TextBlock _downloadScale = Text(9, Muted, "SystemStatusDownloadScale");
    private readonly TextBlock _error = Text(10, Brush("#E5BF91"), "SystemStatusError");
    private readonly Grid _timeAxis;
    private readonly SystemStatusHistoryChart _cpuChart = Chart(SystemStatusMetric.Cpu, "#83B5C0");
    private readonly SystemStatusHistoryChart _memoryChart = Chart(SystemStatusMetric.Memory, "#8CB8AC");
    private readonly SystemStatusHistoryChart _uploadChart = Chart(SystemStatusMetric.Upload, "#C0A17F");
    private readonly SystemStatusHistoryChart _downloadChart = Chart(SystemStatusMetric.Download, "#8EAEC8");

    public SystemStatusWidgetFace()
    {
        Width = DesktopWidgetWindow.BaseWidth; Height = BaseHeight;
        DragRegion = new Grid { Height = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new(24, 13, 16, 0), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll };
        DragRegion.ColumnDefinitions.Add(new());
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _title.FontWeight = FontWeights.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center; DragRegion.Children.Add(_title);
        SettingsButton = CountdownWidgetFace.IconButton("组件设置", "WidgetSettings", "M 3,5 L 17,5 M 3,10 L 17,10 M 3,15 L 17,15 M 7,2 L 7,8 M 13,7 L 13,13 M 8,12 L 8,18");
        SettingsButton.Margin = new(0, 0, 4, 0);
        CloseButton = CountdownWidgetFace.IconButton("关闭小组件", "WidgetClose", "M 5,5 L 15,15 M 15,5 L 5,15");
        Grid.SetColumn(SettingsButton, 1); Grid.SetColumn(CloseButton, 2);
        DragRegion.Children.Add(SettingsButton); DragRegion.Children.Add(CloseButton); Children.Add(DragRegion);
        Children.Add(new Border { Height = 1, Background = Brush("#293E4850"), Margin = new(24, 43, 24, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });
        Children.Add(new Border { Width = 1, Background = Brush("#1D3E4850"), Margin = new(0, 52, 0, 28), HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false });
        Children.Add(new Border { Height = 1, Background = Brush("#1D3E4850"), Margin = new(24, 151, 24, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });

        var metrics = Pair(48, 98);
        metrics.Children.Add(Metric("CPU", _cpu, _cpuChart, Text(9, Muted, text: "100%"), 48));
        var memory = Metric("内存", _memory, _memoryChart, _memoryDetail, 48);
        Grid.SetColumn(memory, 2); metrics.Children.Add(memory); Children.Add(metrics);
        var network = Pair(158, 84);
        network.Children.Add(Metric("↑ 上传", _upload, _uploadChart, _uploadScale, 38));
        var down = Metric("↓ 下载", _download, _downloadChart, _downloadScale, 38);
        Grid.SetColumn(down, 2); network.Children.Add(down); Children.Add(network);
        _memoryChart.ToolTip = "0–100% · 最近 60 秒";
        _cpuChart.ToolTip = "0–100% · 最近 60 秒";

        _timeAxis = new Grid { Margin = new(24, 251, 40, 0), Height = 14, VerticalAlignment = VerticalAlignment.Top };
        _timeAxis.Children.Add(Text(9, Muted, text: "60 秒"));
        var now = Text(9, Muted, text: "现在"); now.HorizontalAlignment = HorizontalAlignment.Right; _timeAxis.Children.Add(now); Children.Add(_timeAxis);
        _error.Margin = new(24, 251, 40, 0); _error.Visibility = Visibility.Collapsed; Children.Add(_error);
    }

    public Grid DragRegion { get; }
    public Button SettingsButton { get; }
    public Button CloseButton { get; }

    public void Render(DesktopWidget item, SystemStatusDisplay display, bool busy, string? error,
        SystemStatusHistoryView? history = null, string? networkScale = null)
    {
        _title.Text = item.Title; _title.ToolTip = item.Title;
        _cpu.Text = display.Cpu; _memory.Text = display.Memory; _memoryDetail.Text = display.MemoryDetail;
        _upload.Text = display.Upload; _download.Text = display.Download;
        _uploadScale.Text = _downloadScale.Text = networkScale ?? "—";
        if (history is not null)
        {
            _cpuChart.SetHistory(history.Points, history.End, 100); _memoryChart.SetHistory(history.Points, history.End, 100);
            _uploadChart.SetHistory(history.Points, history.End, history.NetworkScaleBytesPerSecond);
            _downloadChart.SetHistory(history.Points, history.End, history.NetworkScaleBytesPerSecond);
        }
        _error.Text = error ?? ""; _error.ToolTip = error; _error.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        _timeAxis.Visibility = string.IsNullOrEmpty(error) ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.IsEnabled = CloseButton.IsEnabled = !busy;
        AutomationProperties.SetName(this, $"{item.Title} CPU {display.Cpu} 内存 {display.Memory} {display.MemoryDetail} 上传 {display.Upload} 下载 {display.Download}，最近60秒历史");
    }

    private static Grid Pair(double top, double height)
    {
        var grid = new Grid { Margin = new(24, top, 24, 0), Height = height, VerticalAlignment = VerticalAlignment.Top };
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = new(26) }); grid.ColumnDefinitions.Add(new());
        return grid;
    }
    private static Grid Metric(string label, TextBlock value, SystemStatusHistoryChart chart, TextBlock detail, double graphTop)
    {
        var grid = new Grid(); grid.Children.Add(Text(10, Muted, text: label));
        detail.HorizontalAlignment = HorizontalAlignment.Right; grid.Children.Add(detail);
        value.FontWeight = FontWeights.Light; value.Margin = new(0, 13, 0, 0);
        grid.Children.Add(new Viewbox { Child = value, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, MaxHeight = graphTop - 2 });
        chart.Margin = new(0, graphTop, 0, 0); chart.VerticalAlignment = VerticalAlignment.Top; chart.Height = 44; grid.Children.Add(chart);
        return grid;
    }
    private static SystemStatusHistoryChart Chart(SystemStatusMetric metric, string color)
    {
        var chart = new SystemStatusHistoryChart(metric, (Color)ColorConverter.ConvertFromString(color));
        AutomationProperties.SetAutomationId(chart, "SystemStatus" + metric + "History"); return chart;
    }
    private static TextBlock Text(double size, Brush foreground, string? id = null, string text = "")
    {
        var block = new TextBlock { Text = text, FontFamily = new("Bahnschrift, Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"), FontSize = size,
            Foreground = foreground, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Top };
        Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
        if (id is not null) AutomationProperties.SetAutomationId(block, id); return block;
    }
    private static SolidColorBrush Brush(string hex) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush; }
}
