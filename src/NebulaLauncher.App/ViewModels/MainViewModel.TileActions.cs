using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _deletingApplication;

    public bool CanDeleteApplication => !_deletingApplication && IsApplicationSettingsOpen && !IsSavingLayout &&
        !IsEditing && !IsSettingsOpen && !IsLaunchPromptOpen && !IsActivationPanelOpen &&
        Session.Stage != LauncherStage.Hidden && _catalog.Items.Any(item => item.Id == _applicationSettingsId);

    public async Task<bool> DeleteApplicationAsync()
    {
        if (!CanDeleteApplication) return false;
        var id = _applicationSettingsId!;
        var generation = _applicationSettingsGeneration;
        _deletingApplication = true;
        OnPropertyChanged(nameof(CanDeleteApplication));
        try
        {
            // Deletion is the same reversible visibility change used by the editing drop zone.
            var saved = await SetHiddenAsync(id, true);
            if (saved && generation == _applicationSettingsGeneration && _applicationSettingsId == id &&
                Session.Stage != LauncherStage.Hidden)
                CloseApplicationSettings();
            return saved;
        }
        finally
        {
            _deletingApplication = false;
            OnPropertyChanged(nameof(CanDeleteApplication));
        }
    }

    public SceneTile? BeginPointerEditing(SceneTile tile)
    {
        if (!IsSceneInteractive || IsSavingLayout || Session.Stage == LauncherStage.Hidden || tile.IsSelected ||
            !Tiles.Any(current => ReferenceEquals(current, tile))) return null;
        if (tile.IsCategory ? !_catalog.Categories.Any(category => category.Id == tile.Id) :
            tile.Item is null || !_catalog.Items.Any(item => item.Id == tile.Id)) return null;
        if (IsEditing) return tile;

        if (Session.Stage == LauncherStage.Search)
        {
            if (tile.IsCategory || tile.Item is null) return null;
            var item = _catalog.Items.First(item => item.Id == tile.Id);
            var placement = ArrangeCategories().Tiles.FirstOrDefault(category => category.Id == item.CategoryId);
            if (placement is null || placement.Radius < 24) return null;
            // Search is a transient projection. Organize the existing category rather than persisting search rows.
            Session.Back();
            if (!Session.Expand(item.CategoryId)) return null;
            _anchor = placement.Center;
            _selectedCategoryRadius = placement.Radius;
        }

        ResetKeyboardSelection();
        SetEditing(true);
        Status = "已进入调整布局；拖动图标，完成后点击“完成调整”。";
        Rebuild();
        return Tiles.FirstOrDefault(current => current.Id == tile.Id && !current.IsSelected);
    }
}
