using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NebulaLauncher.App.Controls;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private sealed record ApplicationIconKey(string ItemId, LaunchTarget Target, string? CustomPath, IApplicationIconStore? Store);
    private readonly DecodedApplicationIconCache<ApplicationIconKey> _decodedApplicationIcons = new();

    private async void ChooseApplicationIconClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanChangeApplicationIcon) return;
        var editor = _viewModel.ApplicationIconEditorToken;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            var dialog = new OpenFileDialog { Title = "选择应用图标", Filter = "图标图片 (*.png;*.jpg;*.jpeg;*.ico)|*.png;*.jpg;*.jpeg;*.ico", CheckFileExists = true };
            var chosen = dialog.ShowDialog(this) == true; _nativeDialogOpen = false; UpdateInputScope();
            if (chosen && editor == _viewModel.ApplicationIconEditorToken && ScreenLocked?.Invoke() != true && await _viewModel.CaptureApplicationIconAsync(dialog.FileName))
                await _viewModel.RefreshApplicationIconEditorAsync(_icons);
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private async void RestoreApplicationIconClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanChangeApplicationIcon) return;
        if (await _viewModel.RestoreApplicationIconAsync()) await _viewModel.RefreshApplicationIconEditorAsync(_icons);
    }

    private void RefreshApplicationIconPreview()
    {
        // FindName avoids a dependency on a generated field before the composed XAML is integrated.
        var targets = new[] { "ApplicationIconPreview", "ApplicationContextIconPreview", "ApplicationDetailHeaderIconPreview" }
            .Select(name => FindName(name) as System.Windows.Controls.Image)
            .Where(image => image is not null)
            .Cast<System.Windows.Controls.Image>()
            .ToArray();
        if (targets.Length == 0) return;
        foreach (var target in targets) target.Source = null;
        if (_viewModel.ApplicationIconPreviewBytes is not { } bytes) return;
        try
        {
            using var stream = new MemoryStream(bytes); var bitmap = new BitmapImage(); bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
            foreach (var target in targets) target.Source = bitmap;
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException) { }
    }

    private async Task<byte[]?> ReadApplicationIconAsync(ApplicationIconKey key, CancellationToken cancellationToken)
    {
        if (key.CustomPath is { } path && key.Store is { } store)
        {
            try { if (await store.ReadAsync(path, cancellationToken) is { } bytes) return bytes; }
            catch (Exception exception) when (exception is not OperationCanceledException) { }
        }
        return _icons is null ? null : await _icons.GetIconAsync(key.Target, cancellationToken);
    }
}
