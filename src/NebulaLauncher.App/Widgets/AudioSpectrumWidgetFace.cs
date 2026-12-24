using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

internal sealed class AudioSpectrumWidgetFace : Grid
{
    internal const double BaseHeight = 160;
    private readonly TextBlock _title = new() { FontSize = 11, Foreground = Brush("#B4C8D0"),
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _error = new() { FontSize = 10, Foreground = Brush("#E0B98B"),
        TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
    private readonly Grid _axis = new();
    private readonly AudioSpectrumBars _bars = new();
    private readonly Grid _header;
    private bool _interactionVisible;

    public AudioSpectrumWidgetFace()
    {
        Width = DesktopWidgetWindow.BaseWidth; Height = BaseHeight;
        var header = new Grid { Margin = new(24, 10, 16, 0), Height = 28, VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll };
        _header = header;
        header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(_title);
        SettingsButton = CountdownWidgetFace.IconButton("组件设置", "WidgetSettings", "M 3,5 L 17,5 M 3,10 L 17,10 M 3,15 L 17,15 M 7,2 L 7,8 M 13,7 L 13,13 M 8,12 L 8,18");
        CloseButton = CountdownWidgetFace.IconButton("关闭小组件", "WidgetClose", "M 5,5 L 15,15 M 15,5 L 5,15");
        SettingsButton.Margin = new(0, 0, 4, 0); Grid.SetColumn(SettingsButton, 1); Grid.SetColumn(CloseButton, 2);
        header.Children.Add(SettingsButton); header.Children.Add(CloseButton); Children.Add(header);
        _bars.Margin = new(24, 45, 24, 30); _bars.IsHitTestVisible = false; Children.Add(_bars);
        _axis.Margin = new(24, 0, 40, 12); _axis.Height = 12; _axis.VerticalAlignment = VerticalAlignment.Bottom;
        _axis.Children.Add(Label("低频", HorizontalAlignment.Left)); _axis.Children.Add(Label("高频", HorizontalAlignment.Right));
        Children.Add(_axis);
        _error.Margin = _axis.Margin; _error.Height = 14; _error.VerticalAlignment = VerticalAlignment.Bottom; Children.Add(_error);
        AutomationProperties.SetAutomationId(_bars, "AudioSpectrumBars");
    }

    public Button SettingsButton { get; }
    public Button CloseButton { get; }
    public bool IsTransparentSkin => _bars.IsTransparentSkin;

    internal void Render(DesktopWidget item, bool busy, string? error)
    {
        _title.Text = item.Title; _title.ToolTip = item.Title;
        SettingsButton.IsEnabled = CloseButton.IsEnabled = !busy;
        _bars.SetSkin(item.AudioSpectrumSkinId); UpdateChrome();
        SetError(error); AutomationProperties.SetName(this, item.Title + "，系统输出音频频谱");
    }

    internal void SetSpectrum(AudioSpectrumDisplay display, string? error)
    { _bars.SetBars(display.Bars); SetError(error); }

    private void SetError(string? error)
    {
        _error.Text = error ?? ""; _error.ToolTip = error;
        _error.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        _axis.Visibility = string.IsNullOrEmpty(error) && !IsTransparentSkin ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetInteractionVisible(bool visible) { _interactionVisible = visible; UpdateChrome(); }
    private void UpdateChrome()
    {
        _header.Visibility = !IsTransparentSkin || _interactionVisible ? Visibility.Visible : Visibility.Hidden;
        _axis.Visibility = !IsTransparentSkin && _error.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TextBlock Label(string text, HorizontalAlignment alignment) => new()
    { Text = text, FontSize = 9, Foreground = Brush("#7D99A7"), HorizontalAlignment = alignment };
    private static SolidColorBrush Brush(string color)
    { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush; }
}

internal sealed class AudioSpectrumBars : AudioSpectrumSkinVisual
{
    internal AudioSpectrumBars() => SetSkin(AudioSpectrumSkins.ClassicBars);
}
