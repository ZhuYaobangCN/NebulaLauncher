using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private async void MediaFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _drag is not null || HasTilePress || ScreenLocked?.Invoke() == true || sender is not Button { Tag: MediaFolderEntry folder }) return;
        CancelHover();
        await _viewModel.OpenMediaFolderAsync(folder);
        if (_viewModel.Session.Stage != Core.Interaction.LauncherStage.Hidden && !_dialogOpen) QueueSceneFocus();
    }

    private void ManageMediaLibraryClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _viewModel.IsSavingLayout || _drag is not null || HasTilePress || ScreenLocked?.Invoke() == true) return;
        if (!_viewModel.OpenSettings()) return;
        LibraryTab.IsChecked = true;
        Dispatcher.BeginInvoke(new Action(() => { if (_viewModel.IsSettingsOpen) MediaLibraryCard.BringIntoView(); }));
    }

    private void MediaFolderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MediaFolderNameBox is not null && MediaFolderList.SelectedItem is MediaFolderEntry folder) MediaFolderNameBox.Text = folder.Name;
    }

    private async void AddMediaFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || !_viewModel.CanManageMediaLibrary) return;
        var token = _viewModel.MediaLibraryEditorToken;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            var dialog = new OpenFolderDialog { Title = "添加媒体库常用文件夹", Multiselect = false };
            var selected = dialog.ShowDialog(this) == true;
            _nativeDialogOpen = false; UpdateInputScope();
            if (selected && _viewModel.IsMediaLibraryEditorCurrent(token) && ScreenLocked?.Invoke() != true)
                await RunCatalogAction(async () => { if (await _viewModel.AddMediaFolderAsync(dialog.FolderName)) MediaFolderList.SelectedIndex = _viewModel.MediaFolders.Count - 1; });
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private async void RenameMediaFolderClicked(object sender, RoutedEventArgs e) =>
        await ApplyMediaFolderChange(id => _viewModel.RenameMediaFolderAsync(id, MediaFolderNameBox.Text));
    private async void MediaMoveUpClicked(object sender, RoutedEventArgs e) => await ApplyMediaFolderChange(id => _viewModel.MoveMediaFolderAsync(id, -1));
    private async void MediaMoveDownClicked(object sender, RoutedEventArgs e) => await ApplyMediaFolderChange(id => _viewModel.MoveMediaFolderAsync(id, 1));
    private async void RemoveMediaFolderClicked(object sender, RoutedEventArgs e) => await ApplyMediaFolderChange(_viewModel.RemoveMediaFolderAsync);

    private async Task ApplyMediaFolderChange(Func<string, Task<bool>> change)
    {
        if (_busy || _nativeDialogOpen || !_viewModel.CanManageMediaLibrary || ScreenLocked?.Invoke() == true) return;
        if (MediaFolderList.SelectedItem is not MediaFolderEntry folder) { _viewModel.Status = "请先选择媒体库中的一个文件夹。"; return; }
        var index = MediaFolderList.SelectedIndex;
        await RunCatalogAction(async () =>
        {
            if (!await change(folder.Id)) return;
            MediaFolderList.SelectedValue = folder.Id;
            if (MediaFolderList.SelectedIndex < 0 && MediaFolderList.Items.Count > 0) MediaFolderList.SelectedIndex = Math.Min(index, MediaFolderList.Items.Count - 1);
        });
    }
}
