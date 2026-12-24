using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

public sealed class WidgetLibraryControl : UserControl, IDisposable
{
    private readonly DesktopWidgetController _controller;
    private readonly MainViewModel? _model;
    private readonly Func<DesktopWidgetKind, bool, Task<bool>> _toggleDesktop;
    private readonly Func<bool>? _isBlocked;
    private readonly List<ModuleRow> _modules = [];
    private readonly StackPanel _rows = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#E9B380"), Margin = new(0, 4, 0, 0) };
    private ShortcutSettingsControl? _editor;
    private ModuleRow? _editing;
    private string? _localError;
    private bool _active, _subscribed, _disposed;
    private long _generation;

    private sealed record ModuleRow(string Id, string ShortcutId, string Name, Func<bool> Enabled,
        Button Toggle, Button? Configure, TextBlock? ShortcutLabel, Border EditorHost);

    public WidgetLibraryControl(DesktopWidgetController controller, MainViewModel? model = null,
        Func<DesktopWidgetKind, bool, Task<bool>>? toggleDesktop = null, Func<bool>? isBlocked = null)
    {
        _controller = controller; _model = model;
        _toggleDesktop = toggleDesktop ?? controller.SetKindEnabledAsync; _isBlocked = isBlocked;
        foreach (var kind in Enum.GetValues<DesktopWidgetKind>())
        {
            var (name, shortcut, geometry, tooltip) = kind switch
            {
                DesktopWidgetKind.Timer => ("时长倒计时", "timer-widget", "M 12,2 A 10,10 0 1 1 11.99,2 M 12,6 L 12,12 L 17,15", "启用后在桌面浮窗内设置参数"),
                DesktopWidgetKind.Date => ("日期倒计时", "date-widget", "M 4,5 L 20,5 L 20,21 L 4,21 Z M 4,10 L 20,10 M 8,2 L 8,7 M 16,2 L 16,7", "启用后在桌面浮窗内设置参数"),
                DesktopWidgetKind.SystemStatus => ("系统状态", "system-status-widget", "M 3,3 L 21,3 L 21,18 L 3,18 Z M 8,22 L 16,22 M 12,18 L 12,22 M 5,12 L 8,12 L 10,7 L 13,15 L 16,10 L 19,10", "CPU · 内存 · 上传 / 下载"),
                DesktopWidgetKind.AudioSpectrum => ("音频频谱", "audio-spectrum-widget", "M 3,10 L 3,14 M 7,6 L 7,18 M 11,3 L 11,21 M 15,7 L 15,17 M 19,10 L 19,14", "跟随系统播放声音"),
                DesktopWidgetKind.AiUsage => ("AI 额度", "ai-usage-widget", "M 12,2 L 15,9 L 22,12 L 15,15 L 12,22 L 9,15 L 2,12 L 9,9 Z M 5,20 L 19,20", "Gemini 订阅配额 · DeepSeek API 余额"),
                _ => throw new InvalidOperationException("不支持的小组件类型。")
            };
            AddRow(kind.ToString(), shortcut, name, () => _controller.ModuleItem(kind)?.IsVisible == true, geometry,
                () => _toggleDesktop(kind, _controller.ModuleItem(kind)?.IsVisible != true), tooltip);
        }
        if (model is not null)
        {
            AddRow("ScreenFlip", "flip", "屏幕翻转", () => model.ScreenFlipEnabled,
                "M 3,7 L 21,7 L 21,18 L 3,18 Z M 8,3 L 16,3 L 19,5 M 16,1 L 19,5 L 15,5 M 16,22 L 8,22 L 5,20 M 8,20 L 5,20 L 5,24",
                () => ChangeAuxiliary(AuxiliaryFeature.ScreenFlip, !model.ScreenFlipEnabled), "翻转／恢复鼠标所在的屏幕");
            AddRow("ScreenLock", "lock", "临时锁屏", () => model.ScreenLockEnabled,
                "M 6,10 L 18,10 L 18,22 L 6,22 Z M 8,10 L 8,6 A 4,4 0 0 1 16,6 L 16,10 M 12,15 L 12,18",
                () => ChangeAuxiliary(AuxiliaryFeature.ScreenLock, !model.ScreenLockEnabled), "临时锁定输入");
        }
        var content = new StackPanel(); content.Children.Add(_rows); content.Children.Add(_error);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new(0, 0, 6, 0) };
        Loaded += (_, _) => { if (_active) Subscribe(); Refresh(); };
        Unloaded += (_, _) => { CloseShortcutEditor(); Unsubscribe(); _generation++; };
        Refresh();
    }

    public FrameworkElement SnapshotSurface => this;
    public void SetPanelActive(bool active)
    {
        if (_disposed || active == _active) return;
        _active = active; _generation++;
        if (active) { Subscribe(); Refresh(); }
        else { CloseShortcutEditor(); Unsubscribe(); }
    }

    private bool IsOperationBusy => _isBlocked?.Invoke() == true || _controller.IsSaving ||
        _model is { IsSavingAuxiliaryFeatures: true } or { IsSavingShortcuts: true } or { IsSavingLayout: true };
    private bool IsBusy => IsOperationBusy || _model is { IsRecordingShortcut: true };

    private void Refresh()
    {
        if (_disposed) return;
        foreach (var module in _modules)
        {
            var enabled = module.Enabled();
            module.Toggle.Content = enabled ? "关闭" : "启用";
            module.Toggle.IsEnabled = !IsBusy;
            module.Toggle.Style = enabled ? WidgetActionStyles.Quiet : WidgetActionStyles.Primary;
            AutomationProperties.SetName(module.Toggle, (enabled ? "关闭" : "启用") + module.Name);
            if (module.Configure is not null) module.Configure.IsEnabled = !IsBusy;
            if (module.ShortcutLabel is not null && _model is not null)
            {
                var label = _model.GetWidgetShortcut(module.ShortcutId).Label;
                module.ShortcutLabel.Text = label; module.ShortcutLabel.ToolTip = label;
            }
        }
        // Recording updates model state synchronously: keep the current control, focus and key-release ownership.
        if (_editor is not null) _editor.IsEnabled = !IsOperationBusy;
        _error.Text = _localError ?? _controller.Error ?? "";
        _error.Visibility = string.IsNullOrEmpty(_error.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task<bool> ChangeAuxiliary(AuxiliaryFeature feature, bool enabled)
    {
        if (_model is null) return false;
        var result = await _model.SetAuxiliaryFeatureEnabledAsync(feature, enabled);
        if (!result) _localError = _model.AuxiliaryFeatureStatus;
        return result;
    }

    private void AddRow(string id, string shortcutId, string name, Func<bool> enabled, string geometry,
        Func<Task<bool>> toggleAction, string tooltip)
    {
        var header = new Grid();
        header.RowDefinitions.Add(new() { Height = GridLength.Auto }); header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var symbol = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry), Stroke = Brush("#91B9BE"), StrokeThickness = 1.4,
            Width = 26, Height = 26, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new Border { Child = symbol, Width = 42, Height = 42, Background = Brush("#14232B"),
            BorderBrush = Brush("#2C4651"), BorderThickness = new(0, 0, 1, 1), Margin = new(0, 0, 12, 0) });
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        labels.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        TextBlock? shortcutLabel = null;
        if (_model is not null)
        {
            shortcutLabel = new TextBlock { FontSize = 10, Foreground = Brush("#91A6B8"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 4, 0, 0) };
            AutomationProperties.SetAutomationId(shortcutLabel, "WidgetShortcutLabel" + id); labels.Children.Add(shortcutLabel);
        }
        Grid.SetColumn(labels, 1); header.Children.Add(labels);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right };
        Button? configure = null;
        if (_model is not null)
        {
            configure = new Button { Content = "配置快捷键", FontSize = 12, Padding = new(9, 6, 9, 6), MinHeight = 30, Margin = new(0, 0, 8, 4) };
            configure.Style = WidgetActionStyles.Quiet;
            AutomationProperties.SetAutomationId(configure, "WidgetShortcut" + id);
            AutomationProperties.SetName(configure, name + "配置快捷键"); actions.Children.Add(configure);
        }
        var toggle = new Button { MinWidth = 62, FontSize = 12, MinHeight = 30, Padding = new(10, 6, 10, 6), ToolTip = tooltip, Margin = new(0, 0, 0, 4) };
        AutomationProperties.SetAutomationId(toggle, "WidgetToggle" + id); actions.Children.Add(toggle);
        Grid.SetColumn(actions, 2); header.Children.Add(actions);
        header.SizeChanged += (_, _) =>
        {
            var compact = header.ActualWidth < 390 && _model is not null;
            Grid.SetColumn(actions, compact ? 0 : 2); Grid.SetRow(actions, compact ? 1 : 0);
            Grid.SetColumnSpan(actions, compact ? 3 : 1); actions.Margin = compact ? new(0, 10, 0, 0) : new(0);
        };
        var editorHost = new Border { BorderBrush = Brush("#253B4C"), BorderThickness = new(0, 1, 0, 0), Padding = new(0, 14, 0, 0), Margin = new(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        var module = new ModuleRow(id, shortcutId, name, enabled, toggle, configure, shortcutLabel, editorHost);
        _modules.Add(module);
        if (configure is not null) configure.Click += (_, _) =>
        {
            if (!_active || _disposed || IsBusy) return;
            if (ReferenceEquals(_editing, module)) { CloseShortcutEditor(); return; }
            CloseShortcutEditor();
            _editor = new ShortcutSettingsControl { DataContext = _model };
            _editor.ConfigureForWidget(shortcutId); _editing = module;
            editorHost.Child = _editor; editorHost.Visibility = Visibility.Visible; configure.Content = "收起配置";
            Dispatcher.BeginInvoke(new Action(() => { if (_active && ReferenceEquals(_editing, module)) editorHost.BringIntoView(); }));
        };
        toggle.Click += async (_, _) =>
        {
            if (!_active || _disposed || IsBusy) return;
            var generation = _generation; _localError = null;
            try { await toggleAction(); }
            catch (Exception exception) { if (_active && generation == _generation) _localError = exception.Message; }
            if (!_disposed && _active && generation == _generation) Refresh();
        };
        var body = new StackPanel(); body.Children.Add(header); body.Children.Add(editorHost);
        var card = new WidgetFrame { Child = body, Padding = new(16), Margin = new(0, 0, 0, 12),
            Background = Brush("#A619252E"), BorderBrush = Brush("#3B617782") };
        AutomationProperties.SetAutomationId(card, "WidgetCard" + id); _rows.Children.Add(card);
    }

    public bool CloseShortcutEditor()
    {
        if (_editor is null) return false;
        _editor.Dispose(); _editor = null;
        if (_editing is { } module)
        {
            module.EditorHost.Child = null; module.EditorHost.Visibility = Visibility.Collapsed;
            if (module.Configure is not null) module.Configure.Content = "配置快捷键";
        }
        _editing = null; return true;
    }

    private void Changed(object? sender, EventArgs e)
    {
        if (_disposed || !_subscribed) return;
        if (Dispatcher.CheckAccess()) Refresh(); else Dispatcher.BeginInvoke(new Action(() => { if (_active) Refresh(); }));
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e) => Changed(sender, EventArgs.Empty);
    private void Subscribe() { if (_subscribed || _disposed) return; _controller.Changed += Changed; if (_model is not null) _model.PropertyChanged += ModelChanged; _subscribed = true; }
    private void Unsubscribe() { if (!_subscribed) return; _controller.Changed -= Changed; if (_model is not null) _model.PropertyChanged -= ModelChanged; _subscribed = false; }
    public void Dispose() { CloseShortcutEditor(); Unsubscribe(); _disposed = true; _generation++; }
    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
