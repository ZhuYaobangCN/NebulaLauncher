using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Interaction;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private string? _categoryDraftId;

    private void CategorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryAppearanceEditor is null) return;
        var selected = CategoryList.SelectedItem as CategoryEntry;
        CategoryAppearanceEditor.IsEnabled = selected is not null;
        if (selected is null)
        {
            if (!_busy && !_viewModel.IsSavingLayout) _categoryDraftId = null;
            return;
        }
        _categoryDraftId = selected.Id;
        CategoryRenameBox.Text = selected.Name; CategoryColorBox.Text = selected.Accent;
    }

    private void RestoreCategorySelection()
    {
        if (_categoryDraftId is { } id) CategoryList.SelectedValue = id;
    }

    private void CategorySwatchClicked(object sender, RoutedEventArgs e)
    {
        if (!_busy && !_viewModel.IsSavingLayout && sender is Button { Tag: string color }) CategoryColorBox.Text = color;
    }

    private async void ApplyCategoryAppearanceClicked(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryEntry category) return;
        var name = CategoryRenameBox.Text; var color = CategoryColorBox.Text;
        await RunCatalogAction(async () =>
        {
            if (await _viewModel.UpdateCategoryAsync(category.Id, name, color)) CategoryList.SelectedValue = category.Id;
        });
    }

    private void ChooseCategoryColorClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _viewModel.IsSavingLayout || _categoryDraftId is null) return;
        var categoryId = _categoryDraftId;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            using var dialog = new Forms.ColorDialog { FullOpen = true };
            try { dialog.Color = System.Drawing.ColorTranslator.FromHtml(CategoryColorBox.Text); }
            catch (ArgumentException) { dialog.Color = System.Drawing.Color.FromArgb(99, 217, 220); }
            if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).EnsureHandle())) == Forms.DialogResult.OK &&
                _viewModel.IsSettingsOpen && _categoryDraftId == categoryId)
                CategoryColorBox.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private sealed class DialogOwner(nint handle) : Forms.IWin32Window { public nint Handle => handle; }

    private async void AddScanDirectoryClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || !_viewModel.CanChangeSources) return;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            var dialog = new OpenFolderDialog { Title = "选择扫描程序或快捷方式的目录", Multiselect = false };
            var chosen = dialog.ShowDialog(this) == true;
            _nativeDialogOpen = false; UpdateInputScope();
            if (chosen && _viewModel.IsSettingsOpen)
                await RunCatalogAction(async () =>
                {
                    if (await _viewModel.AddSourceDirectoryAsync(dialog.FolderName))
                    {
                        SourceList.SelectedIndex = SourceList.Items.Count - 1;
                        if (RefreshAction is not null) await RefreshAction();
                    }
                });
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private async void RemoveScanDirectoryClicked(object sender, RoutedEventArgs e)
    {
        if (SourceList.SelectedItem is not SourceEntry source) { _viewModel.Status = "请选择一个自选扫描目录。"; return; }
        await RunCatalogAction(async () =>
        {
            if (await _viewModel.RemoveSourceDirectoryAsync(source.Id) && RefreshAction is not null) await RefreshAction();
        });
    }

    private async void AutoSyncSourcesClicked(object sender, RoutedEventArgs e)
    {
        var enabled = AutoSyncSourcesBox.IsChecked == true;
        await RunCatalogAction(async () =>
        {
            if (await _viewModel.SetSourceAutoSyncAsync(enabled) && enabled && RefreshAction is not null) await RefreshAction();
        });
        AutoSyncSourcesBox.SetCurrentValue(CheckBox.IsCheckedProperty, _viewModel.AutoSyncSourcesEnabled);
    }

    internal async Task<bool> TryAutomaticRefreshAsync(Func<Task> refresh)
    {
        if (_allowClose || _busy || _nativeDialogOpen || HasTilePress || _drag is not null || ScreenLocked?.Invoke() == true ||
            _viewModel.IsEditing || _viewModel.IsSavingLayout || !_viewModel.IsSceneInteractive ||
            _viewModel.Session.Stage is LauncherStage.Category or LauncherStage.Search) return false;
        await RunCatalogAction(refresh, propagateFailure: true); return true;
    }
}
