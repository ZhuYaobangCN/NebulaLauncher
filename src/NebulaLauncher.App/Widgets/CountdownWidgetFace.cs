using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using ShapePath = System.Windows.Shapes.Path;

namespace NebulaLauncher.App.Widgets;

/// <summary>The desktop face only; timing, input and persistence stay in the host.</summary>
internal sealed class CountdownWidgetFace : Grid
{
    private static readonly Brush NumberBrush = Brush("#DFE9EC");
    private static readonly Brush MutedBrush = Brush("#8DA3AE");
    private static readonly Brush AccentBrush = Brush("#8ABBC4");
    private static readonly Brush CompleteBrush = Brush("#CDA67D");
    private static readonly Geometry PlayGeometry = Shape("M 6,3 L 6,17 L 16,10 Z");
    private static readonly Geometry PauseGeometry = Shape("M 6,4 L 9,4 L 9,16 L 6,16 Z M 12,4 L 15,4 L 15,16 L 12,16 Z");
    private readonly TextBlock _title = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush("#ADC1C8"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { FontSize = 60, FontWeight = FontWeights.Light, FontFamily = new("Bahnschrift, Segoe UI Variable Display, Segoe UI"), Foreground = NumberBrush, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _date = new() { FontSize = 70, FontWeight = FontWeights.Light, FontFamily = new("Bahnschrift, Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"), Foreground = NumberBrush, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = MutedBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _statusDot = new() { Width = 2, Height = 8, Background = AccentBrush, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _progress = new() { Height = 1, Background = AccentBrush, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _track;
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ShapePath _toggleIcon;
    private readonly TextBlock _toggleLabel;
    private string? _lastDate;

    public CountdownWidgetFace()
    {
        Width = DesktopWidgetWindow.BaseWidth;
        Height = DesktopWidgetWindow.BaseHeight;
        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        Typography.SetNumeralAlignment(_date, FontNumeralAlignment.Tabular);
        AutomationProperties.SetAutomationId(_status, "WidgetStatus");
        DragRegion = new Grid { Margin = new(24, 13, 16, 0), Height = 28, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll };
        DragRegion.ColumnDefinitions.Add(new());
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.Children.Add(_title);
        SettingsButton = IconButton("组件设置", "WidgetSettings", "M 3,5 L 17,5 M 3,10 L 17,10 M 3,15 L 17,15 M 7,2 L 7,8 M 13,7 L 13,13 M 8,12 L 8,18");
        SettingsButton.Margin = new(0, 0, 4, 0);
        CloseButton = IconButton("关闭小组件", "WidgetClose", "M 5,5 L 15,15 M 15,5 L 5,15");
        Grid.SetColumn(SettingsButton, 1); Grid.SetColumn(CloseButton, 2);
        DragRegion.Children.Add(SettingsButton); DragRegion.Children.Add(CloseButton);
        Children.Add(DragRegion);
        Children.Add(new Border { Height = 1, Background = Brush("#293E4850"), Margin = new(24, 43, 24, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });

        var readout = new Grid { Margin = new(24, 49, 24, 0), Height = 83, VerticalAlignment = VerticalAlignment.Top };
        readout.Children.Add(new Viewbox { Child = _time, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        readout.Children.Add(new Viewbox { Child = _date, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        AutomationProperties.SetAutomationId(_time, "WidgetTimeValue");
        AutomationProperties.SetAutomationId(_date, "WidgetDateValue");
        Children.Add(readout);

        var footer = new Grid { Margin = new(24, 141, 24, 0), Height = 28, VerticalAlignment = VerticalAlignment.Top };
        footer.ColumnDefinitions.Add(new()); footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var status = new Grid { Margin = new(0, 0, 10, 0) };
        status.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); status.ColumnDefinitions.Add(new());
        status.Children.Add(_statusDot); Grid.SetColumn(_status, 1); status.Children.Add(_status); footer.Children.Add(status);
        TimerToggleButton = new Button { Style = WidgetActionStyles.Icon, Padding = new(7, 3, 8, 3), Margin = new(0, 0, 3, 0) };
        var toggleContent = new StackPanel { Orientation = Orientation.Horizontal };
        _toggleIcon = Icon("M 6,3 L 6,17 L 16,10 Z", 13, filled: true);
        _toggleLabel = new TextBlock { Text = "开始", FontSize = 11, Margin = new(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _toggleLabel.SetBinding(TextBlock.ForegroundProperty, ForegroundBinding());
        toggleContent.Children.Add(_toggleIcon); toggleContent.Children.Add(_toggleLabel); TimerToggleButton.Content = toggleContent;
        AutomationProperties.SetAutomationId(TimerToggleButton, "WidgetTimerToggle");
        ResetButton = IconButton("重置倒计时", "WidgetReset", "M 4,8 A 7,7 0 1 1 4,14 M 4,3 L 4,8 L 9,8");
        _actions.Children.Add(TimerToggleButton); _actions.Children.Add(ResetButton);
        Grid.SetColumn(_actions, 1); footer.Children.Add(_actions); Children.Add(footer);
        _track = new Border { Height = 1, Background = Brush("#203D5661"), Margin = new(24, 176, 24, 0), VerticalAlignment = VerticalAlignment.Top, Child = _progress };
        Children.Add(_track);
    }

    public Grid DragRegion { get; }
    public Button SettingsButton { get; }
    public Button CloseButton { get; }
    public Button TimerToggleButton { get; }
    public Button ResetButton { get; }

    public void Render(DesktopWidget item, WidgetDisplay display, bool busy, string? error)
    {
        var timer = item.Kind == DesktopWidgetKind.Timer;
        var running = item.EndsAtUtc is not null && !display.IsComplete;
        var accent = display.IsComplete ? CompleteBrush : AccentBrush;
        _title.Text = item.Title; _title.ToolTip = item.Title;
        _time.Text = display.Value;
        _time.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
        _date.Visibility = timer ? Visibility.Collapsed : Visibility.Visible;
        if (!timer && _lastDate != display.Value)
        {
            _lastDate = display.Value;
            _date.Inlines.Clear();
            var split = display.Value.LastIndexOf(' ');
            if (!timer && split > 0)
            {
                _date.Inlines.Add(new System.Windows.Documents.Run(display.Value[..split]));
                _date.Inlines.Add(new System.Windows.Documents.Run(display.Value[split..]) { FontSize = 15, Foreground = MutedBrush });
            }
            else _date.Inlines.Add(new System.Windows.Documents.Run(display.Value));
        }
        _time.Foreground = _date.Foreground = display.IsComplete ? CompleteBrush : NumberBrush;
        _status.Text = string.IsNullOrEmpty(error) ? display.Caption : error;
        _status.ToolTip = _status.Text;
        _status.Foreground = string.IsNullOrEmpty(error) ? MutedBrush : CompleteBrush;
        _statusDot.Visibility = timer || !string.IsNullOrEmpty(error) ? Visibility.Visible : Visibility.Collapsed;
        _statusDot.Background = !string.IsNullOrEmpty(error) || display.IsComplete ? CompleteBrush : running ? AccentBrush : MutedBrush;
        _progress.Width = (DesktopWidgetWindow.BaseWidth - 48) * Math.Clamp(display.Progress, 0, 1);
        _progress.Background = accent;
        _track.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
        _actions.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
        _toggleIcon.Data = running ? PauseGeometry : PlayGeometry;
        _toggleLabel.Text = running ? "暂停" : display.IsComplete ? "重启" : "开始";
        TimerToggleButton.ToolTip = running ? "暂停倒计时" : display.IsComplete ? "重新开始倒计时" : "开始倒计时";
        AutomationProperties.SetName(TimerToggleButton, TimerToggleButton.ToolTip.ToString());
        SettingsButton.IsEnabled = CloseButton.IsEnabled = TimerToggleButton.IsEnabled = ResetButton.IsEnabled = !busy;
        var accessible = item.Title + " " + display.Value + " " + display.Caption;
        AutomationProperties.SetName(this, accessible);
        AutomationProperties.SetName(timer ? _time : _date, accessible);
    }

    internal static Button IconButton(string name, string id, string path)
    {
        var button = new Button { Style = WidgetActionStyles.Icon, Content = Icon(path, 15), Width = 28, Height = 28, Padding = new(5), ToolTip = name };
        AutomationProperties.SetName(button, name); AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static ShapePath Icon(string path, double size, bool filled = false)
    {
        var icon = new ShapePath { Data = Geometry.Parse(path), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = filled ? 0 : 1.25, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
        icon.SetBinding(filled ? ShapePath.FillProperty : ShapePath.StrokeProperty, ForegroundBinding());
        return icon;
    }

    private static Binding ForegroundBinding() => new("Foreground") { RelativeSource = new(RelativeSourceMode.FindAncestor, typeof(Button), 1) };

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush;
    }

    private static Geometry Shape(string path)
    {
        var geometry = Geometry.Parse(path); geometry.Freeze(); return geometry;
    }
}
