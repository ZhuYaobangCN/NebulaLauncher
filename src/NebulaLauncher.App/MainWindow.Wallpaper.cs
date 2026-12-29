using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NebulaLauncher.App.Appearance;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private ImageSource? _defaultWallpaper;
    internal Func<Task<string?>>? WallpaperPicker { get; set; }

    private void ApplyActiveSkin()
    {
        LauncherThemeManager.Apply(Resources, _viewModel.ActiveSkin);
        RefreshWallpaper();
    }

    private async void SkinPresetClicked(object sender, RoutedEventArgs e)
    {
        if (_allowClose || _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanChangeSkin) return;
        if (sender is FrameworkElement { Tag: string skinId })
            await _viewModel.SelectSkinAsync(skinId);
    }

    private async void RestoreDefaultSkinClicked(object sender, RoutedEventArgs e)
    {
        if (_allowClose || _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanRestoreDefaultSkin) return;
        await _viewModel.RestoreDefaultSkinAsync();
    }

    private async void ChooseWallpaperClicked(object sender, RoutedEventArgs e)
    {
        if (_allowClose || _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanChangeWallpaper) return;
        var editor = _viewModel.WallpaperEditorToken;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            string? path;
            if (WallpaperPicker is { } picker) path = await picker();
            else
            {
                var dialog = new OpenFileDialog
                {
                    Title = "选择启动器壁纸", Filter = "壁纸图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
                    CheckFileExists = true, Multiselect = false
                };
                path = dialog.ShowDialog(this) == true ? dialog.FileName : null;
            }
            _nativeDialogOpen = false; UpdateInputScope();
            if (path is not null && !_allowClose && editor == _viewModel.WallpaperEditorToken && ScreenLocked?.Invoke() != true)
                await _viewModel.CaptureWallpaperAsync(path);
        }
        catch (Exception exception)
        {
            if (!_allowClose && editor == _viewModel.WallpaperEditorToken) _viewModel.Status = "无法选择壁纸：" + exception.Message;
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private async void RestoreWallpaperClicked(object sender, RoutedEventArgs e)
    {
        if (_allowClose || _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanRestoreWallpaper) return;
        await _viewModel.RestoreWallpaperAsync();
    }

    private void RefreshWallpaper()
    {
        StopWallpaperEntrance();
        _defaultWallpaper ??= (RootSurface.Background as ImageBrush)?.ImageSource;
        var image = LauncherThemeManager.GetBackgroundImage(_viewModel.ActiveSkin, _defaultWallpaper);
        if (_viewModel.WallpaperBytes is { } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage(); bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream;
                bitmap.EndInit(); bitmap.Freeze(); image = bitmap;
            }
            catch (Exception exception) when (exception is IOException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException) { }
        }
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
        brush.Freeze(); RootSurface.Background = brush;
        WallpaperPreview.Source = image;
    }
}
