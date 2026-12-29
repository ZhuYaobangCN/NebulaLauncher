using NebulaLauncher.Core.Appearance;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed record LauncherSkinOption(
    string Id,
    string Name,
    string Description,
    string SwatchPrimary,
    string SwatchSecondary,
    string SwatchAccent,
    bool IsSelected);

public sealed partial class MainViewModel
{
    private string _activeSkinId = LauncherSkins.DefaultId;
    private string _skinStatus = "默认皮肤：深空星云。切换后立即生效，自选壁纸优先覆盖背景。";
    private long _skinSaveRevision;

    public Func<string, Task>? SaveSkinAsync { get; set; }
    public string ActiveSkinId => _activeSkinId;
    public LauncherSkinDefinition ActiveSkin => LauncherSkins.Resolve(_activeSkinId);
    public string SkinStatus { get => _skinStatus; private set => SetProperty(ref _skinStatus, value); }
    public bool CanChangeSkin => IsSettingsOpen && !IsSavingLayout && Session.Stage != LauncherStage.Hidden;
    public bool CanRestoreDefaultSkin => CanChangeSkin && !string.Equals(ActiveSkin.Id, LauncherSkins.DefaultId, StringComparison.Ordinal);

    public IReadOnlyList<LauncherSkinOption> AvailableSkins => LauncherSkins.All.Select(skin => new LauncherSkinOption(
        skin.Id, skin.Name, skin.Description,
        skin.Palette.SwatchPrimary, skin.Palette.SwatchSecondary, skin.Palette.SwatchAccent,
        string.Equals(skin.Id, ActiveSkin.Id, StringComparison.Ordinal))).ToArray();

    private void InitializeSkin()
    {
        var resolved = LauncherSkins.Resolve(Settings.SkinId);
        _activeSkinId = resolved.Id;
        _skinStatus = $"当前皮肤：{resolved.Name}。{resolved.Description}";
    }

    private void NotifySkin()
    {
        OnPropertyChanged(nameof(CanChangeSkin));
        OnPropertyChanged(nameof(CanRestoreDefaultSkin));
    }

    private void NotifySkinChanged()
    {
        foreach (var name in new[]
        {
            nameof(ActiveSkinId),
            nameof(ActiveSkin),
            nameof(AvailableSkins),
            nameof(CanChangeSkin),
            nameof(CanRestoreDefaultSkin)
        }) OnPropertyChanged(name);
    }

    public Task<bool> RestoreDefaultSkinAsync() => SelectSkinAsync(LauncherSkins.DefaultId);

    public async Task<bool> SelectSkinAsync(string skinId)
    {
        if (!CanChangeSkin || !LauncherSkins.IsKnown(skinId)) return false;
        var target = LauncherSkins.Resolve(skinId);
        if (string.Equals(_activeSkinId, target.Id, StringComparison.Ordinal) &&
            string.Equals(Settings.SkinId, target.Id, StringComparison.Ordinal))
            return true;

        var previousId = _activeSkinId;
        var revision = ++_skinSaveRevision;
        _activeSkinId = target.Id;
        SkinStatus = $"已切换皮肤：{target.Name}。{target.Description}";
        NotifySkinChanged();

        await _appearanceSaveGate.WaitAsync();
        try
        {
            if (SaveSkinAsync is not null) await SaveSkinAsync(target.Id);
            else if (!IsDemo) throw new InvalidOperationException("皮肤设置存储尚未就绪。");
            Settings = Settings with { SkinId = target.Id };
            if (revision == _skinSaveRevision)
                SkinStatus = $"当前皮肤：{target.Name}。" + (IsDemo ? "演示模式仅在本次预览生效。" : target.Description);
            return true;
        }
        catch (Exception exception)
        {
            if (revision == _skinSaveRevision)
            {
                _activeSkinId = LauncherSkins.Resolve(Settings.SkinId).Id;
                if (string.Equals(_activeSkinId, target.Id, StringComparison.Ordinal)) _activeSkinId = previousId;
                SkinStatus = "皮肤未保存，已恢复原皮肤：" + exception.Message;
                NotifySkinChanged();
            }
            return false;
        }
        finally
        {
            _appearanceSaveGate.Release();
            NotifySkin();
        }
    }
}
