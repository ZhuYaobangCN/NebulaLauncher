using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private readonly Dictionary<FrameworkElement, SceneElementMotion> _tileTransitions = [];
    private readonly Dictionary<FrameworkElement, SceneElementMotion> _launchPanelTransitions = [];
    private readonly Dictionary<FrameworkElement, long> _launchPanelMotionRevisions = [];
    private readonly Dictionary<FrameworkElement, SceneElementMotion> _applicationPanelTransitions = [];
    private readonly Dictionary<FrameworkElement, long> _applicationPanelMotionRevisions = [];
    private SceneElementMotion? _overlayEntrance;
    private long _overlayEntranceGeneration;
    private long _overlayEntranceStarted;
    private int _overlayEntranceDuration;
    private bool _overlayEntrancePending, _overlayEntrancePlaying, _overlayEntranceQueued;
    private long _launchPanelMotionGeneration;
    private long _applicationPanelMotionGeneration;
    private bool _activationPanelWasOpen, _networkPanelWasOpen;
    private bool _contextMenuWasOpen, _applicationDetailWasOpen;

    private bool CanAnimateScene => _animationsEnabled && SystemParameters.ClientAreaAnimation &&
        _viewModel.Settings.Layout.AnimationMilliseconds > 0;

    internal bool IsOverlayEntrancePending => _overlayEntrancePending;
    internal long OverlayEntranceGeneration => _overlayEntranceGeneration;

    // Mark the opening before VM.Open can rebuild the old viewport. No clock runs yet.
    internal long BeginOverlayEntrance()
    {
        StopLauncherMotion();
        _overlayEntrancePending = CanAnimateScene;
        return _overlayEntranceGeneration;
    }

    // Call after VM.Open and before creating/showing/repositioning the native window.
    // The opaque base frame is never presented, even when showing triggers nested layout.
    internal void PrepareOverlayEntranceFrame()
    {
        if (!_overlayEntrancePending || _overlayEntrancePlaying) return;
        if (!CanAnimateScene) { CancelOverlayEntrance(); return; }
        _overlayEntrance?.Dispose();
        var motion = new SceneElementMotion(RootSurface);
        _overlayEntrance = motion;
        motion.Prepare(0);
        PrepareWallpaperEntrance();
    }

    internal void QueueOverlayEntrance()
    {
        if (!_overlayEntrancePending || _overlayEntranceQueued || _overlayEntrancePlaying) return;
        _overlayEntranceQueued = true;
        var generation = _overlayEntranceGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (generation != _overlayEntranceGeneration || !_overlayEntrancePending) return;
            RootSurface.UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => StartOverlayEntrance(generation)));
        }));
    }

    // The shared path is also rendered off-screen by DesktopChecks; it never shows a window or moves input.
    internal void StartOverlayEntrance(long generation, bool requireVisible = true)
    {
        if (generation != _overlayEntranceGeneration || !_overlayEntrancePending || _overlayEntrancePlaying) return;
        if (!CanAnimateScene || requireVisible && !IsVisible || _dialogOpen || _viewModel.IsEditing || _allowClose ||
            _viewModel.Session.Stage != LauncherStage.Overview || ScreenLocked?.Invoke() == true)
        { CancelOverlayEntrance(); return; }
        _overlayEntranceQueued = false;
        _overlayEntrancePlaying = true;
        _overlayEntranceStarted = Environment.TickCount64;
        _overlayEntranceDuration = Math.Clamp(_viewModel.Settings.Layout.AnimationMilliseconds + 80, 220, 300);
        StartWallpaperEntrance();
        _sceneTransitionUntil = Math.Max(_sceneTransitionUntil, _overlayEntranceStarted + _overlayEntranceDuration);
        foreach (var tile in _viewModel.Tiles)
            if (_buttons.TryGetValue(tile.Id, out var button)) AnimateOpeningTile(button, tile);
        var motion = _overlayEntrance ?? new SceneElementMotion(RootSurface);
        _overlayEntrance = motion;
        motion.Start(0, _viewModel.SceneOpacity, _overlayEntranceDuration, true,
            completed: () =>
            {
                if (generation != _overlayEntranceGeneration) return;
                _overlayEntrancePending = _overlayEntrancePlaying = false;
                if (ReferenceEquals(_overlayEntrance, motion)) _overlayEntrance = null;
                motion.Dispose();
                ResumeOverviewHoverAfterEntrance();
            });
    }

    internal void ReconcileOverlayEntranceWithScene()
    {
        if (_overlayEntrancePending && _viewModel.Session.Stage != LauncherStage.Overview)
            CancelOverlayEntrance();
    }

    private void CancelOverlayEntrance()
    {
        StopWallpaperEntrance();
        _overlayEntranceGeneration++;
        _overlayEntrancePending = _overlayEntrancePlaying = _overlayEntranceQueued = false;
        _overlayEntrance?.Dispose();
        _overlayEntrance = null;
    }

    private void AnimateOpeningTile(HexTileButton button, SceneTile tile)
    {
        if (!_overlayEntrancePlaying || !CanAnimateScene) return;
        var elapsed = Math.Max(0, Environment.TickCount64 - _overlayEntranceStarted);
        if (elapsed >= _overlayEntranceDuration) return;
        var index = _viewModel.Tiles.TakeWhile(candidate => candidate.Id != tile.Id).Count();
        var delay = Math.Min(48, index * 12);
        var localProgress = Math.Clamp((elapsed - delay) / (double)(_overlayEntranceDuration - delay), 0, 1);
        var remaining = Math.Max(1, _overlayEntranceDuration - (int)Math.Max(elapsed, delay));
        var eased = 1 - Math.Pow(1 - localProgress, 4);
        var scale = 0.92 + 0.08 * eased;
        var direction = new Vector(tile.Placement.Center.X - _viewModel.Extent.Width / 2,
            tile.Placement.Center.Y - _viewModel.Extent.Height / 2);
        if (direction.LengthSquared > 0.000001) direction.Normalize();
        var offset = -direction * Math.Min(12, tile.Placement.Radius * 0.12) * (1 - eased);
        var motion = new SceneElementMotion(button);
        _tileTransitions[button] = motion;
        // RootSurface owns the only fade; these clocks move geometry without a second opacity ramp.
        motion.Start(1, 1, remaining, true, scale, offset, blockHitTesting: true,
            completed: () => FinishTileTransition(button, motion),
            delayMilliseconds: Math.Max(0, delay - (int)elapsed), animateOpacity: false);
    }

    private void AnimateSceneTile(HexTileButton button, SceneTile tile)
    {
        if (_tileTransitions.Remove(button, out var old)) old.Dispose();
        if (_overlayEntrancePending)
        {
            if (_overlayEntrancePlaying) AnimateOpeningTile(button, tile);
            return;
        }
        if (!CanAnimateScene || _viewModel.IsEditing || _dialogOpen ||
            _viewModel.Session.Stage == LauncherStage.Hidden) return;
        if (AnimateCategoryExpansionTile(button, tile)) return;
        var previous = _previousTiles.GetValueOrDefault(tile.Id);
        var fromRadius = previous?.Placement.Radius ?? tile.Placement.Radius * 0.86;
        var origin = previous?.Placement.Center ?? (!tile.IsCategory ? _viewModel.ExpansionAnchor : null) ?? tile.Placement.Center;
        var offset = new Vector(origin.X - tile.Placement.Center.X, origin.Y - tile.Placement.Center.Y);
        var scale = fromRadius / tile.Placement.Radius;
        if (previous is not null && Math.Abs(scale - 1) < 0.000001 && offset.LengthSquared < 0.000001) return;
        var motion = new SceneElementMotion(button);
        _tileTransitions[button] = motion;
        motion.Start(previous is null ? 0 : 1, 1, _viewModel.Settings.Layout.AnimationMilliseconds, true,
            scale, offset, blockHitTesting: !tile.IsCategory, completed: () => FinishTileTransition(button, motion));
    }

    private void FinishTileTransition(FrameworkElement element, SceneElementMotion motion)
    {
        if (_tileTransitions.GetValueOrDefault(element) == motion) _tileTransitions.Remove(element);
        motion.Dispose();
        if (_tileTransitions.Count == 0) ClearCategoryExpansion();
    }

    private void StopSceneTransitions(bool preserveCategoryExpansion = false)
    {
        foreach (var motion in _tileTransitions.Values) motion.Dispose();
        _tileTransitions.Clear();
        if (!preserveCategoryExpansion) ClearCategoryExpansion();
    }

    // Called before the other property-change actions, so cancellation takes effect immediately.
    private void UpdateLauncherMotion(PropertyChangedEventArgs change)
    {
        if (change.PropertyName is nameof(MainViewModel.IsActivationPanelOpen) or nameof(MainViewModel.IsLaunchPromptOpen))
        {
            QueueLaunchPanelTransition(WindowPickerPanel, _viewModel.IsActivationPanelOpen, ref _activationPanelWasOpen);
            QueueLaunchPanelTransition(NetworkLaunchPanel, _viewModel.IsLaunchPromptOpen, ref _networkPanelWasOpen);
        }
        if (change.PropertyName is nameof(MainViewModel.IsApplicationSettingsOpen) or nameof(MainViewModel.IsApplicationContextMenuOpen) or nameof(MainViewModel.IsApplicationDetailSettingsOpen))
        {
            QueueApplicationPanelTransition(ApplicationSettingsPanel, _viewModel.IsApplicationContextMenuOpen, ref _contextMenuWasOpen, isDetail: false);
            QueueApplicationPanelTransition(ApplicationDetailSettingsPanel, _viewModel.IsApplicationDetailSettingsOpen, ref _applicationDetailWasOpen, isDetail: true);
        }
        if (change.PropertyName is nameof(MainViewModel.IsSettingsOpen) or nameof(MainViewModel.IsApplicationSettingsOpen) or
            nameof(MainViewModel.IsActivationPanelOpen) or nameof(MainViewModel.IsLaunchPromptOpen) or
            nameof(MainViewModel.IsEditing) or nameof(MainViewModel.IsSceneInteractive))
        {
            if (_dialogOpen || _viewModel.IsEditing || !_viewModel.IsSceneInteractive)
            {
                StopSceneTransitions();
                // VM.Open first closes stale panels while still hidden. Its preparation
                // marker must survive those notifications until the transparent frame is set.
                if (_overlayEntrance is not null || _overlayEntrancePlaying) CancelOverlayEntrance();
            }
        }
        if (_viewModel.IsSettingsOpen || _viewModel.IsApplicationSettingsOpen || _viewModel.IsEditing ||
            _viewModel.Session.Stage == LauncherStage.Hidden || ScreenLocked?.Invoke() == true)
            StopLaunchPanelTransitions();
        if (_viewModel.IsSettingsOpen || !_viewModel.IsApplicationSettingsOpen || _viewModel.IsEditing ||
            _viewModel.Session.Stage == LauncherStage.Hidden || ScreenLocked?.Invoke() == true)
            StopApplicationPanelTransitions();
    }

    private void QueueLaunchPanelTransition(Border panel, bool isOpen, ref bool wasOpen)
    {
        if (wasOpen == isOpen) return;
        wasOpen = isOpen;
        var revision = _launchPanelMotionRevisions.GetValueOrDefault(panel) + 1;
        _launchPanelMotionRevisions[panel] = revision;
        if (_launchPanelTransitions.Remove(panel, out var old)) old.Dispose();
        if (!isOpen) return;
        var generation = _launchPanelMotionGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (generation != _launchPanelMotionGeneration || _launchPanelMotionRevisions.GetValueOrDefault(panel) != revision ||
                !CanAnimateScene || !IsVisible || _allowClose ||
                !panel.IsVisible || _viewModel.Session.Stage == LauncherStage.Hidden ||
                _viewModel.IsSettingsOpen || _viewModel.IsApplicationSettingsOpen || _viewModel.IsEditing ||
                ScreenLocked?.Invoke() == true) return;
            var stillOpen = ReferenceEquals(panel, WindowPickerPanel)
                ? _viewModel.IsActivationPanelOpen : _viewModel.IsLaunchPromptOpen;
            if (!stillOpen || _launchPanelTransitions.ContainsKey(panel)) return;
            var motion = new SceneElementMotion(panel);
            _launchPanelTransitions[panel] = motion;
            motion.Start(0, 1, 160, true, offset: new Vector(0, 6), completed: () =>
            {
                if (_launchPanelTransitions.GetValueOrDefault(panel) == motion) _launchPanelTransitions.Remove(panel);
                motion.Dispose();
            });
        }));
    }

    private void QueueApplicationPanelTransition(Border panel, bool isOpen, ref bool wasOpen, bool isDetail)
    {
        if (wasOpen == isOpen) return;
        wasOpen = isOpen;
        var revision = _applicationPanelMotionRevisions.GetValueOrDefault(panel) + 1;
        _applicationPanelMotionRevisions[panel] = revision;
        if (_applicationPanelTransitions.Remove(panel, out var old)) old.Dispose();
        if (!isOpen) return;
        var generation = _applicationPanelMotionGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (generation != _applicationPanelMotionGeneration || _applicationPanelMotionRevisions.GetValueOrDefault(panel) != revision ||
                !CanAnimateScene || !IsVisible || _allowClose ||
                !panel.IsVisible || _viewModel.Session.Stage == LauncherStage.Hidden ||
                _viewModel.IsSettingsOpen || _viewModel.IsEditing ||
                ScreenLocked?.Invoke() == true) return;
            var stillOpen = isDetail ? _viewModel.IsApplicationDetailSettingsOpen : _viewModel.IsApplicationContextMenuOpen;
            if (!stillOpen || _applicationPanelTransitions.ContainsKey(panel)) return;
            var offsetY = isDetail ? 6 : (_applicationContextOpensUp ? 6 : -6);
            var duration = isDetail ? 150 : 110;
            var motion = new SceneElementMotion(panel);
            _applicationPanelTransitions[panel] = motion;
            motion.Start(0, 1, duration, true, offset: new Vector(0, offsetY), completed: () =>
            {
                if (_applicationPanelTransitions.GetValueOrDefault(panel) == motion) _applicationPanelTransitions.Remove(panel);
                motion.Dispose();
            });
        }));
    }

    private void StopApplicationPanelTransitions()
    {
        _applicationPanelMotionGeneration++;
        foreach (var motion in _applicationPanelTransitions.Values) motion.Dispose();
        _applicationPanelTransitions.Clear();
        _contextMenuWasOpen = _applicationDetailWasOpen = false;
    }

    private void StopLaunchPanelTransitions()
    {
        _launchPanelMotionGeneration++;
        foreach (var motion in _launchPanelTransitions.Values) motion.Dispose();
        _launchPanelTransitions.Clear();
        _activationPanelWasOpen = _networkPanelWasOpen = false;
    }

    private void StopLauncherMotion()
    {
        StopSceneTransitions();
        StopLaunchPanelTransitions();
        StopApplicationPanelTransitions();
        CancelOverlayEntrance();
    }

    private void DisposeLauncherMotion()
    {
        StopLauncherMotion();
    }
}
