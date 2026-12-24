using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _screenFlipEnabled, _screenLockEnabled, _isSavingAuxiliaryFeatures;
    private string _auxiliaryFeatureStatus = "";
    public bool ScreenFlipEnabled => _screenFlipEnabled;
    public bool ScreenLockEnabled => _screenLockEnabled;
    public bool IsSavingAuxiliaryFeatures => _isSavingAuxiliaryFeatures;
    public bool CanChangeAuxiliaryFeatures => (IsSettingsOpen || IsWidgetLibraryOpen) && !IsSavingLayout && !IsSavingAuxiliaryFeatures &&
        !IsSavingShortcuts && !IsRecordingShortcut;
    public string AuxiliaryFeatureStatus { get => _auxiliaryFeatureStatus; private set => SetProperty(ref _auxiliaryFeatureStatus, value); }
    public Func<AuxiliaryFeature, bool, AuxiliaryFeatureChangeResult>? ApplyAuxiliaryFeature { get; set; }
    public Func<AuxiliaryFeature, bool, Task>? SaveAuxiliaryFeature { get; set; }

    private void InitializeAuxiliaryFeatures()
    { _screenFlipEnabled = Settings.ScreenFlipEnabled; _screenLockEnabled = Settings.ScreenLockEnabled; }

    public async Task<bool> SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature feature, bool enabled)
    {
        if (!Enum.IsDefined(feature) || !CanChangeAuxiliaryFeatures) return false;
        var previous = feature == AuxiliaryFeature.ScreenFlip ? ScreenFlipEnabled : ScreenLockEnabled;
        if (previous == enabled) return true;
        _isSavingAuxiliaryFeatures = true; _isSavingLayout = true; NotifySavingLayout();
        OnPropertyChanged(nameof(IsSavingAuxiliaryFeatures)); OnPropertyChanged(nameof(CanChangeAuxiliaryFeatures));
        try
        {
            using var scope = OpenShortcutUpdateScope?.Invoke();
            await _appearanceSaveGate.WaitAsync();
            AuxiliaryFeatureChangeResult result;
            try
            {
                result = await AuxiliaryFeatureSettingsPolicy.ApplyAsync(feature, previous, enabled,
                    ApplyAuxiliaryFeature ?? ((_, requested) => IsDemo ? new(true, requested) : new(false, previous, "功能尚未就绪。")),
                    SaveAuxiliaryFeature ?? ((_, _) => IsDemo ? Task.CompletedTask : Task.FromException(new InvalidOperationException())));
            }
            finally { _appearanceSaveGate.Release(); }
            if (feature == AuxiliaryFeature.ScreenFlip) _screenFlipEnabled = result.Enabled; else _screenLockEnabled = result.Enabled;
            if (result.Success)
                Settings = feature == AuxiliaryFeature.ScreenFlip ? Settings with { ScreenFlipEnabled = enabled }
                    : Settings with { ScreenLockEnabled = enabled };
            var name = feature == AuxiliaryFeature.ScreenFlip ? "屏幕翻转" : "临时锁屏";
            AuxiliaryFeatureStatus = result.Success ? name + (enabled ? "已开启。" : "已关闭。") + (IsDemo ? "仅在本次预览生效。" : "")
                : result.Error ?? "开关未更改。";
            return result.Success;
        }
        catch (Exception exception) { AuxiliaryFeatureStatus = "开关未更改：" + exception.Message; return false; }
        finally
        {
            _isSavingAuxiliaryFeatures = false; _isSavingLayout = false; NotifySavingLayout();
            foreach (var name in new[] { nameof(ScreenFlipEnabled), nameof(ScreenLockEnabled), nameof(IsSavingAuxiliaryFeatures), nameof(CanChangeAuxiliaryFeatures) }) OnPropertyChanged(name);
        }
    }
}
