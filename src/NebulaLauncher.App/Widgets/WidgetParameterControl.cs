using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

internal sealed class WidgetParameterControl : StackPanel
{
    private readonly TextBox _title = new() { MaxLength = 80 };
    private readonly TextBox _hours = new() { Width = 66, MaxLength = 3 };
    private readonly TextBox _minutes = new() { Width = 66, MaxLength = 2 };
    private readonly TextBox _seconds = new() { Width = 66, MaxLength = 2 };
    private readonly DatePicker _date = new() { SelectedDateFormat = DatePickerFormat.Short, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _error = new() { Foreground = Brush("#F0B985"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly DesktopWidgetKind _kind;
    private readonly ListBox _skin = new() { BorderThickness = new(0), Background = Brushes.Transparent,
        MaxHeight = 132, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly string? _initialSkinId;
    private readonly ISecretProtector? _secrets;
    private readonly TextBox _refreshMinutes = new() { Width = 84, MaxLength = 4, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _geminiEnabled = new() { Content = "启用 Gemini 配额查询（agy CLI）" };
    private readonly TextBox _agyPath = new() { MaxLength = 260 };
    private readonly CheckBox _deepSeekEnabled = new() { Content = "启用 DeepSeek API 余额查询" };
    private readonly PasswordBox _deepSeekApiKey = new() { MaxLength = 512 };
    private readonly CheckBox _clearDeepSeekKey = new() { Content = "清除已保存的 DeepSeek 密钥" };
    private sealed record SkinChoice(string? Id, string Name);

    public WidgetParameterControl(DesktopWidget item, ISecretProtector? secrets = null)
    {
        _kind = item.Kind;
        _initialSkinId = item.AudioSpectrumSkinId;
        _secrets = secrets;
        foreach (var input in new[] { _title, _hours, _minutes, _seconds, _refreshMinutes, _agyPath }) input.Style = WidgetEditorStyles.TextBox;
        _deepSeekApiKey.Style = WidgetEditorStyles.PasswordBox;
        _geminiEnabled.Style = _deepSeekEnabled.Style = _clearDeepSeekKey.Style = WidgetEditorStyles.CheckBox;
        Children.Add(new TextBlock { Text = "组件设置", FontSize = 16, FontWeight = FontWeights.Medium, Foreground = Brush("#DFE9ED"), Margin = new(0, 0, 0, 12) });
        Children.Add(new Border { Height = 1, Background = Brush("#304650"), Margin = new(0, 0, 0, 8) });
        Children.Add(Label("名称")); Children.Add(_title);
        AutomationProperties.SetName(_title, "小组件名称"); AutomationProperties.SetAutomationId(_title, "WidgetTitle");
        _title.Text = item.Title;
        if (_kind == DesktopWidgetKind.Timer)
        {
            Children.Add(Label("倒计时时长"));
            var duration = new StackPanel { Orientation = Orientation.Horizontal };
            AddNumber(duration, _hours, "时", "WidgetHours");
            AddNumber(duration, _minutes, "分", "WidgetMinutes");
            AddNumber(duration, _seconds, "秒", "WidgetSeconds");
            _hours.Text = (item.DurationSeconds / 3600).ToString(CultureInfo.InvariantCulture);
            _minutes.Text = (item.DurationSeconds / 60 % 60).ToString(CultureInfo.InvariantCulture);
            _seconds.Text = (item.DurationSeconds % 60).ToString(CultureInfo.InvariantCulture);
            Children.Add(duration);
            Children.Add(new TextBlock { Text = "修改时长后暂停并重置计时。", FontSize = 11, Foreground = Brush("#91A7B7"), Margin = new(0, 9, 0, 0), TextWrapping = TextWrapping.Wrap });
        }
        else if (_kind == DesktopWidgetKind.Date)
        {
            Children.Add(Label("目标日期"));
            _date.Background = Brush("#15212A"); _date.Foreground = Brush("#E1EBEF"); _date.BorderThickness = new(0);
            _date.Resources[typeof(DatePickerTextBox)] = new Style(typeof(DatePickerTextBox), WidgetEditorStyles.TextBox);
            _date.SelectedDate = item.TargetDate?.ToDateTime(TimeOnly.MinValue);
            AutomationProperties.SetName(_date, "目标日期"); AutomationProperties.SetAutomationId(_date, "WidgetDate");
            Children.Add(_date);
        }
        else if (_kind == DesktopWidgetKind.AudioSpectrum)
        {
            Children.Add(Label("皮肤"));
            var choices = AudioSpectrumSkins.All.Select(skin => new SkinChoice(skin.Id, skin.Name)).ToList();
            if (!AudioSpectrumSkins.IsKnown(item.AudioSpectrumSkinId))
                choices.Insert(0, new(item.AudioSpectrumSkinId, "原皮肤暂不可用（保留选择）"));
            _skin.DisplayMemberPath = nameof(SkinChoice.Name); _skin.ItemsSource = choices;
            _skin.ItemContainerStyle = SkinItemStyle();
            _skin.SelectedItem = choices.First(choice => string.Equals(choice.Id, item.AudioSpectrumSkinId, StringComparison.Ordinal));
            AutomationProperties.SetName(_skin, "频谱皮肤"); AutomationProperties.SetAutomationId(_skin, "WidgetSpectrumSkin");
            Children.Add(_skin);
        }
        else if (_kind == DesktopWidgetKind.AiUsage)
        {
            Margin = new(0, 0, 10, 0);
            var ai = item.AiUsage ?? new AiUsageWidgetSettings();
            Children.Add(Label("定时刷新间隔（分钟）"));
            _refreshMinutes.Text = ai.RefreshIntervalMinutes.ToString(CultureInfo.InvariantCulture);
            AutomationProperties.SetName(_refreshMinutes, "刷新间隔分钟");
            AutomationProperties.SetAutomationId(_refreshMinutes, "WidgetRefreshMinutes");
            Children.Add(_refreshMinutes);

            _geminiEnabled.IsChecked = ai.GeminiEnabled;
            AutomationProperties.SetAutomationId(_geminiEnabled, "WidgetGeminiEnabled");
            Children.Add(_geminiEnabled);
            Children.Add(Label("agy 路径（留空自动查找）"));
            _agyPath.Text = ai.AgyPath;
            AutomationProperties.SetName(_agyPath, "agy 路径");
            AutomationProperties.SetAutomationId(_agyPath, "WidgetAgyPath");
            Children.Add(_agyPath);

            _deepSeekEnabled.IsChecked = ai.DeepSeekEnabled;
            AutomationProperties.SetAutomationId(_deepSeekEnabled, "WidgetDeepSeekEnabled");
            Children.Add(_deepSeekEnabled);
            Children.Add(Label("DeepSeek API Key"));
            AutomationProperties.SetName(_deepSeekApiKey, "DeepSeek API Key");
            AutomationProperties.SetAutomationId(_deepSeekApiKey, "WidgetDeepSeekApiKey");
            Children.Add(_deepSeekApiKey);
            var hasSavedKey = !string.IsNullOrWhiteSpace(ai.ProtectedDeepSeekApiKey);
            var keyHint = new TextBlock
            {
                Text = hasSavedKey ? "已保存密钥（DPAPI 加密）；留空保留原值。" : "未保存密钥；填写后将以当前用户 DPAPI 加密保存。",
                FontSize = 11,
                Foreground = Brush("#91A7B7"),
                Margin = new(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(keyHint, "WidgetDeepSeekKeyHint");
            Children.Add(keyHint);
            if (hasSavedKey)
            {
                AutomationProperties.SetAutomationId(_clearDeepSeekKey, "WidgetClearDeepSeekKey");
                Children.Add(_clearDeepSeekKey);
            }
        }
        Children.Add(_error);
    }

    public void ShowError(string? message)
    {
        _error.Text = message ?? "";
        _error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    public bool TryGetDraft(DesktopWidget current, out DesktopWidget draft)
    {
        draft = current;
        var title = _title.Text.Trim();
        if (title.Length is < 1 or > 80) { ShowError("名称应为 1 至 80 个字符。"); return false; }
        if (_kind == DesktopWidgetKind.Timer)
        {
            if (!int.TryParse(_hours.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var h) ||
                !int.TryParse(_minutes.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
                !int.TryParse(_seconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ||
                h is < 0 or > 168 || m is < 0 or > 59 || s is < 0 or > 59 ||
                h * 3600 + m * 60 + s is < 1 or > 604800)
            { ShowError("时长应为 1 秒至 7 天，分和秒为 0–59。"); return false; }
            draft = current with { Title = title, DurationSeconds = h * 3600 + m * 60 + s };
        }
        else if (_kind == DesktopWidgetKind.Date)
        {
            if (string.IsNullOrWhiteSpace(_date.Text) || !DateTime.TryParse(_date.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var date))
            { ShowError("请选择有效日期。"); return false; }
            draft = current with { Title = title, TargetDate = DateOnly.FromDateTime(date) };
        }
        else if (_kind == DesktopWidgetKind.AudioSpectrum)
        {
            if (_skin.SelectedItem is not SkinChoice choice) { ShowError("请选择皮肤。"); return false; }
            var skin = string.Equals(choice.Id, _initialSkinId, StringComparison.Ordinal) ? current.AudioSpectrumSkinId : choice.Id;
            draft = current with { Title = title, AudioSpectrumSkinId = skin };
        }
        else if (_kind == DesktopWidgetKind.AiUsage)
        {
            if (!int.TryParse(_refreshMinutes.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
                minutes is < AiUsageWidgetSettings.MinimumRefreshIntervalMinutes or > AiUsageWidgetSettings.MaximumRefreshIntervalMinutes)
            { ShowError("刷新间隔应为 1 至 1440 分钟。"); return false; }
            var agyPath = _agyPath.Text.Trim();
            if (agyPath.Length > 260 || agyPath.Any(char.IsControl))
            { ShowError("agy 路径无效，不能包含控制字符或超过 260 个字符。"); return false; }
            var existing = current.AiUsage ?? new AiUsageWidgetSettings();
            var clearKey = _clearDeepSeekKey.IsChecked == true;
            var newKey = _deepSeekApiKey.Password.Trim();
            if (!clearKey && newKey.Any(char.IsControl))
            { ShowError("DeepSeek API Key 不能包含换行或控制字符。"); return false; }
            var protectedKey = existing.ProtectedDeepSeekApiKey;
            if (clearKey) protectedKey = "";
            else if (newKey.Length > 0)
            {
                if (_secrets is null) { ShowError("当前模式无法加密保存 API 密钥。"); return false; }
                try { protectedKey = _secrets.Protect(newKey); }
                catch (Exception exception) { ShowError("密钥加密失败：" + exception.Message); return false; }
            }
            draft = current with
            {
                Title = title,
                AiUsage = existing with
                {
                    RefreshIntervalMinutes = minutes,
                    GeminiEnabled = _geminiEnabled.IsChecked == true,
                    AgyPath = agyPath,
                    DeepSeekEnabled = _deepSeekEnabled.IsChecked == true,
                    ProtectedDeepSeekApiKey = protectedKey
                }
            };
        }
        else draft = current with { Title = title };
        ShowError(null);
        return true;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("#9BB1BF"), Margin = new(0, 8, 0, 7) };
    private static Style SkinItemStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Brush("#E1EBEF")));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#15212A")));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 13d));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 4)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var template = new ControlTemplate(typeof(ListBoxItem));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter)); border.AppendChild(content); template.VisualTree = border;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#294A52"))); style.Triggers.Add(selected);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
        focus.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White)); style.Triggers.Add(focus);
        return style;
    }
    private static void AddNumber(Panel row, TextBox input, string unit, string id)
    {
        AutomationProperties.SetName(input, unit); AutomationProperties.SetAutomationId(input, id);
        input.Padding = new(8, 9, 8, 9);
        row.Children.Add(input);
        row.Children.Add(new TextBlock { Text = unit, Margin = new(5, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("#9BB1BF"), FontSize = 12 });
    }
    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
