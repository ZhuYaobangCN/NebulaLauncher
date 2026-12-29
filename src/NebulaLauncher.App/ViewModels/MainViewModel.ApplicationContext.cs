using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public enum ApplicationDetailSection
{
    Launch,
    Icon,
    Input,
    Network
}

public sealed partial class MainViewModel
{
    private bool _applicationDetailOpen;
    private ApplicationDetailSection _applicationDetailSection = ApplicationDetailSection.Launch;

    public bool IsApplicationContextMenuOpen => IsApplicationSettingsOpen && !_applicationDetailOpen;
    public bool IsApplicationDetailSettingsOpen => IsApplicationSettingsOpen && _applicationDetailOpen;
    public ApplicationDetailSection ApplicationDetailSection => _applicationDetailSection;
    public bool IsLaunchDetailSection => _applicationDetailSection == ApplicationDetailSection.Launch;
    public bool IsIconDetailSection => _applicationDetailSection == ApplicationDetailSection.Icon;
    public bool IsInputDetailSection => _applicationDetailSection == ApplicationDetailSection.Input;
    public bool IsNetworkDetailSection => _applicationDetailSection == ApplicationDetailSection.Network;
    public bool CanReturnToApplicationMenu => IsApplicationDetailSettingsOpen && !IsSavingLayout;

    public bool CanOpenApplicationFromMenu => IsApplicationSettingsOpen && !IsSavingLayout &&
        !IsEditing && !IsSettingsOpen && !IsWidgetLibraryOpen && !IsLaunchPromptOpen && !IsActivationPanelOpen &&
        Session.Stage != LauncherStage.Hidden && _catalog.Items.Any(item => item.Id == _applicationSettingsId);

    public string ApplicationContextSubtitle
    {
        get
        {
            if (_applicationSettingsId is not { } id) return "";
            if (_runtime is null) return "演示应用";
            if (_runtimeReadError.Length > 0) return "状态读取失败";
            if (RuntimePresence.TryGetValue(id, out var state))
            {
                if (state.HasWindows) return $"运行中 · {state.WindowCount} 个窗口";
                if (state.ProcessRunning) return "后台运行中";
            }
            else if (_readingRuntime) return "检查运行状态…";
            var item = _catalog.Items.FirstOrDefault(candidate => candidate.Id == id);
            var category = item is null ? null : _catalog.Categories.FirstOrDefault(candidate => candidate.Id == item.CategoryId)?.Name;
            return string.IsNullOrWhiteSpace(category) ? "未运行" : category;
        }
    }

    public string ApplicationContextStatusDotColor
    {
        get
        {
            if (_applicationSettingsId is { } id && _runtime is not null && RuntimePresence.TryGetValue(id, out var state))
            {
                if (state.HasWindows) return "#5DF2DA";
                if (state.ProcessRunning) return "#FFB254";
            }
            return "#5A7288";
        }
    }

    public string ApplicationLaunchSummary
    {
        get
        {
            if (_applicationSettingsId is not { } id) return "";
            var options = _positions.GetValueOrDefault(id)?.LaunchOptions;
            if (options is null) return "默认";
            var tags = new List<string>(4);
            if (options.RunAsAdministrator) tags.Add("管理员");
            if (options.Arguments is not null) tags.Add("自定义参数");
            if (!string.IsNullOrWhiteSpace(options.WorkingDirectory)) tags.Add("工作目录");
            if (!options.PreferExistingWindow) tags.Add("新开实例");
            return tags.Count switch
            {
                0 => "默认",
                1 => tags[0],
                _ => $"已设 {tags.Count} 项"
            };
        }
    }

    public string ApplicationIconSummary => !IsApplicationSettingsOpen ? "" : HasCustomApplicationIcon ? "已自定义" : "默认";

    public string ApplicationInputSummary
    {
        get
        {
            if (_applicationSettingsId is not { } id) return "";
            if (!InputMethodRulesEnabled) return "未装配";
            var rule = _positions.GetValueOrDefault(id)?.InputRule;
            return rule is null || string.IsNullOrWhiteSpace(rule.ProfileId) ? "保持当前" : rule.DisplayName;
        }
    }

    public string ApplicationNetworkSummary
    {
        get
        {
            if (_applicationSettingsId is not { } id) return "";
            if (!NetworkRulesEnabled) return "未装配";
            var rule = _positions.GetValueOrDefault(id)?.NetworkRule;
            if (rule is null) return "不限制";
            return rule.Kind switch
            {
                NetworkConditionKind.None => "不限制",
                NetworkConditionKind.ProxyOff => "关闭代理",
                NetworkConditionKind.SelectedProxy => !string.IsNullOrWhiteSpace(rule.Selection)
                    ? rule.Selection
                    : !string.IsNullOrWhiteSpace(rule.Group) ? rule.Group : "指定节点",
                _ => "不限制"
            };
        }
    }

    public bool OpenApplicationDetailSettings(ApplicationDetailSection section = ApplicationDetailSection.Launch)
    {
        if (!IsApplicationSettingsOpen || IsSavingLayout) return false;
        _applicationDetailSection = section;
        _applicationDetailOpen = true;
        NotifyApplicationContextState();
        return true;
    }

    public bool SelectApplicationDetailSection(ApplicationDetailSection section)
    {
        if (!IsApplicationDetailSettingsOpen) return false;
        if (_applicationDetailSection == section) return true;
        _applicationDetailSection = section;
        NotifyApplicationContextState();
        return true;
    }

    public bool ReturnToApplicationContextMenu()
    {
        if (!IsApplicationDetailSettingsOpen || IsSavingLayout) return false;
        _applicationDetailOpen = false;
        NotifyApplicationContextState();
        NotifyApplicationContextSummaries();
        return true;
    }

    public async Task OpenApplicationFromMenuAsync()
    {
        if (!CanOpenApplicationFromMenu) return;
        var item = _catalog.Items.FirstOrDefault(candidate => candidate.Id == _applicationSettingsId);
        if (item is null) return;
        CloseApplicationSettings();
        if (!IsSceneInteractive || IsSavingLayout || IsEditing || Session.Stage == LauncherStage.Hidden || !_catalog.Items.Contains(item)) return;
        await PrepareActivationAsync(item);
    }

    private void ResetApplicationContextDetailState()
    {
        _applicationDetailOpen = false;
        _applicationDetailSection = ApplicationDetailSection.Launch;
    }

    private void NotifyApplicationContextState()
    {
        foreach (var name in new[]
        {
            nameof(IsApplicationContextMenuOpen),
            nameof(IsApplicationDetailSettingsOpen),
            nameof(ApplicationDetailSection),
            nameof(IsLaunchDetailSection),
            nameof(IsIconDetailSection),
            nameof(IsInputDetailSection),
            nameof(IsNetworkDetailSection),
            nameof(CanReturnToApplicationMenu),
            nameof(CanOpenApplicationFromMenu)
        }) OnPropertyChanged(name);
    }

    private void NotifyApplicationContextSummaries()
    {
        foreach (var name in new[]
        {
            nameof(ApplicationContextSubtitle),
            nameof(ApplicationContextStatusDotColor),
            nameof(ApplicationLaunchSummary),
            nameof(ApplicationIconSummary),
            nameof(ApplicationInputSummary),
            nameof(ApplicationNetworkSummary)
        }) OnPropertyChanged(name);
    }
}
