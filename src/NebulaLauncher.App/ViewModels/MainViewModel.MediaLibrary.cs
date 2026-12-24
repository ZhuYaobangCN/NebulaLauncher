using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _mediaOpening;
    private long _mediaOpeningGeneration;
    private bool _mediaSettingsWasOpen;
    private long _mediaSettingsGeneration;
    public IMediaFolderOpener? MediaFolderOpener { get; set; }
    public Func<IReadOnlyList<MediaFolderEntry>, Task>? SaveMediaLibrary { get; set; }
    public IReadOnlyList<MediaFolderEntry> MediaFolders => Settings.MediaLibrary ?? [];
    public bool HasMediaFolders => MediaFolders.Count > 0;
    public bool CanManageMediaLibrary => IsSettingsOpen && !IsSavingLayout && !_mediaOpening;
    public bool CanOpenMediaFolders => IsSceneInteractive && !IsEditing && !IsSavingLayout && !_mediaOpening && Session.Stage != LauncherStage.Hidden;
    public double MediaRailWidth => HasMediaFolders ? 60 : 0;
    private LayoutOptions SceneLayoutOptions => Settings.Layout with { ApplicationRadius = ApplicationTileDiameter / 2,
        LeftInset = HasMediaFolders ? MediaRailWidth + 24 : 0, TopInset = RecentTopInset };
    internal long MediaLibraryEditorToken => _mediaSettingsGeneration;
    internal bool IsMediaLibraryEditorCurrent(long token) => token == _mediaSettingsGeneration && IsSettingsOpen && Session.Stage != LauncherStage.Hidden;

    public async Task<bool> AddMediaFolderAsync(string path, string? name = null)
    {
        if (!CanManageMediaLibrary) return false;
        var token = MediaLibraryEditorToken;
        var opener = MediaFolderOpener;
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            if (opener is null) throw new InvalidOperationException("文件夹检查尚未就绪。");
            // Network shares may take time to become available; do not block the scene thread.
            var normalized = await Task.Run(() => opener.NormalizeDirectory(path));
            if (!IsMediaLibraryEditorCurrent(token)) return false;
            return await SaveMediaFoldersAsync(MediaLibraryPolicy.Add(MediaFolders, normalized, name));
        }
        catch (Exception exception) { if (IsMediaLibraryEditorCurrent(token)) Status = "文件夹未添加：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }

    public Task<bool> RenameMediaFolderAsync(string id, string name) => ChangeMediaLibrary(() => MediaLibraryPolicy.Rename(MediaFolders, id, name));
    public Task<bool> RemoveMediaFolderAsync(string id) => ChangeMediaLibrary(() => MediaLibraryPolicy.Remove(MediaFolders, id));
    public Task<bool> MoveMediaFolderAsync(string id, int offset) => ChangeMediaLibrary(() => MediaLibraryPolicy.MoveBy(MediaFolders, id, offset));

    private Task<bool> ChangeMediaLibrary(Func<IReadOnlyList<MediaFolderEntry>> change)
    {
        if (!CanManageMediaLibrary) return Task.FromResult(false);
        try { return SaveMediaFoldersAsync(change()); }
        catch (Exception exception) { Status = "媒体库未修改：" + exception.Message; return Task.FromResult(false); }
    }

    private async Task<bool> SaveMediaFoldersAsync(IReadOnlyList<MediaFolderEntry> entries)
    {
        if (entries.SequenceEqual(MediaFolders)) return false;
        var opening = _mediaOpeningGeneration;
        _isSavingLayout = true; NotifySavingLayout(); NotifyMediaLibrary();
        try
        {
            if (SaveMediaLibrary is not null) await SaveMediaLibrary(entries);
            else if (!IsDemo) throw new InvalidOperationException("媒体库存储尚未就绪。");
            Settings = Settings with { MediaLibrary = entries, MediaLibraryInitialized = true };
            NotifyMediaLibrary();
            if (Session.Stage == LauncherStage.Category)
            {
                var category = ArrangeCategories().Tiles.First(tile => tile.Id == Session.ActiveCategoryId);
                _anchor = category.Center; _selectedCategoryRadius = category.Radius;
            }
            Rebuild();
            if (opening == _mediaOpeningGeneration) Status = "媒体库已保存；移除入口不会删除文件夹或其中的文件。";
            return true;
        }
        catch (Exception exception)
        {
            if (opening == _mediaOpeningGeneration) Status = "媒体库未保存，已保留原入口：" + exception.Message;
            return false;
        }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyMediaLibrary(); }
    }

    public async Task<bool> OpenMediaFolderAsync(MediaFolderEntry entry)
    {
        if (!CanOpenMediaFolders || !MediaFolders.Any(folder => folder.Id == entry.Id && folder.Path == entry.Path)) return false;
        if (IsDemo) { Status = "演示模式不会打开真实文件夹。"; return false; }
        var opener = MediaFolderOpener;
        if (opener is null) { Status = "文件夹打开服务尚未就绪。"; return false; }
        var generation = _mediaOpeningGeneration;
        _mediaOpening = true; NotifyMediaLibrary(); OnPropertyChanged(nameof(IsSceneInteractive));
        try
        {
            await Task.Run(() => opener.Open(entry.Path));
            if (generation == _mediaOpeningGeneration && Session.Stage != LauncherStage.Hidden) Hide();
            return true;
        }
        catch (Exception exception)
        {
            if (generation == _mediaOpeningGeneration) Status = "文件夹未打开，入口已保留：" + exception.Message;
            return false;
        }
        finally { _mediaOpening = false; NotifyMediaLibrary(); OnPropertyChanged(nameof(IsSceneInteractive)); }
    }

    private void NotifyMediaLibrary()
    {
        if (_mediaSettingsWasOpen != IsSettingsOpen)
        {
            _mediaSettingsWasOpen = IsSettingsOpen;
            _mediaSettingsGeneration++;
        }
        foreach (var name in new[] { nameof(MediaFolders), nameof(HasMediaFolders), nameof(MediaRailWidth), nameof(CanManageMediaLibrary), nameof(CanOpenMediaFolders) }) OnPropertyChanged(name);
    }
}
