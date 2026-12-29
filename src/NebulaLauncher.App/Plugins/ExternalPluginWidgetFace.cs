using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.App.Plugins;

/// <summary>Generic declarative HUD card rendered from an external plugin's PluginCardDisplay payload.</summary>
internal sealed class ExternalPluginWidgetFace : Grid
{
    private static readonly Brush Ink = Brush("#DFE9EC");
    private static readonly Brush Muted = Brush("#8DA3AE");
    private static readonly Brush Accent = Brush("#83B5C0");
    private static readonly Brush Warning = Brush("#E5BF91");
    private static readonly Brush Track = Brush("#203D5661");
    private static readonly Brush Divider = Brush("#1D3E4850");
    private static readonly Brush HeaderDivider = Brush("#293E4850");

    private readonly TextBlock _title = Text(11, Brush("#ADC1C8"), "ExternalPluginFaceTitle");
    private readonly StackPanel _sections = new();
    private readonly TextBlock _footer = Text(9.5, Muted, "ExternalPluginFaceFooter");
    private readonly TextBlock _error = Text(10, Warning, "ExternalPluginFaceError");
    private readonly double _contentWidth;

    public ExternalPluginWidgetFace(ExternalPluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Width = manifest.DefaultWidth;
        Height = manifest.DefaultHeight;
        _contentWidth = Math.Max(140, Width - 48);

        RowDefinitions.Add(new() { Height = new GridLength(44) });
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = new GridLength(28) });

        DragRegion = new Grid
        {
            Height = 28,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(24, 13, 16, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll
        };
        DragRegion.ColumnDefinitions.Add(new());
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        DragRegion.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        _title.FontWeight = FontWeights.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center;
        DragRegion.Children.Add(_title);

        RefreshButton = CountdownWidgetFace.IconButton("立即刷新并重载脚本", "ExternalPluginRefresh",
            "M 16,10 A 6,6 0 1 1 14.3,5.8 M 14.3,2.5 L 14.3,6.2 L 10.8,6.2");
        RefreshButton.Margin = new(0, 0, 4, 0);
        SettingsButton = CountdownWidgetFace.IconButton("插件设置", "ExternalPluginSettings",
            "M 3,5 L 17,5 M 3,10 L 17,10 M 3,15 L 17,15 M 7,2 L 7,8 M 13,7 L 13,13 M 8,12 L 8,18");
        SettingsButton.Margin = new(0, 0, 4, 0);
        CloseButton = CountdownWidgetFace.IconButton("关闭插件", "ExternalPluginClose",
            "M 5,5 L 15,15 M 15,5 L 5,15");

        Grid.SetColumn(RefreshButton, 1);
        Grid.SetColumn(SettingsButton, 2);
        Grid.SetColumn(CloseButton, 3);
        DragRegion.Children.Add(RefreshButton);
        DragRegion.Children.Add(SettingsButton);
        DragRegion.Children.Add(CloseButton);
        Children.Add(DragRegion);

        Children.Add(new Border
        {
            Height = 1,
            Background = HeaderDivider,
            Margin = new(24, 43, 24, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        });

        _sections.Margin = new(24, 6, 24, 2);
        _sections.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(_sections, 1);
        Children.Add(_sections);

        var footerHost = new Grid { Margin = new(24, 2, 36, 6), VerticalAlignment = VerticalAlignment.Center };
        footerHost.Children.Add(_footer);
        _error.Visibility = Visibility.Collapsed;
        footerHost.Children.Add(_error);
        Grid.SetRow(footerHost, 2);
        Children.Add(footerHost);
    }

    public Grid DragRegion { get; }
    public Button RefreshButton { get; }
    public Button SettingsButton { get; }
    public Button CloseButton { get; }

    public void Render(PluginCardDisplay display, bool busy, string? hostError = null)
    {
        ArgumentNullException.ThrowIfNull(display);
        _title.Text = display.Title;
        _title.ToolTip = display.Title;

        _sections.Children.Clear();
        var sectionCount = display.Sections.Count;
        var compact = sectionCount >= 3 || (Height < 210 && sectionCount >= 2);
        var primaryFontSize = sectionCount switch
        {
            <= 1 => 32d,
            2 => compact ? 24d : 27d,
            _ => 20d
        };

        if (sectionCount == 0 && string.IsNullOrEmpty(display.Error) && string.IsNullOrEmpty(hostError))
        {
            _sections.Children.Add(new TextBlock
            {
                Text = "正在加载插件数据…",
                FontFamily = new("Segoe UI, Microsoft YaHei UI"),
                FontSize = 12,
                Foreground = Muted,
                Margin = new(0, 14, 0, 0)
            });
        }
        else
        {
            for (var index = 0; index < sectionCount; index++)
            {
                var section = display.Sections[index];
                if (index > 0)
                {
                    _sections.Children.Add(new Border
                    {
                        Height = 1,
                        Background = Divider,
                        Margin = new(0, compact ? 4 : 6, 0, compact ? 4 : 6),
                        IsHitTestVisible = false
                    });
                }
                _sections.Children.Add(BuildSectionVisual(section, index, primaryFontSize, compact));
            }
        }

        var effectiveError = !string.IsNullOrWhiteSpace(hostError) ? hostError : display.Error;
        _footer.Text = display.Footer;
        _footer.ToolTip = string.IsNullOrEmpty(display.Footer) ? null : display.Footer;
        _footer.Foreground = display.Warning ? Warning : Muted;
        _error.Text = effectiveError ?? "";
        _error.ToolTip = effectiveError;
        _error.Visibility = string.IsNullOrEmpty(effectiveError) ? Visibility.Collapsed : Visibility.Visible;
        _footer.Visibility = string.IsNullOrEmpty(effectiveError) ? Visibility.Visible : Visibility.Collapsed;

        RefreshButton.IsEnabled = SettingsButton.IsEnabled = CloseButton.IsEnabled = !busy;
        var summary = string.Join(" · ", display.Sections.Select(s => $"{s.Label} {s.Primary}"));
        AutomationProperties.SetName(this, string.IsNullOrEmpty(summary) ? display.Title : $"{display.Title} {summary}");
    }

    private UIElement BuildSectionVisual(PluginCardSection section, int index, double primaryFontSize, bool compact)
    {
        var panel = new StackPanel();
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new());
        topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var label = Text(10, Muted, $"ExternalPluginSectionLabel{index}", section.Label);
        topRow.Children.Add(label);

        if (!string.IsNullOrEmpty(section.Badge))
        {
            var badge = Text(9, section.Warning ? Warning : Muted, $"ExternalPluginSectionBadge{index}", section.Badge);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.Margin = new(8, 0, 0, 0);
            badge.ToolTip = section.Badge;
            Grid.SetColumn(badge, 1);
            topRow.Children.Add(badge);
        }
        panel.Children.Add(topRow);

        var primary = Text(primaryFontSize, section.Warning ? Warning : Ink, $"ExternalPluginSectionPrimary{index}", section.Primary);
        primary.FontWeight = FontWeights.Light;
        panel.Children.Add(new Viewbox
        {
            Child = primary,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new(0, compact ? 1 : 2, 0, 0),
            MaxHeight = compact ? 28 : 34
        });

        if (!string.IsNullOrEmpty(section.Secondary))
        {
            var secondary = Text(10, section.Warning ? Warning : Muted, $"ExternalPluginSectionSecondary{index}", section.Secondary);
            secondary.Margin = new(0, compact ? 1 : 2, 0, 0);
            secondary.ToolTip = section.Secondary;
            panel.Children.Add(secondary);
        }

        if (section.Progress is { } progress)
        {
            var clamped = Math.Clamp(progress, 0, 1);
            var bar = new Border
            {
                Height = 2,
                Width = _contentWidth * clamped,
                Background = section.Warning ? Warning : Accent,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            panel.Children.Add(new Border
            {
                Height = 2,
                Background = Track,
                Margin = new(0, compact ? 3 : 5, 0, 0),
                Child = bar
            });
        }
        return panel;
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
