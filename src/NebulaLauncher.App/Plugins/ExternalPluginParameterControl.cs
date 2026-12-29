using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.App.Plugins;

/// <summary>Auto-generated declarative parameter editor for any external plugin manifest.</summary>
internal sealed class ExternalPluginParameterControl : StackPanel
{
    private readonly ExternalPluginManifest _manifest;
    private readonly ISecretProtector? _secrets;
    private readonly TextBox _title = new() { MaxLength = 60 };
    private readonly Dictionary<string, FrameworkElement> _inputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> _clearSecrets = new(StringComparer.Ordinal);
    private readonly TextBlock _error = new()
    {
        Foreground = Brush("#F0B985"),
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Margin = new(0, 10, 0, 0),
        Visibility = Visibility.Collapsed
    };

    public ExternalPluginParameterControl(
        ExternalPluginManifest manifest,
        ExternalPluginInstanceState state,
        ISecretProtector? secrets,
        Action? onReloadScript = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(state);
        _manifest = manifest;
        _secrets = secrets;
        Margin = new(0, 0, 10, 0);

        Children.Add(new TextBlock
        {
            Text = "插件设置",
            FontSize = 16,
            FontWeight = FontWeights.Medium,
            Foreground = Brush("#DFE9ED")
        });
        Children.Add(new TextBlock
        {
            Text = $"{manifest.Name} · v{manifest.Version} · 外部热加载插件",
            FontSize = 11,
            Foreground = Brush("#8DA3AE"),
            Margin = new(0, 3, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });
        Children.Add(new Border { Height = 1, Background = Brush("#304650"), Margin = new(0, 0, 0, 6) });

        _title.Style = WidgetEditorStyles.TextBox;
        _title.Text = string.IsNullOrWhiteSpace(state.Title) ? manifest.Name : state.Title;
        AutomationProperties.SetName(_title, "插件标题");
        AutomationProperties.SetAutomationId(_title, "ExternalPluginTitle");
        Children.Add(Label("显示名称"));
        Children.Add(_title);

        foreach (var field in manifest.Settings)
        {
            var currentValue = state.Settings is not null && state.Settings.TryGetValue(field.Key, out var stored)
                ? stored
                : field.Default ?? "";
            AddField(field, currentValue, state);
        }

        Children.Add(new Border { Height = 1, Background = Brush("#253944"), Margin = new(0, 12, 0, 8) });
        Children.Add(new TextBlock
        {
            Text = "已声明权限",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("#9BB1BF")
        });
        foreach (var line in manifest.Permissions.DescribePermissions())
        {
            Children.Add(new TextBlock
            {
                Text = "• " + line,
                FontSize = 10.5,
                Foreground = Brush("#7E97AA"),
                Margin = new(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (onReloadScript is not null)
        {
            ReloadScriptButton = new Button
            {
                Content = "重载脚本（无需重装）",
                Style = WidgetActionStyles.Quiet,
                FontSize = 12,
                Padding = new(12, 6, 12, 6),
                Margin = new(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetAutomationId(ReloadScriptButton, "ExternalPluginReloadScript");
            ReloadScriptButton.Click += (_, _) => onReloadScript();
            Children.Add(ReloadScriptButton);
        }

        Children.Add(_error);
    }

    public Button? ReloadScriptButton { get; }

    public void ShowError(string? message)
    {
        _error.Text = message ?? "";
        _error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    public bool TryGetDraft(ExternalPluginInstanceState current, out ExternalPluginInstanceState draft)
    {
        draft = current;
        var title = _title.Text.Trim();
        if (title.Length is < 1 or > 60 || title.Any(char.IsControl))
        {
            ShowError("显示名称应为 1 至 60 个有效字符。");
            return false;
        }

        var nextSettings = new Dictionary<string, string>(current.Settings ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var nextSecrets = new Dictionary<string, string>(current.ProtectedSecrets ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal);

        foreach (var field in _manifest.Settings)
        {
            if (!_inputs.TryGetValue(field.Key, out var control)) continue;
            switch (field.Type)
            {
                case ExternalPluginSettingType.Text:
                    var text = ((TextBox)control).Text.Trim();
                    if (text.Length > 260 || text.Any(char.IsControl))
                    {
                        ShowError($"{field.Label} 长度不能超过 260 且不能包含控制字符。");
                        return false;
                    }
                    nextSettings[field.Key] = text;
                    break;

                case ExternalPluginSettingType.Integer:
                    var rawInt = ((TextBox)control).Text.Trim();
                    if (!int.TryParse(rawInt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
                        (field.Min is { } min && parsed < min) ||
                        (field.Max is { } max && parsed > max))
                    {
                        var range = field.Min is not null && field.Max is not null ? $"（{field.Min} 至 {field.Max}）" : "";
                        ShowError($"{field.Label} 应为有效整数{range}。");
                        return false;
                    }
                    nextSettings[field.Key] = parsed.ToString(CultureInfo.InvariantCulture);
                    break;

                case ExternalPluginSettingType.Boolean:
                    nextSettings[field.Key] = ((CheckBox)control).IsChecked == true ? "true" : "false";
                    break;

                case ExternalPluginSettingType.Select:
                    var selected = ((ComboBox)control).SelectedItem as string;
                    if (string.IsNullOrEmpty(selected))
                    {
                        ShowError($"请选择 {field.Label}。");
                        return false;
                    }
                    nextSettings[field.Key] = selected;
                    break;

                case ExternalPluginSettingType.Secret:
                    var clear = _clearSecrets.TryGetValue(field.Key, out var clearBox) && clearBox.IsChecked == true;
                    var rawSecret = ((PasswordBox)control).Password.Trim();
                    if (!clear && rawSecret.Any(char.IsControl))
                    {
                        ShowError($"{field.Label} 不能包含换行或控制字符。");
                        return false;
                    }
                    if (clear)
                    {
                        nextSecrets.Remove(field.Key);
                    }
                    else if (rawSecret.Length > 0)
                    {
                        if (_secrets is null)
                        {
                            ShowError("当前模式无法加密保存密钥。");
                            return false;
                        }
                        try
                        {
                            nextSecrets[field.Key] = _secrets.Protect(rawSecret);
                        }
                        catch (Exception exception)
                        {
                            ShowError("密钥加密失败：" + exception.Message);
                            return false;
                        }
                    }
                    break;
            }
        }

        draft = current with
        {
            Title = title,
            Settings = nextSettings,
            ProtectedSecrets = nextSecrets
        };
        ShowError(null);
        return true;
    }

    private void AddField(ExternalPluginSettingField field, string currentValue, ExternalPluginInstanceState state)
    {
        switch (field.Type)
        {
            case ExternalPluginSettingType.Boolean:
                var check = new CheckBox
                {
                    Content = field.Label,
                    Style = WidgetEditorStyles.CheckBox,
                    IsChecked = string.Equals(currentValue, "true", StringComparison.OrdinalIgnoreCase) || currentValue == "1"
                };
                AutomationProperties.SetAutomationId(check, "PluginSetting_" + field.Key);
                _inputs[field.Key] = check;
                Children.Add(check);
                AddHint(field.Description);
                break;

            case ExternalPluginSettingType.Integer:
                Children.Add(Label(field.Label));
                var numBox = new TextBox
                {
                    Style = WidgetEditorStyles.TextBox,
                    Width = 96,
                    MaxLength = 10,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Text = currentValue
                };
                AutomationProperties.SetName(numBox, field.Label);
                AutomationProperties.SetAutomationId(numBox, "PluginSetting_" + field.Key);
                _inputs[field.Key] = numBox;
                Children.Add(numBox);
                AddHint(field.Description);
                break;

            case ExternalPluginSettingType.Select:
                Children.Add(Label(field.Label));
                var combo = new ComboBox
                {
                    ItemsSource = field.Options,
                    SelectedItem = field.Options.FirstOrDefault(o => string.Equals(o, currentValue, StringComparison.Ordinal)) ?? field.Options.FirstOrDefault(),
                    Background = Brush("#15212A"),
                    Foreground = Brush("#E1EBEF"),
                    BorderBrush = Brush("#3B535D"),
                    Padding = new(8, 6, 8, 6),
                    FontSize = 13
                };
                AutomationProperties.SetName(combo, field.Label);
                AutomationProperties.SetAutomationId(combo, "PluginSetting_" + field.Key);
                _inputs[field.Key] = combo;
                Children.Add(combo);
                AddHint(field.Description);
                break;

            case ExternalPluginSettingType.Secret:
                Children.Add(Label(field.Label));
                var pwd = new PasswordBox { Style = WidgetEditorStyles.PasswordBox, MaxLength = 512 };
                AutomationProperties.SetName(pwd, field.Label);
                AutomationProperties.SetAutomationId(pwd, "PluginSetting_" + field.Key);
                _inputs[field.Key] = pwd;
                Children.Add(pwd);

                var hasSecret = state.ProtectedSecrets is not null &&
                    state.ProtectedSecrets.TryGetValue(field.Key, out var cipher) &&
                    !string.IsNullOrWhiteSpace(cipher);
                AddHint(hasSecret
                    ? "已保存密钥（当前用户 DPAPI 加密，脚本无法读取明文）；留空保留原值。"
                    : (field.Description ?? "未保存密钥；填写后将以当前用户 DPAPI 加密保存。"));
                if (hasSecret)
                {
                    var clear = new CheckBox { Content = $"清除已保存的 {field.Label}", Style = WidgetEditorStyles.CheckBox };
                    AutomationProperties.SetAutomationId(clear, "PluginClearSecret_" + field.Key);
                    _clearSecrets[field.Key] = clear;
                    Children.Add(clear);
                }
                break;

            default:
                Children.Add(Label(field.Label));
                var textBox = new TextBox { Style = WidgetEditorStyles.TextBox, MaxLength = 260, Text = currentValue };
                AutomationProperties.SetName(textBox, field.Label);
                AutomationProperties.SetAutomationId(textBox, "PluginSetting_" + field.Key);
                _inputs[field.Key] = textBox;
                Children.Add(textBox);
                AddHint(field.Description);
                break;
        }
    }

    private void AddHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            Foreground = Brush("#8FA5B5"),
            Margin = new(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Brush("#9BB1BF"),
        Margin = new(0, 8, 0, 6)
    };

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
