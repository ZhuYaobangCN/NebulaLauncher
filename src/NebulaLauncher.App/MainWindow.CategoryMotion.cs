using System.Windows;
using System.Windows.Media;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private sealed record CategoryExpansion(string CategoryId, long Started, int Duration,
        LayoutPoint Origin, double CategoryRadius)
    {
        internal long Ends => Started + Duration;
    }

    private sealed record TileMotionFrame(LayoutPoint Center, double Radius, double Opacity);
    private CategoryExpansion? _categoryExpansion;
    private readonly Dictionary<string, TileMotionFrame> _categoryMotionFrames = [];

    // SetViewport may rebuild the scene while expansion is in flight. Sample the displayed
    // state before removing controls, then continue toward the new layout with the same deadline.
    private void PrepareSceneTransitions()
    {
        var now = Environment.TickCount64;
        var categoryId = _viewModel.Session.ActiveCategoryId;
        var canExpand = !_overlayEntrancePending && CanAnimateScene && !_viewModel.IsEditing && !_dialogOpen &&
            _viewModel.Session.Stage == LauncherStage.Category && categoryId is not null;
        var entering = canExpand && (_previousStage != LauncherStage.Category ||
            !_previousTiles.Values.Any(tile => tile.IsSelected && tile.Id == categoryId));
        var continuing = canExpand && _categoryExpansion is { } running &&
            running.CategoryId == categoryId && now < running.Ends;

        _categoryMotionFrames.Clear();
        if (continuing)
            foreach (var (id, button) in _buttons)
                if (button.Tag is SceneTile tile)
                    _categoryMotionFrames[id] = CaptureTileMotionFrame(button, tile);

        StopSceneTransitions(preserveCategoryExpansion: true);
        if (entering && _previousTiles.GetValueOrDefault(categoryId!) is { } source)
            _categoryExpansion = new(categoryId!, now,
                Math.Clamp(_viewModel.Settings.Layout.AnimationMilliseconds + 240, 360, 520),
                source.Placement.Center, source.Placement.Radius);
        else if (!continuing) ClearCategoryExpansion();

        _sceneTransitionUntil = _categoryExpansion?.Ends ?? now + (CanAnimateScene && !_viewModel.IsEditing &&
            _viewModel.Session.Stage != LauncherStage.Hidden ? _viewModel.Settings.Layout.AnimationMilliseconds : 0);
    }

    private static TileMotionFrame CaptureTileMotionFrame(HexTileButton button, SceneTile tile)
    {
        var scale = 1.0;
        var offset = new Vector();
        if (button.RenderTransform is TransformGroup transform)
        {
            if (transform.Children.OfType<ScaleTransform>().FirstOrDefault() is { } scaling) scale = scaling.ScaleX;
            if (transform.Children.OfType<TranslateTransform>().FirstOrDefault() is { } translation)
                offset = new(translation.X, translation.Y);
        }
        return new(new(tile.Placement.Center.X + offset.X, tile.Placement.Center.Y + offset.Y),
            tile.Placement.Radius * scale, button.Opacity);
    }

    private bool AnimateCategoryExpansionTile(HexTileButton button, SceneTile tile)
    {
        if (_categoryExpansion is not { } expansion || expansion.CategoryId != _viewModel.Session.ActiveCategoryId)
            return false;
        var remaining = expansion.Ends - Environment.TickCount64;
        if (remaining <= 0) return true;
        var frame = _categoryMotionFrames.GetValueOrDefault(tile.Id);
        if (frame is null)
        {
            var progress = Math.Clamp(1 - remaining / (double)expansion.Duration, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 4);
            var origin = tile.IsCategory ? expansion.Origin : _viewModel.ExpansionAnchor ?? expansion.Origin;
            var radius = tile.IsCategory ? expansion.CategoryRadius : tile.Placement.Radius * 0.86;
            frame = new(new(origin.X + (tile.Placement.Center.X - origin.X) * eased,
                origin.Y + (tile.Placement.Center.Y - origin.Y) * eased),
                radius + (tile.Placement.Radius - radius) * eased, tile.IsCategory ? 1 : eased);
        }
        var offset = new Vector(frame.Center.X - tile.Placement.Center.X, frame.Center.Y - tile.Placement.Center.Y);
        var motion = new SceneElementMotion(button);
        _tileTransitions[button] = motion;
        motion.Start(frame.Opacity, 1, (int)remaining, true, frame.Radius / tile.Placement.Radius, offset,
            blockHitTesting: !tile.IsCategory, completed: () => FinishTileTransition(button, motion));
        return true;
    }

    private void ClearCategoryExpansion()
    {
        _categoryExpansion = null;
        _categoryMotionFrames.Clear();
    }
}
