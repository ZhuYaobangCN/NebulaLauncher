using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private BackupPreview? _backupPreview;
    private string _backupStatus = "包含隐藏项目、分类、位置及应用规则；程序本体与代理连接密钥不进入备份。";
    private int _backupGeneration;
    public ILauncherBackup? BackupService { get; set; }
    public event Action<CatalogSnapshot>? CatalogDataChanged;
    public Func<string, string, Task<CatalogSnapshot>>? ReplaceTargetAction { get; set; }
    public bool CanBackupActions => IsSettingsOpen && !IsSavingLayout && BackupService is not null;
    public bool HasBackupPreview => _backupPreview is not null;
    public bool CanImportBackup => CanBackupActions && HasBackupPreview;
    public string BackupStatus { get => _backupStatus; set => SetProperty(ref _backupStatus, value); }
    public string BackupSummary => _backupPreview is { } preview
        ? $"{preview.Manifest.Catalog.Categories.Count} 个分类 · {preview.Manifest.Catalog.Items.Count} 个应用 · {preview.Manifest.Links.Count} 个可迁移入口\n合并导入，保留已有同 ID 项目及其设置；同名自定义分类自动加导入后缀。\n{preview.Manifest.Warnings.Count} 条备份备注。"
        : "";
    private LauncherBackupSnapshot BackupSnapshot => new(_sourceCatalog, _positions.Values.ToArray());

    public async Task<bool> ExportBackupAsync(string path)
    {
        if (!CanBackupActions) return false;
        _isSavingLayout = true; NotifySavingLayout(); NotifyBackup(); BackupStatus = "正在封装快捷方式与独立图标…";
        try
        {
            var warnings = await BackupService!.ExportAsync(path, BackupSnapshot, CancellationToken.None);
            BackupStatus = $"备份已导出。{warnings.Count} 条备注。" + (warnings.Count == 0 ? "" : string.Join("；", warnings.Take(3))); return true;
        }
        catch (Exception exception) { BackupStatus = "未导出：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyBackup(); }
    }

    public async Task<bool> InspectBackupAsync(string path)
    {
        if (!CanBackupActions) return false;
        var generation = ++_backupGeneration; _backupPreview = null; _isSavingLayout = true; NotifySavingLayout(); NotifyBackup();
        try
        {
            var preview = await BackupService!.InspectAsync(path, CancellationToken.None);
            if (generation != _backupGeneration || !IsSettingsOpen) return false;
            _backupPreview = preview; BackupStatus = "已读取备份，请核对后点击合并导入。"; return true;
        }
        catch (Exception exception) { if (generation == _backupGeneration) BackupStatus = "未读取：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyBackup(); }
    }

    public async Task<bool> ImportBackupAsync()
    {
        if (!CanImportBackup || _backupPreview is not { } preview) return false;
        _isSavingLayout = true; NotifySavingLayout(); NotifyBackup(); BackupStatus = "正在合并备份…";
        try
        {
            var result = await BackupService!.ImportAsync(preview, BackupSnapshot, CancellationToken.None);
            CancelPendingLaunch(); CloseApplicationSettings(true); SetEditing(false);
            _sourceCatalog = result.Snapshot.Catalog; _positions.Clear(); CatalogDataChanged?.Invoke(_sourceCatalog);
            foreach (var row in result.Snapshot.Customizations) _positions.Add(row.ItemId, row);
            _layoutHistory.Clear(); RefreshProjection();
            if (Session.Stage != LauncherStage.Hidden) { Session.Open(); _anchor = null; Rebuild(); }
            _backupPreview = null;
            BackupStatus = $"已导入 {result.Added} 个入口，保留 {result.Kept} 个已有项目。" + (result.Warnings.Count == 0 ? "" : $" {result.Warnings.Count} 条备注：" + string.Join("；", result.Warnings.Take(3)));
            return true;
        }
        catch (Exception exception) { BackupStatus = "未导入，当前目录保留：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyBackup(); }
    }

    public void CancelBackupPreview() { _backupGeneration++; _backupPreview = null; NotifyBackup(); }
    private void NotifyBackup()
    { foreach (var name in new[] { nameof(CanBackupActions), nameof(HasBackupPreview), nameof(CanImportBackup), nameof(BackupSummary) }) OnPropertyChanged(name); }

    public async Task<bool> ReplaceApplicationTargetAsync(string path)
    {
        if (!IsApplicationSettingsOpen || IsSavingLayout || ReplaceTargetAction is null) return false;
        var id = _applicationSettingsId!; _isSavingLayout = true; NotifySavingLayout();
        try
        {
            var updated = await ReplaceTargetAction(id, path); SetCatalog(updated);
            Status = "入口已重新定位，原身份和应用配置保留；如实际程序改变，请检查固定输入法识别路径。"; return true;
        }
        catch (Exception exception) { LaunchOptionsStatus = "未重新定位：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }
}
