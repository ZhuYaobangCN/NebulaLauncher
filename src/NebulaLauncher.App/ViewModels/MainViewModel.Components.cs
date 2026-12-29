using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _networkRulesEnabled = true;
    private bool _inputMethodRulesEnabled = true;
    private bool _isSavingComponents;
    private string _componentStatus = "";

    public bool NetworkRulesEnabled => _networkRulesEnabled;
    public bool InputMethodRulesEnabled => _inputMethodRulesEnabled;
    public bool IsNetworkRulesDisabled => !_networkRulesEnabled;
    public bool IsInputMethodRulesDisabled => !_inputMethodRulesEnabled;
    public bool IsSavingComponents => _isSavingComponents;
    public bool CanChangeComponents => (IsSettingsOpen || IsWidgetLibraryOpen || IsApplicationSettingsOpen) &&
        !IsSavingLayout && !IsSavingComponents && !IsSavingAuxiliaryFeatures && !IsSavingShortcuts && !IsRecordingShortcut;
    public string ComponentStatus { get => _componentStatus; private set => SetProperty(ref _componentStatus, value); }
    public Func<OptionalLauncherComponent, bool, OptionalComponentChangeResult>? ApplyOptionalComponent { get; set; }
    public Func<OptionalLauncherComponent, bool, Task>? SaveOptionalComponent { get; set; }

    private void InitializeComponents()
    {
        var components = Settings.Components ?? new LauncherComponentSettings();
        _networkRulesEnabled = components.NetworkRulesEnabled;
        _inputMethodRulesEnabled = components.InputMethodRulesEnabled;
    }

    public async Task<bool> SetOptionalComponentEnabledAsync(OptionalLauncherComponent component, bool enabled)
    {
        if (!Enum.IsDefined(component) || !CanChangeComponents) return false;
        var previous = component == OptionalLauncherComponent.NetworkRules ? _networkRulesEnabled : _inputMethodRulesEnabled;
        if (previous == enabled) return true;
        _isSavingComponents = true;
        _isSavingLayout = true;
        NotifySavingLayout();
        NotifyComponents();
        try
        {
            await _appearanceSaveGate.WaitAsync();
            OptionalComponentChangeResult result;
            try
            {
                result = await OptionalComponentSettingsPolicy.ApplyAsync(
                    component,
                    previous,
                    enabled,
                    ApplyOptionalComponent ?? ((_, requested) => IsDemo ? new(true, requested) : new(false, previous, "组件模块尚未就绪。")),
                    SaveOptionalComponent ?? ((_, _) => IsDemo ? Task.CompletedTask : Task.FromException(new InvalidOperationException())));
            }
            finally { _appearanceSaveGate.Release(); }

            if (component == OptionalLauncherComponent.NetworkRules) _networkRulesEnabled = result.Enabled;
            else _inputMethodRulesEnabled = result.Enabled;

            if (result.Success)
            {
                var updated = (Settings.Components ?? new LauncherComponentSettings()).WithEnabled(component, enabled);
                Settings = Settings with { Components = updated };
            }

            var name = component == OptionalLauncherComponent.NetworkRules ? "Clash 网络环境检查" : "应用前台固定输入法";
            ComponentStatus = result.Success
                ? name + (enabled ? "已装配启用。" : "已关闭并释放后台模块。") + (IsDemo ? "仅在本次预览生效。" : "")
                : result.Error ?? "组件状态未更改。";
            return result.Success;
        }
        catch (Exception exception)
        {
            ComponentStatus = "组件状态未更改：" + exception.Message;
            return false;
        }
        finally
        {
            _isSavingComponents = false;
            _isSavingLayout = false;
            NotifySavingLayout();
            NotifyComponents();
            NotifyApplicationContextSummaries();
        }
    }

    private void NotifyComponents()
    {
        foreach (var name in new[]
        {
            nameof(NetworkRulesEnabled),
            nameof(InputMethodRulesEnabled),
            nameof(IsNetworkRulesDisabled),
            nameof(IsInputMethodRulesDisabled),
            nameof(IsSavingComponents),
            nameof(CanChangeComponents)
        }) OnPropertyChanged(name);
    }
}
