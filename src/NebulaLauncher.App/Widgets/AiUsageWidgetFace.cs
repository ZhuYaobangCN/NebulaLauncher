using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

/// <summary>HUD readout for Antigravity Gemini quota and DeepSeek API balance; Lua owns text and warning flags.</summary>
internal sealed class AiUsageWidgetFace : Grid
{
    internal const double BaseHeight = 230;
    private static readonly Brush Ink = Brush("#DFE9EC");
    private static readonly Brush Muted = Brush("#8DA3AE");
    private static readonly Brush Accent = Brush("#83B5C0");
    private static readonly Brush Warning = Brush("#E5BF91");
    private readonly TextBlock _title = Text(11, Brush("#ADC1C8"));
    private readonly TextBlock _geminiPrimary = Text(28, Ink, "AiUsageGeminiPrimary");
    private readonly TextBlock _geminiSecondary = Text(10, Muted, "AiUsageGeminiSecondary");
    private readonly TextBlock _geminiReset = Text(9, Muted, "AiUsageGeminiReset");
    private readonly Border _geminiProgress = new() { Height = 2, Background = Accent, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _deepSeekPrimary = Text(28, Ink, "AiUsageDeepSeekPrimary");
    private readonly TextBlock _deepSeekDetail = Text(10, Muted, "AiUsageDeepSeekDetail");
    private readonly TextBlock _deepSeekStatus = Text(9, Muted, "AiUsageDeepSeekStatus");
    private readonly TextBlock _updated = Text(9, Muted, "AiUsageUpdated");
    private readonly TextBlock _error = Text(10, Warning, "AiUsageError");

    public AiUsageWidgetFace()
    {
        Width = DesktopWidgetWindow.BaseWidth;
        Height = BaseHeight;
        DragRegion = new Grid { Height = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new(24, 13, 16, 0), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll };
        DragRegion.ColumnDefinitions.Add(new());
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _title.FontWeight = FontWeights.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center;
        DragRegion.Children.Add(_title);
        SettingsButton = CountdownWidgetFace.IconButton("组件设置", "WidgetSettings", "M 3,5 L 17,5 M 3,10 L 17,10 M 3,15 L 17,15 M 7,2 L 7,8 M 13,7 L 13,13 M 8,12 L 8,18");
        SettingsButton.Margin = new(0, 0, 4, 0);
        CloseButton = CountdownWidgetFace.IconButton("关闭小组件", "WidgetClose", "M 5,5 L 15,15 M 15,5 L 5,15");
        Grid.SetColumn(SettingsButton, 1);
        Grid.SetColumn(CloseButton, 2);
        DragRegion.Children.Add(SettingsButton);
        DragRegion.Children.Add(CloseButton);
        Children.Add(DragRegion);
        Children.Add(new Border { Height = 1, Background = Brush("#293E4850"), Margin = new(24, 43, 24, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });

        var gemini = new Grid { Margin = new(24, 48, 24, 0), Height = 76, VerticalAlignment = VerticalAlignment.Top };
        gemini.Children.Add(Text(10, Muted, text: "GEMINI"));
        _geminiReset.HorizontalAlignment = HorizontalAlignment.Right;
        gemini.Children.Add(_geminiReset);
        _geminiPrimary.FontWeight = FontWeights.Light;
        gemini.Children.Add(new Viewbox
        {
            Child = _geminiPrimary,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, 14, 0, 0),
            MaxHeight = 36
        });
        _geminiSecondary.Margin = new(0, 52, 0, 0);
        gemini.Children.Add(_geminiSecondary);
        gemini.Children.Add(new Border
        {
            Height = 2,
            Background = Brush("#203D5661"),
            Margin = new(0, 71, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = _geminiProgress
        });
        Children.Add(gemini);

        Children.Add(new Border { Height = 1, Background = Brush("#1D3E4850"), Margin = new(24, 130, 24, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });

        var deepSeek = new Grid { Margin = new(24, 136, 24, 0), Height = 64, VerticalAlignment = VerticalAlignment.Top };
        deepSeek.Children.Add(Text(10, Muted, text: "DEEPSEEK"));
        _deepSeekStatus.HorizontalAlignment = HorizontalAlignment.Right;
        deepSeek.Children.Add(_deepSeekStatus);
        _deepSeekPrimary.FontWeight = FontWeights.Light;
        deepSeek.Children.Add(new Viewbox
        {
            Child = _deepSeekPrimary,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, 14, 0, 0),
            MaxHeight = 34
        });
        _deepSeekDetail.Margin = new(0, 50, 0, 0);
        deepSeek.Children.Add(_deepSeekDetail);
        Children.Add(deepSeek);

        _updated.Margin = new(24, 208, 40, 0);
        Children.Add(_updated);
        _error.Margin = new(24, 208, 40, 0);
        _error.Visibility = Visibility.Collapsed;
        Children.Add(_error);
    }

    public Grid DragRegion { get; }
    public Button SettingsButton { get; }
    public Button CloseButton { get; }

    public void Render(DesktopWidget item, AiUsageDisplay display, bool busy, string? error)
    {
        var interval = (item.AiUsage ?? new AiUsageWidgetSettings()).RefreshIntervalMinutes;
        _title.Text = item.Title;
        _title.ToolTip = item.Title;
        _geminiPrimary.Text = display.GeminiPrimary;
        _geminiPrimary.Foreground = display.GeminiWarning ? Warning : Ink;
        _geminiSecondary.Text = display.GeminiSecondary;
        _geminiSecondary.ToolTip = string.IsNullOrEmpty(display.GeminiSecondary) ? null : display.GeminiSecondary;
        _geminiSecondary.Foreground = display.GeminiWarning ? Warning : Muted;
        _geminiReset.Text = display.GeminiReset;
        _geminiReset.ToolTip = string.IsNullOrEmpty(display.GeminiReset) ? null : display.GeminiReset;
        _geminiProgress.Width = (DesktopWidgetWindow.BaseWidth - 48) * Math.Clamp(display.GeminiProgress, 0, 1);
        _geminiProgress.Background = display.GeminiWarning ? Warning : Accent;

        _deepSeekPrimary.Text = display.DeepSeekPrimary;
        _deepSeekPrimary.Foreground = display.DeepSeekWarning ? Warning : Ink;
        _deepSeekDetail.Text = display.DeepSeekDetail;
        _deepSeekDetail.ToolTip = string.IsNullOrEmpty(display.DeepSeekDetail) ? null : display.DeepSeekDetail;
        _deepSeekDetail.Foreground = display.DeepSeekWarning ? Warning : Muted;
        _deepSeekStatus.Text = display.DeepSeekStatus;
        _deepSeekStatus.Foreground = display.DeepSeekWarning ? Warning : Muted;

        var updated = $"{display.UpdatedText} · 每 {interval} 分钟";
        _updated.Text = updated;
        _updated.ToolTip = updated;
        _error.Text = error ?? "";
        _error.ToolTip = error;
        _error.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        _updated.Visibility = string.IsNullOrEmpty(error) ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.IsEnabled = CloseButton.IsEnabled = !busy;
        AutomationProperties.SetName(this, $"{item.Title} Gemini {display.GeminiPrimary} {display.GeminiSecondary} DeepSeek {display.DeepSeekPrimary} {display.DeepSeekDetail}");
    }

    private static TextBlock Text(double size, Brush foreground, string? id = null, string text = "")
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = new("Bahnschrift, Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"),
            FontSize = size,
            Foreground = foreground,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
        if (id is not null) AutomationProperties.SetAutomationId(block, id);
        return block;
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
