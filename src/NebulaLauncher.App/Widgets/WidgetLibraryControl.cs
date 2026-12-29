using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.App.Widgets;

public sealed class WidgetLibraryControl : UserControl, IDisposable
{
    private readonly DesktopWidgetController _controller;
    private readonly MainViewModel? _model;
    private readonly ExternalPluginController? _externalPlugins;
    private readonly Func<DesktopWidgetKind, bool, Task<bool>> _toggleDesktop;
    private readonly Func<bool>? _isBlocked;
    private readonly Func<Task>? _importExternalPlugin;
    private readonly Action? _openPluginsFolder;
    private readonly Func<ExternalPluginManifest, bool>? _confirmPermissions;
    private readonly Func<ExternalPluginManifest, bool>? _confirmUninstall;
    private readonly List<ModuleRow> _modules = [];
    private readonly StackPanel _rows = new();
    private readonly StackPanel? _externalPluginRows;
    private readonly Button? _importPluginButton;
    private readonly Button? _rescanPluginsButton;
    private readonly Button? _openPluginsFolderButton;
    private readonly TextBlock _summary = new() { FontSize = 11.5, Foreground = Brush("#9AB3C4"), Margin = new(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#E9B380"), Margin = new(0, 4, 0, 0) };
    private ShortcutSettingsControl? _editor;
    private ModuleRow? _editing;
    private string? _localError;
    private bool _active, _subscribed, _disposed;
    private long _generation;

    private sealed record ModuleRow(string Id, string? ShortcutId, string Name, string Description, Func<bool> Enabled,
        Button Toggle, Button? Configure, TextBlock? DetailLabel, Border EditorHost, FrameworkElement Card, string? BuiltInKindName = null);

    public WidgetLibraryControl(DesktopWidgetController controller, MainViewModel? model = null,
        Func<DesktopWidgetKind, bool, Task<bool>>? toggleDesktop = null, Func<bool>? isBlocked = null,
        ExternalPluginController? externalPlugins = null,
        Func<Task>? importExternalPlugin = null,
        Action? openPluginsFolder = null,
        Func<ExternalPluginManifest, bool>? confirmPermissions = null,
        Func<ExternalPluginManifest, bool>? confirmUninstall = null)
    {
        _controller = controller;
        _model = model;
        _externalPlugins = externalPlugins;
        _toggleDesktop = toggleDesktop ?? controller.SetKindEnabledAsync;
        _isBlocked = isBlocked;
        _importExternalPlugin = importExternalPlugin;
        _openPluginsFolder = openPluginsFolder;
        _confirmPermissions = confirmPermissions;
        _confirmUninstall = confirmUninstall;
        AutomationProperties.SetAutomationId(_summary, "ComponentAssemblySummary");
        _rows.Children.Add(_summary);

        if (_externalPlugins is not null)
        {
            AddSectionHeading("外部插件（免重装热装配）", "导入 .zip 插件包或放入本地 plugins 目录即刻生效，修改 Lua 脚本可热重载，无需重装主程序");
            var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 10) };

            _importPluginButton = new Button
            {
                Content = "导入插件…",
                Style = WidgetActionStyles.Primary,
                FontSize = 12,
                MinHeight = 30,
                Padding = new(11, 5, 11, 5),
                Margin = new(0, 0, 8, 4),
                ToolTip = "选择 .zip 插件包或 manifest.json 导入并确认权限"
            };
            AutomationProperties.SetAutomationId(_importPluginButton, "ExternalPluginImportButton");
            _importPluginButton.Click += async (_, _) =>
            {
                if (!_active || _disposed || IsBusy || _importExternalPlugin is null) return;
                _localError = null;
                try { await _importExternalPlugin(); }
                catch (Exception exception) { _localError = exception.Message; }
                if (!_disposed) Refresh();
            };
            toolbar.Children.Add(_importPluginButton);

            _rescanPluginsButton = new Button
            {
                Content = "重新扫描",
                Style = WidgetActionStyles.Quiet,
                FontSize = 12,
                MinHeight = 30,
                Padding = new(10, 5, 10, 5),
                Margin = new(0, 0, 8, 4),
                ToolTip = "重新扫描本地插件目录并热重载 Lua 脚本"
            };
            AutomationProperties.SetAutomationId(_rescanPluginsButton, "ExternalPluginRescanButton");
            _rescanPluginsButton.Click += (_, _) =>
            {
                if (!_active || _disposed || IsBusy) return;
                _localError = null;
                _externalPlugins.ReloadFromDisk();
                Refresh();
            };
            toolbar.Children.Add(_rescanPluginsButton);

            if (_openPluginsFolder is not null)
            {
                _openPluginsFolderButton = new Button
                {
                    Content = "打开插件目录",
                    Style = WidgetActionStyles.Quiet,
                    FontSize = 12,
                    MinHeight = 30,
                    Padding = new(10, 5, 10, 5),
                    Margin = new(0, 0, 0, 4),
                    ToolTip = _externalPlugins.PluginsRootDirectory
                };
                AutomationProperties.SetAutomationId(_openPluginsFolderButton, "ExternalPluginOpenFolderButton");
                _openPluginsFolderButton.Click += (_, _) =>
                {
                    if (!_active || _disposed || IsBusy) return;
                    try { _openPluginsFolder(); }
                    catch (Exception exception) { _localError = exception.Message; Refresh(); }
                };
                toolbar.Children.Add(_openPluginsFolderButton);
            }

            _rows.Children.Add(toolbar);
            _externalPluginRows = new StackPanel();
            _rows.Children.Add(_externalPluginRows);
        }

        AddSectionHeading("桌面小组件", "全关闭时自动卸载桌面宿主与 Lua 脚本引擎，不占后台资源");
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
            AddRow(kind.ToString(), shortcut, name, tooltip, () => _controller.ModuleItem(kind)?.IsVisible == true, geometry,
                () => _toggleDesktop(kind, _controller.ModuleItem(kind)?.IsVisible != true), tooltip, builtInKindName: kind.ToString());
        }

        if (model is not null)
        {
            AddSectionHeading("启动增强组件", "按需装配单应用启动前规则；关闭即释放网络模块与前台窗口钩子");
            AddRow("NetworkRules", null, "Clash 网络环境检查", "未装配时不创建代理连接客户端，启动跳过网络校验",
                () => model.NetworkRulesEnabled,
                "M 12,2 A 10,10 0 1 0 12,22 A 10,10 0 1 0 12,2 M 2.5,12 L 21.5,12 M 12,2 C 15.5,6 15.5,18 12,22 C 8.5,18 8.5,6 12,2",
                () => ChangeComponent(OptionalLauncherComponent.NetworkRules, !model.NetworkRulesEnabled),
                "按应用检查或切换 Clash Verge Rev 代理节点");
            AddRow("InputMethodRules", null, "应用前台固定输入法", "未装配时不安装系统前台窗口监听钩子",
                () => model.InputMethodRulesEnabled,
                "M 2,6 L 22,6 L 22,18 L 2,18 Z M 6,10 L 8,10 M 11,10 L 13,10 M 16,10 L 18,10 M 7,14 L 17,14",
                () => ChangeComponent(OptionalLauncherComponent.InputMethodRules, !model.InputMethodRulesEnabled),
                "切换应用前台时自动切到绑定的输入法");

            AddSectionHeading("系统辅助组件", "按需装配系统级辅助操作；关闭即注销对应全局热键");
            AddRow("ScreenFlip", "flip", "屏幕翻转", "翻转／恢复鼠标所在的屏幕", () => model.ScreenFlipEnabled,
                "M 3,7 L 21,7 L 21,18 L 3,18 Z M 8,3 L 16,3 L 19,5 M 16,1 L 19,5 L 15,5 M 16,22 L 8,22 L 5,20 M 8,20 L 5,20 L 5,24",
                () => ChangeAuxiliary(AuxiliaryFeature.ScreenFlip, !model.ScreenFlipEnabled), "翻转／恢复鼠标所在的屏幕");
            AddRow("ScreenLock", "lock", "临时锁屏", "临时锁定输入", () => model.ScreenLockEnabled,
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

    private bool IsOperationBusy => _isBlocked?.Invoke() == true || _controller.IsSaving || _externalPlugins?.IsSaving == true ||
        _model is { IsSavingAuxiliaryFeatures: true } or { IsSavingComponents: true } or { IsSavingShortcuts: true } or { IsSavingLayout: true };
    private bool IsBusy => IsOperationBusy || _model is { IsRecordingShortcut: true };

    private void AddSectionHeading(string title, string caption)
    {
        var panel = new StackPanel { Margin = new(0, _modules.Count == 0 ? 0 : 8, 0, 8) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#C7DCE8") });
        panel.Children.Add(new TextBlock { Text = caption, FontSize = 10.5, Foreground = Brush("#7E97AA"), Margin = new(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        _rows.Children.Add(panel);
    }

    private void Refresh()
    {
        if (_disposed) return;
        var enabledCount = 0;
        var visibleBuiltInCount = 0;
        foreach (var module in _modules)
        {
            var enabled = module.Enabled();
            var replacedByExternal = module.BuiltInKindName is not null &&
                _externalPlugins?.ReplacesBuiltIn(module.BuiltInKindName) == true &&
                !enabled;
            module.Card.Visibility = replacedByExternal ? Visibility.Collapsed : Visibility.Visible;
            if (replacedByExternal) continue;

            visibleBuiltInCount++;
            if (enabled) enabledCount++;
            module.Toggle.Content = enabled ? "关闭" : "启用";
            module.Toggle.IsEnabled = !IsBusy;
            module.Toggle.Style = enabled ? WidgetActionStyles.Quiet : WidgetActionStyles.Primary;
            AutomationProperties.SetName(module.Toggle, (enabled ? "关闭" : "启用") + module.Name);
            if (module.Configure is not null) module.Configure.IsEnabled = !IsBusy;
            if (module.DetailLabel is not null)
            {
                if (module.ShortcutId is not null && _model is not null)
                {
                    var label = _model.GetWidgetShortcut(module.ShortcutId).Label;
                    module.DetailLabel.Text = label; module.DetailLabel.ToolTip = label;
                }
                else
                {
                    var statusText = enabled ? "已装配 · " + module.Description : "未装配 · " + module.Description;
                    module.DetailLabel.Text = statusText; module.DetailLabel.ToolTip = statusText;
                }
            }
        }

        var externalTotal = 0;
        var externalEnabled = 0;
        if (_externalPlugins is not null && _externalPluginRows is not null)
        {
            if (_importPluginButton is not null) _importPluginButton.IsEnabled = !IsBusy && _importExternalPlugin is not null;
            if (_rescanPluginsButton is not null) _rescanPluginsButton.IsEnabled = !IsBusy;
            if (_openPluginsFolderButton is not null) _openPluginsFolderButton.IsEnabled = !IsBusy;
            RebuildExternalPluginCards(out externalTotal, out externalEnabled);
        }

        var totalModules = visibleBuiltInCount + externalTotal;
        var totalEnabled = enabledCount + externalEnabled;
        _summary.Text = $"已装配 {totalEnabled} / {totalModules} 个可选组件 · 主程序仅保留轻量启动核心，未装配模块不驻留后台。";
        // Recording updates model state synchronously: keep the current control, focus and key-release ownership.
        if (_editor is not null) _editor.IsEnabled = !IsOperationBusy;
        _error.Text = _localError ?? _externalPlugins?.Error ?? _controller.Error ?? "";
        _error.Visibility = string.IsNullOrEmpty(_error.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RebuildExternalPluginCards(out int totalCount, out int enabledCount)
    {
        totalCount = 0;
        enabledCount = 0;
        if (_externalPlugins is null || _externalPluginRows is null) return;

        _externalPluginRows.Children.Clear();
        var installed = _externalPlugins.Installed;
        totalCount = installed.Count;

        if (installed.Count == 0)
        {
            _externalPluginRows.Children.Add(new Border
            {
                Background = Brush("#55152028"),
                BorderBrush = Brush("#2A4452"),
                BorderThickness = new(1),
                Padding = new(14, 12, 14, 12),
                Margin = new(0, 0, 0, 12),
                Child = new TextBlock
                {
                    Text = "尚未安装外部插件。点击“导入插件…”选择 .zip 插件包或 manifest.json，即可免重装扩展功能。",
                    FontSize = 11.5,
                    Foreground = Brush("#8FA6B5"),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        else
        {
            foreach (var plugin in installed)
            {
                var enabled = _externalPlugins.IsEnabled(plugin.Manifest.Id);
                if (enabled) enabledCount++;
                _externalPluginRows.Children.Add(BuildExternalPluginCard(plugin, enabled));
            }
        }

        foreach (var warning in _externalPlugins.DiscoveryWarnings)
        {
            _externalPluginRows.Children.Add(new TextBlock
            {
                Text = "⚠ " + warning,
                FontSize = 10.5,
                Foreground = Brush("#E5BF91"),
                Margin = new(2, 0, 2, 6),
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private FrameworkElement BuildExternalPluginCard(InstalledExternalPlugin plugin, bool enabled)
    {
        var manifest = plugin.Manifest;
        var needsApproval = _externalPlugins!.RequiresPermissionApproval(manifest.Id);

        var header = new Grid();
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var symbol = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 12,2 L 15,8 L 21,9 L 16.5,13.5 L 17.8,20 L 12,16.8 L 6.2,20 L 7.5,13.5 L 3,9 L 9,8 Z"),
            Stroke = Brush("#88C4C8"),
            StrokeThickness = 1.4,
            Width = 24,
            Height = 24,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new Border
        {
            Child = symbol,
            Width = 42,
            Height = 42,
            Background = Brush("#14252E"),
            BorderBrush = Brush("#2E4D59"),
            BorderThickness = new(0, 0, 1, 1),
            Margin = new(0, 0, 12, 0)
        });

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal };
        titleLine.Children.Add(new TextBlock
        {
            Text = manifest.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleLine.Children.Add(new TextBlock
        {
            Text = $"  v{manifest.Version} · 外部插件",
            FontSize = 10.5,
            Foreground = Brush("#7BA7B5"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new(0, 0, 0, 1)
        });
        labels.Children.Add(titleLine);

        var descText = string.IsNullOrWhiteSpace(manifest.Description)
            ? (enabled ? "已装配 · 外部热加载插件" : "未装配 · 外部热加载插件")
            : manifest.Description;
        labels.Children.Add(new TextBlock
        {
            Text = descText,
            FontSize = 10.5,
            Foreground = Brush("#91A6B8"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = descText,
            Margin = new(0, 3, 0, 0)
        });

        var permText = (needsApproval ? "需确认权限 · " : "") + string.Join(" · ", manifest.Permissions.DescribePermissions());
        labels.Children.Add(new TextBlock
        {
            Text = permText,
            FontSize = 9.5,
            Foreground = needsApproval ? Brush("#E5BF91") : Brush("#6F8899"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = permText,
            Margin = new(0, 2, 0, 0)
        });
        Grid.SetColumn(labels, 1);
        header.Children.Add(labels);

        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var uninstall = new Button
        {
            Content = "卸载",
            Style = WidgetActionStyles.Quiet,
            FontSize = 12,
            MinHeight = 30,
            Padding = new(9, 6, 9, 6),
            Margin = new(0, 0, 8, 4),
            IsEnabled = !IsBusy
        };
        AutomationProperties.SetAutomationId(uninstall, "ExternalPluginUninstall_" + manifest.Id);
        AutomationProperties.SetName(uninstall, "卸载" + manifest.Name);
        uninstall.Click += async (_, _) =>
        {
            if (!_active || _disposed || IsBusy) return;
            if (_confirmUninstall is not null && !_confirmUninstall(manifest)) return;
            var generation = _generation;
            _localError = null;
            await _externalPlugins.UninstallAsync(manifest.Id);
            if (!_disposed && _active && generation == _generation) Refresh();
        };
        actions.Children.Add(uninstall);

        var toggle = new Button
        {
            Content = enabled ? "关闭" : "启用",
            Style = enabled ? WidgetActionStyles.Quiet : WidgetActionStyles.Primary,
            MinWidth = 62,
            FontSize = 12,
            MinHeight = 30,
            Padding = new(10, 6, 10, 6),
            Margin = new(0, 0, 0, 4),
            IsEnabled = !IsBusy
        };
        AutomationProperties.SetAutomationId(toggle, "ExternalPluginToggle_" + manifest.Id);
        AutomationProperties.SetName(toggle, (enabled ? "关闭" : "启用") + manifest.Name);
        toggle.Click += async (_, _) =>
        {
            if (!_active || _disposed || IsBusy) return;
            var generation = _generation;
            _localError = null;
            var targetEnabled = !enabled;
            var approve = false;
            if (targetEnabled && _externalPlugins.RequiresPermissionApproval(manifest.Id))
            {
                if (_confirmPermissions is not null && !_confirmPermissions(manifest)) return;
                approve = true;
            }
            await _externalPlugins.SetEnabledAsync(manifest.Id, targetEnabled, approvePermissions: approve);
            if (!_disposed && _active && generation == _generation) Refresh();
        };
        actions.Children.Add(toggle);

        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);

        header.SizeChanged += (_, _) =>
        {
            var compact = header.ActualWidth < 390;
            Grid.SetColumn(actions, compact ? 0 : 2);
            Grid.SetRow(actions, compact ? 1 : 0);
            Grid.SetColumnSpan(actions, compact ? 3 : 1);
            actions.Margin = compact ? new(0, 10, 0, 0) : new(0);
        };

        var card = new WidgetFrame
        {
            Child = header,
            Padding = new(16),
            Margin = new(0, 0, 0, 12),
            Background = Brush("#A6182630"),
            BorderBrush = Brush("#3E6A7885")
        };
        AutomationProperties.SetAutomationId(card, "ExternalPluginCard_" + manifest.Id);
        return card;
    }

    private async Task<bool> ChangeAuxiliary(AuxiliaryFeature feature, bool enabled)
    {
        if (_model is null) return false;
        var result = await _model.SetAuxiliaryFeatureEnabledAsync(feature, enabled);
        if (!result) _localError = _model.AuxiliaryFeatureStatus;
        return result;
    }

    private async Task<bool> ChangeComponent(OptionalLauncherComponent component, bool enabled)
    {
        if (_model is null) return false;
        var result = await _model.SetOptionalComponentEnabledAsync(component, enabled);
        if (!result) _localError = _model.ComponentStatus;
        return result;
    }

    private void AddRow(string id, string? shortcutId, string name, string description, Func<bool> enabled, string geometry,
        Func<Task<bool>> toggleAction, string tooltip, string? builtInKindName = null)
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
        TextBlock? detailLabel = null;
        if (_model is not null)
        {
            detailLabel = new TextBlock { FontSize = 10, Foreground = Brush("#91A6B8"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 4, 0, 0) };
            AutomationProperties.SetAutomationId(detailLabel, (shortcutId is not null ? "WidgetShortcutLabel" : "WidgetDetailLabel") + id);
            labels.Children.Add(detailLabel);
        }
        Grid.SetColumn(labels, 1); header.Children.Add(labels);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right };
        Button? configure = null;
        if (_model is not null && shortcutId is not null)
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
        var body = new StackPanel(); body.Children.Add(header); body.Children.Add(editorHost);
        var card = new WidgetFrame { Child = body, Padding = new(16), Margin = new(0, 0, 0, 12),
            Background = Brush("#A619252E"), BorderBrush = Brush("#3B617782") };
        AutomationProperties.SetAutomationId(card, "WidgetCard" + id);
        var module = new ModuleRow(id, shortcutId, name, description, enabled, toggle, configure, detailLabel, editorHost, card, builtInKindName);
        _modules.Add(module);
        if (configure is not null && shortcutId is not null) configure.Click += (_, _) =>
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
        _rows.Children.Add(card);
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
    private void Subscribe()
    {
        if (_subscribed || _disposed) return;
        _controller.Changed += Changed;
        if (_externalPlugins is not null) _externalPlugins.Changed += Changed;
        if (_model is not null) _model.PropertyChanged += ModelChanged;
        _subscribed = true;
    }
    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _controller.Changed -= Changed;
        if (_externalPlugins is not null) _externalPlugins.Changed -= Changed;
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
        _subscribed = false;
    }
    public void Dispose() { CloseShortcutEditor(); Unsubscribe(); _disposed = true; _generation++; }
    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
