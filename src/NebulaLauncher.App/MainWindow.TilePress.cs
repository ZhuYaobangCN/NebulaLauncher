using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private static readonly TimeSpan TileHoldDelay = TimeSpan.FromMilliseconds(550);
    private TilePressGesture? _tilePress;
    private SceneTile? _pressedTile;
    private HexTileButton? _pressedButton;
    private DispatcherTimer? _tilePressTimer;
    private long _tilePressTimestamp;

    internal bool HasTilePress => _tilePress is not null;
    private TimeSpan TilePressElapsed => Stopwatch.GetElapsedTime(_tilePressTimestamp);
    private bool TilePressContextValid => !_busy && !IsOverlayEntrancePending && !_dialogOpen && !_viewModel.IsEditing &&
        !_viewModel.IsSavingLayout && _viewModel.IsSceneInteractive && ScreenLocked?.Invoke() != true &&
        _viewModel.Session.Stage != LauncherStage.Hidden && _pressedTile is { IsSelected: false } tile &&
        _viewModel.Tiles.Any(current => ReferenceEquals(current, tile)) &&
        _buttons.GetValueOrDefault(tile.Id) == _pressedButton;

    internal bool BeginTilePress(HexTileButton button, SceneTile tile, Point pointer)
    {
        CancelTilePress();
        if (_busy || IsOverlayEntrancePending || _dialogOpen || _drag is not null || _viewModel.IsEditing || _viewModel.IsSavingLayout ||
            !_viewModel.IsSceneInteractive || ScreenLocked?.Invoke() == true ||
            _viewModel.Session.Stage == LauncherStage.Hidden || tile.IsSelected ||
            !_viewModel.Tiles.Any(current => ReferenceEquals(current, tile)) ||
            _buttons.GetValueOrDefault(tile.Id) != button || !double.IsFinite(pointer.X) || !double.IsFinite(pointer.Y)) return false;
        CancelHover();
        _tilePress = new(new(pointer.X, pointer.Y), TileHoldDelay);
        _pressedTile = tile;
        _pressedButton = button;
        _tilePressTimestamp = Stopwatch.GetTimestamp();
        _tilePressTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TileHoldDelay };
        _tilePressTimer.Tick += TilePressTimerTick;
        _tilePressTimer.Start();
        return true;
    }

    private void TilePressTimerTick(object? sender, EventArgs e) =>
        AdvanceTilePress(TilePressElapsed, Mouse.GetPosition(SceneCanvas), Mouse.LeftButton == MouseButtonState.Pressed,
            IsVisible && _pressedButton?.IsMouseCaptured == true, capture: true);

    internal bool AdvanceTilePress(TimeSpan elapsed, Point pointer, bool leftPressed, bool contextValid = true, bool capture = false)
    {
        if (_tilePress is not { } gesture) return false;
        var decision = gesture.Advance(elapsed, new(pointer.X, pointer.Y), leftPressed,
            contextValid && TilePressContextValid, SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        if (decision == TilePressDecision.Pending) return false;
        if (decision == TilePressDecision.Cancelled) { CancelTilePress(); return false; }

        var tile = _pressedTile!;
        var grabOffset = new LayoutPoint(gesture.Start.X - tile.Placement.Center.X, gesture.Start.Y - tile.Placement.Center.Y);
        var viewportPointer = SceneCanvas.TranslatePoint(pointer, SceneScroller);
        CancelTilePress();
        if (_viewModel.BeginPointerEditing(tile) is null) return false;
        // Editing changes the footer and viewport; settle that scene rebuild before taking the new tile identity.
        RootSurface.UpdateLayout();
        var current = _viewModel.Tiles.FirstOrDefault(candidate => candidate.Id == tile.Id && !candidate.IsSelected);
        if (current is null || !_buttons.TryGetValue(tile.Id, out var button) || ScreenLocked?.Invoke() == true) return false;
        pointer = SceneScroller.TranslatePoint(viewportPointer, SceneCanvas);
        var visualCenter = new LayoutPoint(pointer.X - grabOffset.X, pointer.Y - grabOffset.Y);
        if (!BeginTileDrag(button, current, pointer, visualCenter)) return false;
        if (capture && !button.CaptureMouse()) { CancelDrag(); return false; }
        return true;
    }

    internal async Task FinishTilePressAsync(TimeSpan elapsed, Point pointer, bool insideTile)
    {
        if (_drag is not null) { await FinishTileDragAsync(); return; }
        if (_tilePress is not { } gesture) return;
        var tile = _pressedTile!;
        var click = gesture.Release(elapsed, new(pointer.X, pointer.Y), TilePressContextValid, insideTile,
            SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        CancelTilePress();
        if (click && (!tile.IsCategory || _hoverGuard.CanEnter(tile.Id))) await _viewModel.ActivateAsync(tile);
    }

    private bool IsInsidePressedTile(Point pointer)
    {
        if (_pressedTile is not { } tile) return false;
        var radius = tile.Placement.Radius - 2;
        var x = Math.Abs(pointer.X - tile.Placement.Center.X);
        var y = Math.Abs(pointer.Y - tile.Placement.Center.Y);
        return x <= Math.Sqrt(3) * radius / 2 && y <= radius - x / Math.Sqrt(3);
    }

    internal void CancelTilePress()
    {
        _tilePress?.Cancel();
        _tilePress = null;
        _pressedTile = null;
        var button = _pressedButton;
        _pressedButton = null;
        if (_tilePressTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= TilePressTimerTick;
            _tilePressTimer = null;
        }
        if (button?.IsMouseCaptured == true) button.ReleaseMouseCapture();
    }
}
