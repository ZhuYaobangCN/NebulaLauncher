using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private long _wallpaperEditorGeneration;
    private long _wallpaperReadGeneration;
    private byte[]? _wallpaperBytes;
    private string _wallpaperStatus = "使用默认壁纸。";
    public IWallpaperStore? WallpaperStore { get; set; }
    public Func<string?, Task>? SaveWallpaperAsync { get; set; }
    public byte[]? WallpaperBytes { get => _wallpaperBytes; private set => SetProperty(ref _wallpaperBytes, value); }
    public string WallpaperStatus { get => _wallpaperStatus; private set => SetProperty(ref _wallpaperStatus, value); }
    public bool HasCustomWallpaper => Settings.CustomWallpaperPath is not null;
    public bool CanChangeWallpaper => IsSettingsOpen && !IsSavingLayout && WallpaperStore is not null && Session.Stage != LauncherStage.Hidden;
    public bool CanRestoreWallpaper => CanChangeWallpaper && HasCustomWallpaper;
    internal long WallpaperEditorToken => _wallpaperEditorGeneration;

    private void NotifyWallpaper()
    {
        OnPropertyChanged(nameof(HasCustomWallpaper));
        OnPropertyChanged(nameof(CanChangeWallpaper));
        OnPropertyChanged(nameof(CanRestoreWallpaper));
    }

    public async Task InitializeWallpaperAsync()
    {
        var generation = ++_wallpaperReadGeneration;
        var path = Settings.CustomWallpaperPath;
        byte[]? bytes = null;
        if (path is not null && WallpaperStore is { } store)
            try { bytes = await store.ReadAsync(path); } catch (Exception) { /* Keep an unavailable reference recoverable. */ }
        if (generation != _wallpaperReadGeneration || path != Settings.CustomWallpaperPath) return;
        WallpaperBytes = bytes;
        WallpaperStatus = path is null ? "使用默认壁纸。" : bytes is null ? "自选壁纸暂不可用，已显示默认壁纸。" : "使用自选壁纸。";
        if (IsDemo && WallpaperStore is null) WallpaperStatus = "演示模式使用默认壁纸；请在正式模式中更换。";
        NotifyWallpaper();
    }

    public Task<bool> CaptureWallpaperAsync(string sourcePath) => ChangeWallpaperAsync(sourcePath);
    public Task<bool> RestoreWallpaperAsync() => ChangeWallpaperAsync(null);

    private async Task<bool> ChangeWallpaperAsync(string? sourcePath)
    {
        if (!CanChangeWallpaper || sourcePath is null && !HasCustomWallpaper) return false;
        var editor = _wallpaperEditorGeneration;
        var store = WallpaperStore!;
        string? captured = null;
        var committed = false;
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            byte[]? bytes = null;
            if (sourcePath is not null)
            {
                captured = await store.CaptureAsync(sourcePath);
                if (!IsWallpaperEditorCurrent(editor)) return false;
                bytes = await store.ReadAsync(captured) ?? throw new InvalidDataException("图片副本无法读取。");
            }
            if (!IsWallpaperEditorCurrent(editor)) return false;
            if (SaveWallpaperAsync is not null) await SaveWallpaperAsync(captured);
            else if (!IsDemo) throw new InvalidOperationException("设置存储尚未就绪。");
            committed = true;
            ++_wallpaperReadGeneration;
            Settings = Settings with { CustomWallpaperPath = captured };
            WallpaperBytes = bytes;
            if (IsWallpaperEditorCurrent(editor))
                WallpaperStatus = captured is null ? "已恢复默认壁纸。" : "自选壁纸已保存；移动或删除原图不会影响显示。";
            return true;
        }
        catch (Exception exception)
        {
            if (IsWallpaperEditorCurrent(editor)) WallpaperStatus = "壁纸未更换，已保留原设置。" +
                (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException ? " " + exception.Message : "");
            return false;
        }
        finally
        {
            if (!committed && captured is not null)
                try { await store.DeleteAsync(captured); } catch (Exception) { /* Only this operation's new resource may be removed. */ }
            _isSavingLayout = false; NotifySavingLayout();
        }
    }

    private bool IsWallpaperEditorCurrent(long generation) => generation == _wallpaperEditorGeneration &&
        IsSettingsOpen && Session.Stage != LauncherStage.Hidden;
}
