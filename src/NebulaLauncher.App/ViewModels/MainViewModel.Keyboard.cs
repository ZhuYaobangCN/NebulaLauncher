using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private string? _keyboardTileId;
    private double? _keyboardColumn;
    private bool _keyboardNavigationActive;
    public string? KeyboardTileId => _keyboardTileId;
    public bool IsKeyboardNavigationActive => _keyboardNavigationActive;
    public SceneTile? KeyboardTile => Tiles.FirstOrDefault(t => t.Id == _keyboardTileId && !t.IsSelected);
    public bool HasKeyboardSelection => IsKeyboardNavigationActive && KeyboardTile is not null && !IsEditing && Session.Stage != LauncherStage.Hidden;
    public string SceneHeading => HasKeyboardSelection ? KeyboardSelectionLabel : Heading;
    public string KeyboardSelectionLabel
    {
        get
        {
            if (!HasKeyboardSelection || KeyboardTile is not { } tile) return "";
            var candidates = KeyboardTiles.OrderBy(t => t.Center.Y).ThenBy(t => t.Center.X).ToArray();
            var index = Array.FindIndex(candidates, t => t.Id == tile.Id) + 1;
            var category = tile.Item is null ? "分类" : _catalog.Categories.First(c => c.Id == tile.Item.CategoryId).Name;
            return $"{(IsSearchScene ? SearchLabel + " · " : "")}{index} / {candidates.Length} · {category} · {tile.Name}";
        }
    }
    private TilePlacement[] KeyboardTiles => Tiles.Where(t => !t.IsSelected).Select(t => t.Placement).ToArray();
    private bool CanNavigateKeyboard => IsSceneInteractive && !IsEditing && !IsSavingLayout && Session.Stage != LauncherStage.Hidden;

    public bool MoveKeyboardSelection(TileDirection direction)
    {
        if (!CanNavigateKeyboard) return false;
        _keyboardNavigationActive = true;
        var next = KeyboardTileNavigation.Move(KeyboardTiles, _keyboardTileId, direction, IsSearchScene,
            _keyboardColumn, _anchor ?? new LayoutPoint(_viewport.Width / 2, _viewport.Height / 2));
        _keyboardTileId = next?.Id;
        if (_keyboardColumn is null || direction is TileDirection.Left or TileDirection.Right || !IsSearchScene)
            _keyboardColumn = next?.Center.X;
        NotifyKeyboardSelection();
        return true;
    }

    public void ResumePointerNavigation()
    {
        if (!_keyboardNavigationActive) return;
        _keyboardNavigationActive = false;
        NotifyKeyboardSelection();
    }

    public async Task ActivateKeyboardSelectionAsync()
    {
        if (!CanNavigateKeyboard || !HasKeyboardSelection || KeyboardTile is not { } tile) return;
        var category = tile.IsCategory;
        await ActivateAsync(tile);
        if (category && Session.Stage == LauncherStage.Category && _keyboardNavigationActive)
        {
            _keyboardTileId = KeyboardTileNavigation.Cycle(KeyboardTiles, null, false);
            _keyboardColumn = KeyboardTile?.Placement.Center.X;
            NotifyKeyboardSelection();
        }
    }

    private void SynchronizeKeyboardSelection()
    {
        if (IsEditing) { ResetKeyboardSelection(); return; }
        if (!KeyboardTiles.Any(t => t.Id == _keyboardTileId))
        {
            _keyboardTileId = _keyboardNavigationActive && IsSearchScene ? KeyboardTileNavigation.Cycle(KeyboardTiles, null, false) : null;
            _keyboardColumn = KeyboardTile?.Placement.Center.X;
        }
        NotifyKeyboardSelection();
    }

    private void ResetKeyboardSelection()
    {
        _keyboardTileId = null; _keyboardColumn = null; _keyboardNavigationActive = false;
        NotifyKeyboardSelection();
    }

    private void NotifyKeyboardSelection()
    {
        foreach (var name in new[] { nameof(KeyboardTileId), nameof(IsKeyboardNavigationActive), nameof(HasKeyboardSelection), nameof(KeyboardSelectionLabel), nameof(SceneHeading) })
            OnPropertyChanged(name);
    }
}
