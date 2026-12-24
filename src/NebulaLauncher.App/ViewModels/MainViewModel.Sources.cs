using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed record SourceEntry(string Id, string Name, string DirectoryPath, bool CanRemove)
{
    public string Label => Name + (CanRemove ? "" : " · 系统来源");
}

public sealed partial class MainViewModel
{
    private string _sourceSyncStatus = "自动同步关闭；可手动刷新来源。";
    public IReadOnlyList<SourceEntry> SourceEntries => Settings.Sources.Select(s =>
        new SourceEntry(s.Id, s.Name, s.DirectoryPath, !SourceCatalogPolicy.IsBuiltIn(s.Id))).ToArray();
    public bool AutoSyncSourcesEnabled => Settings.AutoSyncSources;
    public bool CanChangeSources => !IsDemo && IsSettingsOpen && !IsSavingLayout;
    public string SourceSyncStatus { get => _sourceSyncStatus; set => SetProperty(ref _sourceSyncStatus, value); }
    public Func<string, string>? NormalizeSourceDirectory { get; set; }
    public Func<IReadOnlyList<ApplicationSource>, bool, Task>? SaveSourceSettings { get; set; }

    public async Task<bool> AddSourceDirectoryAsync(string path)
    {
        if (!CanChangeSources) return false;
        try
        {
            var canonical = NormalizeSourceDirectory?.Invoke(path) ?? throw new InvalidOperationException("来源路径检查尚未就绪。");
            return await ApplySourceSettingsAsync(SourceCatalogPolicy.Add(Settings, canonical));
        }
        catch (Exception exception) { Status = "未添加扫描目录：" + exception.Message; return false; }
    }

    public async Task<bool> RemoveSourceDirectoryAsync(string id)
    {
        if (!CanChangeSources) return false;
        try { return await ApplySourceSettingsAsync(SourceCatalogPolicy.Remove(Settings, id)); }
        catch (Exception exception) { Status = "未移除扫描目录：" + exception.Message; return false; }
    }

    public Task<bool> SetSourceAutoSyncAsync(bool enabled) => !CanChangeSources || enabled == Settings.AutoSyncSources
        ? Task.FromResult(false) : ApplySourceSettingsAsync(Settings with { AutoSyncSources = enabled });

    private async Task<bool> ApplySourceSettingsAsync(LauncherSettings updated)
    {
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            if (SaveSourceSettings is null) throw new InvalidOperationException("来源设置存储尚未就绪。");
            await SaveSourceSettings(updated.Sources, updated.AutoSyncSources);
            // Apply only these fields to the latest settings, retaining unrelated async saves.
            Settings = Settings with { Sources = updated.Sources, AutoSyncSources = updated.AutoSyncSources };
            NotifySources();
            Status = "扫描来源设置已保存。移除目录只停止扫描，现有入口和人工整理保留。";
            return true;
        }
        catch (Exception exception) { Status = "来源设置未保存，原配置保留：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifySources(); }
    }

    private void NotifySources()
    {
        foreach (var name in new[] { nameof(SourceEntries), nameof(AutoSyncSourcesEnabled), nameof(CanChangeSources) }) OnPropertyChanged(name);
    }
}
