using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private string _applicationIconStatus = "选择本地 PNG、JPG 或 ICO；图片会独立保存到启动器数据目录。";
    private byte[]? _applicationIconPreviewBytes;
    private long _applicationIconPreviewGeneration;
    public IApplicationIconStore? IconStore { get; set; }
    public string ApplicationIconStatus { get => _applicationIconStatus; private set => SetProperty(ref _applicationIconStatus, value); }
    public byte[]? ApplicationIconPreviewBytes { get => _applicationIconPreviewBytes; private set => SetProperty(ref _applicationIconPreviewBytes, value); }
    public bool CanChangeApplicationIcon => IsApplicationSettingsOpen && !IsSavingLayout && IconStore is not null && Session.Stage != LauncherStage.Hidden;
    public bool HasCustomApplicationIcon => _applicationSettingsId is { } id && GetCustomIconPath(id) is not null;
    public bool CanRestoreApplicationIcon => CanChangeApplicationIcon && HasCustomApplicationIcon;
    internal (string? Id, int Generation) ApplicationIconEditorToken => (_applicationSettingsId, _applicationSettingsGeneration);
    public string? GetCustomIconPath(string itemId) => _positions.GetValueOrDefault(itemId)?.CustomIconPath;

    private void NotifyApplicationIconEditor()
    {
        OnPropertyChanged(nameof(CanChangeApplicationIcon)); OnPropertyChanged(nameof(HasCustomApplicationIcon)); OnPropertyChanged(nameof(CanRestoreApplicationIcon));
        OnPropertyChanged(nameof(ApplicationIconSummary));
        if (!IsApplicationSettingsOpen) ApplicationIconPreviewBytes = null;
    }

    public async Task RefreshApplicationIconEditorAsync(IApplicationIconProvider? nativeIcons = null)
    {
        var id = _applicationSettingsId; var generation = _applicationSettingsGeneration;
        var previewGeneration = ++_applicationIconPreviewGeneration;
        if (id is null) { ApplicationIconPreviewBytes = null; return; }
        ApplicationIconPreviewBytes = null;
        ApplicationIconStatus = HasCustomApplicationIcon ? "正在使用自定义图标；恢复原图不修改原程序或快捷方式。" : "选择本地 PNG、JPG 或 ICO；图片会独立保存到启动器数据目录。";
        try
        {
            byte[]? bytes = null;
            if (GetCustomIconPath(id) is { } path && IconStore is { } store) bytes = await store.ReadAsync(path);
            if (bytes is null && nativeIcons is not null && _catalog.Items.FirstOrDefault(i => i.Id == id) is { } item)
                bytes = await nativeIcons.GetIconAsync(item.Target);
            if (id == _applicationSettingsId && generation == _applicationSettingsGeneration && previewGeneration == _applicationIconPreviewGeneration) ApplicationIconPreviewBytes = bytes;
        }
        catch (Exception) { /* An unreadable preview must never prevent opening the application editor. */ }
    }

    public Task<bool> CaptureApplicationIconAsync(string sourcePath) => SaveApplicationIconAsync(sourcePath);
    public Task<bool> RestoreApplicationIconAsync() => SaveApplicationIconAsync(null);

    private async Task<bool> SaveApplicationIconAsync(string? sourcePath)
    {
        if (!CanChangeApplicationIcon || sourcePath is null && !HasCustomApplicationIcon) return false;
        var id = _applicationSettingsId!; var generation = _applicationSettingsGeneration;
        var previewGeneration = ++_applicationIconPreviewGeneration;
        var store = IconStore!; string? captured = null; var committed = false;
        _isSavingLayout = true; NotifySavingLayout(); NotifyApplicationIconEditor();
        try
        {
            if (sourcePath is not null) captured = await store.CaptureAsync(sourcePath);
            if (generation != _applicationSettingsGeneration || id != _applicationSettingsId || Session.Stage == LauncherStage.Hidden) return false;
            var old = _positions.GetValueOrDefault(id) ?? new UserCustomization(id);
            var change = old with { CustomIconPath = captured };
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException("存储尚未就绪。");
            committed = true; _positions[id] = change;
            RefreshProjection(); Rebuild();
            if (generation == _applicationSettingsGeneration && id == _applicationSettingsId)
            {
                ApplicationIconStatus = captured is null ? "已恢复原图标。" : "自定义图标已保存；删除原图片不会影响启动器。";
                byte[]? preview = null;
                if (captured is not null) try { preview = await store.ReadAsync(captured); } catch (Exception) { }
                if (generation == _applicationSettingsGeneration && id == _applicationSettingsId && previewGeneration == _applicationIconPreviewGeneration) ApplicationIconPreviewBytes = preview;
            }
            return true;
        }
        catch (Exception exception)
        {
            if (generation == _applicationSettingsGeneration && id == _applicationSettingsId)
                ApplicationIconStatus = "图标未保存，已保留原图标。" + (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException ? " " + exception.Message : "");
            return false;
        }
        finally
        {
            if (!committed && captured is not null)
                try { await store.DeleteAsync(captured); } catch (Exception) { /* Only the newly captured resource is eligible for cleanup. */ }
            _isSavingLayout = false; NotifySavingLayout(); NotifyApplicationIconEditor();
        }
    }
}
