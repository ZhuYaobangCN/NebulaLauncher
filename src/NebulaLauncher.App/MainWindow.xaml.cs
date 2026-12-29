using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Search;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IPointerController _pointer;
    private readonly IInputMethodController? _inputMethods;
    private IDisposable? _englishScope;
    private bool _englishScopeActive;
    private bool _sceneInputMode;
    private DependencyObject? _sceneInputElement;
    private bool _sceneInputElementImeEnabled;
    private readonly bool _animationsEnabled;
    private DispatcherTimer? _hoverTimer;
    private Dictionary<string, SceneTile> _previousTiles = [];
    private bool _allowClose;
    private bool _nativeDialogOpen;
    private bool _dialogOpen => _nativeDialogOpen || _viewModel.IsWidgetLibraryOpen || _viewModel.IsSettingsOpen || _viewModel.IsLaunchPromptOpen || _viewModel.IsApplicationSettingsOpen || _viewModel.IsActivationPanelOpen;
    private bool _busy;
    internal bool CanPrepareExit => !_busy && !_nativeDialogOpen && !_viewModel.IsSavingLayout &&
        !_viewModel.IsSavingShortcuts && !_viewModel.IsSavingAuxiliaryFeatures && !_viewModel.IsRecordingShortcut &&
        !_viewModel.Network.IsBusy;
    private readonly HoverReentryGuard _hoverGuard = new();
    private LauncherStage _previousStage = LauncherStage.Hidden;
    private Point? _lastPointerPosition;
    private readonly IApplicationIconProvider? _icons;
    private CancellationTokenSource? _iconLoading;
    private PointerDrag? _drag;
    private SceneTile? _dragTile;
    private HexTileButton? _dragButton;
    private System.Windows.Shapes.Polygon? _dropIndicator;
    private DispatcherTimer? _dragScrollTimer;
    private bool _previousEditing;
    private bool _compactChrome;
    private bool _overRemoveTarget;
    private string? _transferCategory;
    private readonly Dictionary<string, Border> _transferTargets = [];
    private readonly Dictionary<string, HexTileButton> _buttons = [];
    private (HexTileButton Button, SceneTile Tile)? _swapPreview;

    public MainWindow(MainViewModel viewModel, IPointerController pointer, bool animationsEnabled = true,
        IApplicationIconProvider? icons = null, IInputMethodController? inputMethods = null)
    {
        _viewModel = viewModel;
        _pointer = pointer;
        _inputMethods = inputMethods;
        _animationsEnabled = animationsEnabled;
        _icons = icons;
        InitializeComponent();
        BrandIcon.Source = (DrawingImage)System.Windows.Application.LoadComponent(new Uri("/NebulaLauncher.App;component/Assets/nebula-icon.xaml", UriKind.Relative));
        using (var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/NebulaLauncher.App;component/Assets/nebula.ico")).Stream)
            Icon = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Single(f => f.PixelWidth == 64);
        DataContext = viewModel;
        ApplyActiveSkin();
        RefreshRecentApplications();
        GeneralTab.IsChecked = true;
        _viewModel.PropertyChanged += ViewModelPropertyChanged;
        _viewModel.SceneChanged += SceneChanged;
        _viewModel.HideRequested += HideRequested;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += (_, e) => ReleaseSceneActivationHold(e);
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) CancelTilePress();
            if (!_dialogOpen) _viewModel.ResumePointerNavigation();
        };
        PreviewGotKeyboardFocus += (_, e) =>
        {
            if (_sceneInputMode && !_dialogOpen) UpdateSceneInputElement(e.NewFocus as DependencyObject);
        };
        PreviewMouseUp += async (_, e) =>
        {
            if (_viewModel.IsWidgetLibraryOpen && e.ChangedButton == MouseButton.Right)
            { _viewModel.CloseWidgetLibrary(); e.Handled = true; return; }
            if (_viewModel.IsApplicationSettingsOpen && e.ChangedButton == MouseButton.Right)
            { if (!_nativeDialogOpen) _viewModel.CloseApplicationSettings(); e.Handled = true; return; }
            if ((_viewModel.IsLaunchPromptOpen || _viewModel.IsActivationPanelOpen) && e.ChangedButton == MouseButton.Right)
            { _viewModel.CancelPendingLaunch(); e.Handled = true; return; }
            if (SettingsPanel.Visibility == Visibility.Visible && e.ChangedButton == MouseButton.Right)
            { CloseSettingsPanel(); e.Handled = true; return; }
            if (HasTilePress)
            {
                e.Handled = true;
                if (e.ChangedButton == MouseButton.Left)
                {
                    var point = e.GetPosition(SceneCanvas);
                    await FinishTilePressAsync(TilePressElapsed, point, IsInsidePressedTile(point));
                }
                else if (e.ChangedButton == MouseButton.Right) CancelTilePress();
                return;
            }
            if (_drag is not null)
            {
                e.Handled = true;
                if (e.ChangedButton == MouseButton.Left) await FinishTileDragAsync();
                else if (e.ChangedButton == MouseButton.Right) CancelDrag();
                return;
            }
            if (!_dialogOpen && e.ChangedButton == MouseButton.Right)
            {
                e.Handled = true;
                var source = e.OriginalSource as DependencyObject;
                while (source is not null && source is not Button { Tag: SceneTile })
                    source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
                var tileButton = source as Button;
                var tile = tileButton?.Tag as SceneTile;
                if (tile?.Item is not null && !_viewModel.IsEditing)
                {
                    SetApplicationContextAnchor(ResolveApplicationContextAnchor(e, tileButton));
                    await _viewModel.OpenApplicationSettingsAsync(tile);
                }
                else _viewModel.SecondaryAction();
            }
        };
        PreviewMouseMove += (_, _) =>
        {
            if (HasTilePress)
            {
                AdvanceTilePress(TilePressElapsed, Mouse.GetPosition(SceneCanvas),
                    Mouse.LeftButton == MouseButtonState.Pressed, IsVisible, capture: true);
                return;
            }
            if (_drag is not null)
            {
                if (Mouse.LeftButton != MouseButtonState.Pressed) { CancelDrag(); return; }
                UpdateTileDrag(Mouse.GetPosition(SceneCanvas));
                return;
            }
            var position = Mouse.GetPosition(SceneScroller);
            if (_lastPointerPosition == position) return;
            _lastPointerPosition = position;
            var keyboardOwned = _viewModel.IsKeyboardNavigationActive;
            if (!_dialogOpen) _viewModel.ResumePointerNavigation();
            if (_viewModel.Session.Stage == LauncherStage.Overview)
            {
                _hoverGuard.PointerMoved(CategoryAt(position));
                if (keyboardOwned && CategoryAt(position) is { } id && _buttons.TryGetValue(id, out var button)) ScheduleHover(button, id);
            }
        };
        Closing += OnClosing;
        Deactivated += (_, _) => { ResetSceneActivationHold(); if (!_dialogOpen && IsVisible) _viewModel.Hide(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) { StopLauncherMotion(); CancelHover(); CancelDrag(); } UpdateInputScope(); };
        Activated += (_, _) => UpdateInputScope();
        PreviewMouseWheel += (_, _) => CancelTilePress();
        LostMouseCapture += (_, _) => { CancelTilePress(); if (_drag is not null) CancelDrag(); };
    }

    public FrameworkElement SnapshotSurface => RootSurface;
    public Func<Task>? RefreshAction { get; set; }
    public Func<string[], Task>? ImportAction { get; set; }
    public Func<bool>? ScreenLocked { get; set; }
    public Action<string>? OpenClashAction { get; set; }

    public void OpenOverlay()
    {
        if (_allowClose || ScreenLocked?.Invoke() == true) return;
        if (_viewModel.IsWidgetLibraryOpen || _viewModel.IsLaunchPromptOpen || _viewModel.IsSettingsOpen || _viewModel.IsApplicationSettingsOpen || _viewModel.IsActivationPanelOpen)
        { Topmost = true; Show(); Activate(); Focus(); return; }
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        var opening = BeginOverlayEntrance();
        _previousTiles.Clear();
        _viewModel.Open();
        PrepareOverlayEntranceFrame();
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var bounds = screen.Bounds;
        // Screen coordinates are physical pixels; WPF receives the per-monitor DPI change.
        SetWindowPos(handle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
        Show();
        SetWindowPos(handle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
        Activate();
        Focus();
        QueueSceneFocus();
        SceneScroller.ScrollToTop();
        RootSurface.UpdateLayout();
        QueueOverlayEntrance();
        if (_viewModel.Settings.CenterCursorOnOpen)
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (opening == OverlayEntranceGeneration && IsVisible && IsActive && _viewModel.Session.Stage == LauncherStage.Overview &&
                    !_pointer.MoveTo(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2))
                    _viewModel.Status = "未能移动鼠标到中央，仍可正常选择分类。";
            }));
    }

    public void ToggleOverlay()
    {
        if (_allowClose || ScreenLocked?.Invoke() == true) return;
        if (IsVisible) _viewModel.Hide();
        else OpenOverlay();
    }

    // Explicit external launches show the current scene instead of toggling or resetting it.
    public void ActivateExistingOverlay()
    {
        if (_allowClose || ScreenLocked?.Invoke() == true || _nativeDialogOpen) return;
        if (!IsVisible) { OpenOverlay(); return; }
        Topmost = true;
        Activate();
    }

    public void PrepareQuit()
    {
        _allowClose = true;
        _viewModel.Hide();
    }

    public void Quit()
    {
        _allowClose = true;
        Close();
    }

    private void SceneChanged(object? sender, EventArgs e)
    {
        ReconcileOverlayEntranceWithScene();
        PrepareSceneTransitions();
        NormalFooter.Visibility = _viewModel.IsEditing ? Visibility.Collapsed : Visibility.Visible;
        CancelDrag();
        CancelHover();
        _iconLoading?.Cancel();
        _iconLoading?.Dispose();
        _iconLoading = new CancellationTokenSource();
        var isOverview = _viewModel.Session.Stage == LauncherStage.Overview;
        if (isOverview && (_previousStage != LauncherStage.Overview || _previousEditing && !_viewModel.IsEditing))
        {
            var position = Mouse.GetPosition(SceneScroller);
            _lastPointerPosition = position;
            _hoverGuard.Reset(_previousStage is LauncherStage.Category or LauncherStage.Search || _previousEditing ? CategoryAt(position) : null);
        }
        _previousEditing = _viewModel.IsEditing;
        _previousStage = _viewModel.Session.Stage;
        CenterGuide.Visibility = isOverview ? Visibility.Visible : Visibility.Collapsed;
        SceneCanvas.Children.Clear();
        _buttons.Clear();
        SceneCanvas.Width = _viewModel.Extent.Width;
        SceneCanvas.Height = _viewModel.Extent.Height;
        if (isOverview || _viewModel.IsSearchScene) SceneScroller.ScrollToTop();
        if (_viewModel.IsSearchScene)
            foreach (var group in _viewModel.SearchGroups)
            {
                var label = new TextBlock { Text = $"{group.Name}  ·  {group.Count}", FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(group.Accent)), IsHitTestVisible = false };
                Canvas.SetLeft(label, group.Heading.X); Canvas.SetTop(label, group.Heading.Y); SceneCanvas.Children.Add(label);
            }
        foreach (var tile in _viewModel.Tiles)
        {
            var button = new HexTileButton(tile, _animationsEnabled && !_viewModel.IsEditing,
                _viewModel.ApplicationIconScalePercent, _viewModel.ActiveSkin.Palette);
            if (!tile.IsCategory) button.SetRuntimePresence(_viewModel.RuntimePresence.GetValueOrDefault(tile.Id), _viewModel.RuntimeDescription(tile.Id));
            button.Tag = tile;
            if (_viewModel.IsEditing && !tile.IsSelected) button.Cursor = Cursors.SizeAll;
            Canvas.SetLeft(button, tile.Placement.Center.X - tile.Placement.Radius);
            Canvas.SetTop(button, tile.Placement.Center.Y - tile.Placement.Radius);
            button.Click += (_, _) =>
            {
                if (!_busy && !IsOverlayEntrancePending && !_dialogOpen && (!tile.IsCategory || _hoverGuard.CanEnter(tile.Id))) _viewModel.Activate(tile);
            };
            button.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                var point = e.GetPosition(SceneCanvas);
                if (_viewModel.IsEditing)
                {
                    if (BeginTileDrag(button, tile, point) && !button.CaptureMouse()) CancelDrag();
                }
                else if (BeginTilePress(button, tile, point) && !button.CaptureMouse()) CancelTilePress();
            };
            if (tile.IsCategory && !tile.IsSelected)
            {
                button.MouseEnter += (_, _) => ScheduleHover(button, tile.Id);
                button.MouseLeave += (_, _) => CancelHover();
            }
            SceneCanvas.Children.Add(button);
            _buttons[tile.Id] = button;
            if (tile.Item is { } item && (_icons is not null || _viewModel.GetCustomIconPath(item.Id) is not null))
                LoadIconAsync(button, item.Id, item.Target, _iconLoading.Token);
            if (!_viewModel.IsEditing && _animationsEnabled && _viewModel.Settings.Layout.AnimationMilliseconds > 0)
                Animate(button, tile);
        }
        _previousTiles = _viewModel.Tiles.ToDictionary(x => x.Id);
        UpdateKeyboardSelectionVisuals();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(EnsureKeyboardSelectionVisible));
        UpdateInputScope();
    }

    private void Animate(HexTileButton button, SceneTile tile) => AnimateSceneTile(button, tile);

    private void ScheduleHover(HexTileButton button, string categoryId)
    {
        CancelHover();
        if (_busy || IsOverlayEntrancePending || HasTilePress || _dialogOpen || _viewModel.IsKeyboardNavigationActive || _viewModel.IsEditing || _viewModel.IsSavingLayout || !_hoverGuard.CanEnter(categoryId)) return;
        _hoverTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, _viewModel.Settings.Layout.HoverDelayMilliseconds))
        };
        _hoverTimer.Tick += (_, _) =>
        {
            CancelHover();
            if (!_busy && !IsOverlayEntrancePending && !HasTilePress && !_dialogOpen && !_viewModel.IsKeyboardNavigationActive && !_viewModel.IsEditing && !_viewModel.IsSavingLayout && IsVisible && button.IsMouseOver && _hoverGuard.CanEnter(categoryId) &&
                _viewModel.Session.Stage == LauncherStage.Overview)
                _viewModel.Expand(categoryId);
        };
        _hoverTimer.Start();
    }

    private void ResumeOverviewHoverAfterEntrance()
    {
        if (!IsVisible || !IsActive || _viewModel.Session.Stage != LauncherStage.Overview ||
            _viewModel.IsKeyboardNavigationActive || ScreenLocked?.Invoke() == true) return;
        var category = CategoryAt(Mouse.GetPosition(SceneScroller));
        if (category is not null && _buttons.TryGetValue(category, out var button)) ScheduleHover(button, category);
    }

    private string? CategoryAt(Point position)
    {
        foreach (var tile in _viewModel.Tiles.Where(x => x.IsCategory))
        {
            var radius = tile.Placement.Radius - 2;
            var x = Math.Abs(position.X - tile.Placement.Center.X);
            var y = Math.Abs(position.Y - tile.Placement.Center.Y);
            if (x <= Math.Sqrt(3) * radius / 2 && y <= radius - x / Math.Sqrt(3)) return tile.Id;
        }
        return null;
    }

    private async void LoadIconAsync(HexTileButton button, string itemId, LaunchTarget target, CancellationToken cancellationToken)
    {
        var key = new ApplicationIconKey(itemId, target, _viewModel.GetCustomIconPath(itemId), _viewModel.IconStore);
        if (cancellationToken.IsCancellationRequested) return;
        if (_decodedApplicationIcons.TryGet(key) is { } cached) button.SetIcon(cached);
        else button.BeginIconLoad();
        try
        {
            // Revalidate on the normal provider path so changed shortcut resources
            // and missing custom files still refresh, without clearing a known image.
            var bytes = await ReadApplicationIconAsync(key, cancellationToken);
            if (cancellationToken.IsCancellationRequested || key.CustomPath != _viewModel.GetCustomIconPath(itemId) ||
                !ReferenceEquals(key.Store, _viewModel.IconStore)) return;
            if (bytes is null)
            {
                _decodedApplicationIcons.Remove(key);
                button.ResetIcon();
                return;
            }
            button.SetIcon(_decodedApplicationIcons.GetOrDecode(key, bytes));
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or
            NotSupportedException or ArgumentException or InvalidOperationException or FormatException or COMException)
        {
            // A failed first read reveals the neutral symbol once; a refresh failure
            // retains the last known image. Canceled/obsolete scenes remain untouched.
            if (!cancellationToken.IsCancellationRequested && key.CustomPath == _viewModel.GetCustomIconPath(itemId) &&
                ReferenceEquals(key.Store, _viewModel.IconStore) && _decodedApplicationIcons.TryGet(key) is null)
                button.ResetIcon();
        }
    }

    private void CancelHover()
    {
        _hoverTimer?.Stop();
        _hoverTimer = null;
    }

    internal bool BeginTileDrag(HexTileButton button, SceneTile tile, Point pointer, LayoutPoint? visualCenter = null)
    {
        if (_busy || _dialogOpen || !_viewModel.IsEditing || _viewModel.IsSavingLayout || tile.IsSelected ||
            !_viewModel.Tiles.Any(t => ReferenceEquals(t, tile))) return false;
        CancelDrag();
        CancelHover();
        var center = visualCenter ?? tile.Placement.Center;
        _drag = new(new(pointer.X, pointer.Y), center);
        Canvas.SetLeft(button, center.X - tile.Placement.Radius);
        Canvas.SetTop(button, center.Y - tile.Placement.Radius);
        QuickUndoButton.SetCurrentValue(IsEnabledProperty, false);
        _dragTile = tile;
        _dragButton = button;
        if (!tile.IsCategory) BuildTransferTargets();
        button.Focus();
        _dragScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _dragScrollTimer.Tick += (_, _) =>
        {
            if (_drag is not { HasMoved: true } || _dragTile!.IsCategory || _overRemoveTarget) return;
            var headerPoint = Mouse.GetPosition(TransferScroller);
            if (headerPoint.Y >= 0 && headerPoint.Y <= TransferScroller.ActualHeight &&
                headerPoint.X >= 0 && headerPoint.X <= TransferScroller.ActualWidth)
            {
                var horizontal = headerPoint.X < 48 ? -1 : headerPoint.X > TransferScroller.ActualWidth - 48 ? 1 : 0;
                if (horizontal != 0)
                {
                    TransferScroller.ScrollToHorizontalOffset(TransferScroller.HorizontalOffset + horizontal * 18);
                    TransferScroller.UpdateLayout();
                    UpdateTileDrag(Mouse.GetPosition(SceneCanvas));
                }
                return;
            }
            var p = Mouse.GetPosition(SceneScroller);
            if (p.Y < 0 || p.Y > SceneScroller.ActualHeight) return;
            var direction = p.Y < 48 ? -1 : p.Y > SceneScroller.ActualHeight - 48 ? 1 : 0;
            if (direction == 0) return;
            if (direction > 0)
                SceneCanvas.Height = Math.Max(SceneCanvas.Height, _viewModel.Extent.Height + _dragTile.Placement.Radius * 3);
            SceneScroller.ScrollToVerticalOffset(SceneScroller.VerticalOffset + direction * 18);
            SceneScroller.UpdateLayout();
            UpdateTileDrag(Mouse.GetPosition(SceneCanvas));
        };
        _dragScrollTimer.Start();
        return true;
    }

    internal void UpdateTileDrag(Point pointer)
    {
        if (_drag is null) return;
        _drag.Update(new(pointer.X, pointer.Y), SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        if (!_drag.HasMoved) return;
        var tile = _dragTile!;
        var center = _drag.Center;
        Canvas.SetLeft(_dragButton!, center.X - tile.Placement.Radius);
        Canvas.SetTop(_dragButton!, center.Y - tile.Placement.Radius);
        Panel.SetZIndex(_dragButton!, 10);
        _dragButton!.Opacity = 0.65;
        _transferCategory = null;
        if (!tile.IsCategory)
        {
            TransferPanel.Visibility = Visibility.Visible;
            TransferPanel.UpdateLayout();
            var viewportPoint = SceneCanvas.TranslatePoint(pointer, TransferScroller);
            var inViewport = new Rect(0, 0, TransferScroller.ActualWidth, TransferScroller.ActualHeight).Contains(viewportPoint);
            foreach (var (id, target) in _transferTargets)
            {
                var local = SceneCanvas.TranslatePoint(pointer, target);
                var over = inViewport && new Rect(0, 0, target.ActualWidth, target.ActualHeight).Contains(local);
                target.Background = over ? new SolidColorBrush(Color.FromRgb(42, 81, 87)) : Brushes.Transparent;
                if (over) _transferCategory = id;
            }
        }
        var targetPoint = SceneCanvas.TranslatePoint(pointer, RemoveTarget);
        _overRemoveTarget = _viewModel.IsEditing && targetPoint.X >= 0 && targetPoint.Y >= 0 &&
            targetPoint.X <= RemoveTarget.ActualWidth && targetPoint.Y <= RemoveTarget.ActualHeight;
        RemoveTarget.Background = _overRemoveTarget ? Brushes.Maroon : new SolidColorBrush(Color.FromRgb(56, 35, 44));
        RemoveTargetText.Text = _overRemoveTarget ? "松开左键移除 · 可恢复" : "拖到这里移除图标";
        if (_overRemoveTarget || _transferCategory is not null)
        {
            RestoreSwapPreview();
            if (_dropIndicator is not null) SceneCanvas.Children.Remove(_dropIndicator);
            _dropIndicator = null;
            _viewModel.Status = _transferCategory is not null
                ? $"松开左键移到“{_viewModel.TransferCategories.First(c => c.Id == _transferCategory).Name}”；右键或 Esc 取消。"
                : tile.IsCategory ? "松开后隐藏这个分类及其应用，可从“已移除”恢复。" : "松开后从启动器移除这个图标；原文件和程序仍保留。";
            return;
        }
        var move = _viewModel.PreviewMove(tile, center);
        _viewModel.Status = move is null ? _viewModel.MoveRejectionReason(tile, center) : "松开左键放置；右键或 Esc 取消。";
        RestoreSwapPreview();
        if (!tile.IsCategory && move is not null)
        {
            var occupied = _viewModel.Tiles.FirstOrDefault(t => !t.IsCategory && t.Id != tile.Id &&
                t.Placement.Center.DistanceTo(move.Center) < 0.01);
            if (occupied is not null && _buttons.TryGetValue(occupied.Id, out var other))
            {
                _swapPreview = (other, occupied);
                Canvas.SetLeft(other, tile.Placement.Center.X - occupied.Placement.Radius);
                Canvas.SetTop(other, tile.Placement.Center.Y - occupied.Placement.Radius);
                other.Opacity = 0.45;
            }
        }
        var previewCenter = move?.Center ?? center;
        if (_dropIndicator is null)
        {
            var radius = tile.Placement.Radius;
            _dropIndicator = new System.Windows.Shapes.Polygon
            {
                IsHitTestVisible = false, StrokeThickness = 3,
                Points = new PointCollection(Enumerable.Range(0, 6).Select(i => new Point(
                    radius + (radius - 2) * Math.Cos(-Math.PI / 2 + i * Math.PI / 3),
                    radius + (radius - 2) * Math.Sin(-Math.PI / 2 + i * Math.PI / 3))))
            };
            Panel.SetZIndex(_dropIndicator, 11);
            SceneCanvas.Children.Add(_dropIndicator);
        }
        _dropIndicator.Stroke = move is null ? Brushes.Salmon : Brushes.Aquamarine;
        Canvas.SetLeft(_dropIndicator, previewCenter.X - tile.Placement.Radius);
        Canvas.SetTop(_dropIndicator, previewCenter.Y - tile.Placement.Radius);
    }

    internal async Task FinishTileDragAsync()
    {
        var drag = _drag;
        var tile = _dragTile;
        var remove = _overRemoveTarget;
        var transfer = _transferCategory;
        CancelDrag();
        if (drag is { HasMoved: true } && tile is not null)
        {
            if (transfer is not null) await _viewModel.MoveToCategoryAsync(tile, transfer);
            else if (remove) await _viewModel.RemoveTileAsync(tile);
            else await _viewModel.MoveTileAsync(tile, drag.Center);
        }
    }

    internal void CancelDrag()
    {
        CancelTilePress();
        RestoreSwapPreview();
        _dragScrollTimer?.Stop();
        _dragScrollTimer = null;
        _drag = null;
        QuickUndoButton.SetCurrentValue(IsEnabledProperty, !_busy && _viewModel.CanUndoLayout);
        _overRemoveTarget = false;
        _transferCategory = null;
        TransferPanel.Visibility = Visibility.Collapsed;
        RemoveTarget.Background = new SolidColorBrush(Color.FromRgb(56, 35, 44));
        RemoveTargetText.Text = "拖到这里移除图标";
        if (_dragButton is not null && _dragTile is not null)
        {
            Canvas.SetLeft(_dragButton, _dragTile.Placement.Center.X - _dragTile.Placement.Radius);
            Canvas.SetTop(_dragButton, _dragTile.Placement.Center.Y - _dragTile.Placement.Radius);
            _dragButton.Opacity = 1;
            Panel.SetZIndex(_dragButton, 0);
            if (_dragButton.IsMouseCaptured) _dragButton.ReleaseMouseCapture();
        }
        _dragButton = null;
        _dragTile = null;
        if (_dropIndicator is not null) SceneCanvas.Children.Remove(_dropIndicator);
        _dropIndicator = null;
        SceneCanvas.Height = _viewModel.Extent.Height;
    }

    private void RestoreSwapPreview()
    {
        if (_swapPreview is not { } previous) return;
        Canvas.SetLeft(previous.Button, previous.Tile.Placement.Center.X - previous.Tile.Placement.Radius);
        Canvas.SetTop(previous.Button, previous.Tile.Placement.Center.Y - previous.Tile.Placement.Radius);
        previous.Button.Opacity = 1;
        _swapPreview = null;
    }

    private void BuildTransferTargets()
    {
        _transferTargets.Clear(); TransferTargets.Children.Clear();
        foreach (var category in _viewModel.TransferCategories)
        {
            var target = new Border
            {
                Tag = category.Id, Width = 130, Height = _compactChrome ? 28 : 40, Margin = new Thickness(4, 0, 4, 0),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(category.Accent)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = _compactChrome ? new Thickness(4) : new Thickness(10, 4, 10, 4),
                Child = new TextBlock { Text = category.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            TransferTargets.Children.Add(target); _transferTargets.Add(category.Id, target);
        }
        if (_transferTargets.Count == 0) TransferTargets.Children.Add(new TextBlock { Text = "没有其他可移入的分类，可先恢复一个已移除分类。", FontSize = 12 });
        TransferScroller.ScrollToLeftEnd();
    }

    private void SceneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewModel.SetViewport(new Viewport(e.NewSize.Width, e.NewSize.Height));
        UpdateRecentSceneClip();
    }

    private void SurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the physical center while making room for full-size recent tiles on small displays.
        UpdateCompactChrome(e.NewSize.Width <= 800);
        if (SettingsPanel is not null) SettingsPanel.MaxHeight = Math.Max(160, e.NewSize.Height - 48);
        if (WidgetLibraryPanel is not null) WidgetLibraryPanel.MaxHeight = Math.Max(160, e.NewSize.Height - 48);
        if (NetworkLaunchPanel is not null) NetworkLaunchPanel.MaxHeight = Math.Max(160, e.NewSize.Height - 48);
        if (ApplicationSettingsPanel is not null) ApplicationSettingsPanel.MaxHeight = Math.Max(160, e.NewSize.Height - 24);
        if (ApplicationDetailSettingsPanel is not null) ApplicationDetailSettingsPanel.MaxHeight = Math.Max(160, e.NewSize.Height - 48);
        if (_viewModel.IsApplicationContextMenuOpen) PositionApplicationContextMenu();
    }

    private void UpdateCompactChrome(bool compact)
    {
        _compactChrome = compact;
        BrandText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        RootSurface.RowDefinitions[0].Height = RootSurface.RowDefinitions[2].Height = new GridLength(compact ? 48 : 84);
        HeaderPanel.Margin = new Thickness(32, compact ? 4 : 20, 32, compact ? 4 : 20);
        NormalFooter.Margin = compact ? new Thickness(32, 4, 32, 4) : new Thickness(32, 9, 32, 12);
        FooterSubheadingText.Visibility = FooterModeText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        KeyboardSelectionText.FontSize = compact ? 14 : 16;
        FooterStatusText.Height = compact ? 16 : double.NaN;
        FooterStatusText.Margin = new Thickness(0, compact ? 2 : 3, 0, 0);
        FooterHotkeyStatusText.Height = compact ? 16 : double.NaN;
        FooterHotkeyStatusText.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        EditingFooter.Margin = compact ? new Thickness(32, 0, 32, 0) : new Thickness(32, 8, 32, 8);
        EditingFooter.RowDefinitions[0].Height = new GridLength(compact ? 32 : 44);
        EditingFooter.RowDefinitions[1].Height = compact ? new GridLength(16) : new GridLength(1, GridUnitType.Star);
        RemoveTarget.Height = compact ? 28 : 40;
        EditingStatusText.Height = compact ? 16 : double.NaN;
        TransferPanel.Margin = compact ? new Thickness(24, 0, 24, 0) : new Thickness(24, 8, 24, 8);
        TransferPanel.Padding = compact ? new Thickness(8, 0, 8, 0) : new Thickness(12, 5, 12, 5);
        TransferCaptionText.Height = compact ? 16 : double.NaN;
        TransferCaptionText.Margin = compact ? new Thickness(4, 0, 0, 0) : new Thickness(4, 0, 0, 4);
        foreach (var target in _transferTargets.Values)
        {
            target.Height = compact ? 28 : 40;
            target.Padding = compact ? new Thickness(4) : new Thickness(10, 4, 10, 4);
        }
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HasTilePress)
        {
            CancelTilePress();
            if (e.Key is Key.Escape or Key.Back) { e.Handled = true; return; }
            if (ShortcutConfiguration.RecentApplicationIndex(VirtualKey(e), Modifiers(Keyboard.Modifiers)) is not null)
            { e.Handled = true; return; }
        }
        if (IsHeldSceneActivationKey(e)) { e.Handled = true; return; }
        if (_nativeDialogOpen) return;
        if (_viewModel.IsRecordingShortcut) return;
        if (_viewModel.IsWidgetLibraryOpen)
        {
            if (e.Key == Key.Escape)
            {
                if (WidgetLibraryContent.Content is not Widgets.WidgetLibraryControl library || !library.CloseShortcutEditor())
                    _viewModel.CloseWidgetLibrary();
                e.Handled = true;
            }
            return;
        }
        if (_viewModel.IsActivationPanelOpen)
        {
            if (e.Key is Key.Escape or Key.Back) { _viewModel.CancelPendingLaunch(); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && !IsButtonKeySource(e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
                if (!e.IsRepeat && _viewModel.CanChooseWindow) { BeginSceneActivationHold(e); await _viewModel.ChooseWindowAsync(); }
            }
            return;
        }
        if (_viewModel.IsApplicationSettingsOpen)
        {
            if (e.Key == Key.Escape) { _viewModel.CloseApplicationSettings(); e.Handled = true; }
            else if (e.Key == Key.Enter && ReferenceEquals(e.OriginalSource, OpenApplicationFromMenuButton))
            {
                e.Handled = true;
                if (!e.IsRepeat && _viewModel.CanOpenApplicationFromMenu)
                { BeginSceneActivationHold(e); await OpenApplicationFromMenuAsync(); }
            }
            else if (e.Key == Key.Enter && ReferenceEquals(e.OriginalSource, RunApplicationAsAdministratorButton))
            {
                e.Handled = true;
                if (!e.IsRepeat && _viewModel.CanRunApplicationAsAdministrator)
                { BeginSceneActivationHold(e); await RunApplicationAsAdministratorAsync(); }
            }
            else if (_viewModel.IsApplicationContextMenuOpen) HandleApplicationContextMenuKeyDown(e);
            return;
        }
        if (_viewModel.IsLaunchPromptOpen)
        {
            if (e.Key is Key.Escape or Key.Back) { _viewModel.CancelPendingLaunch(); e.Handled = true; }
            return;
        }
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseSettingsPanel(); e.Handled = true; }
            // Backspace and IME confirmation belong to the name editor, not launcher navigation.
            return;
        }
        var sceneKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (ShortcutConfiguration.RecentApplicationIndex(VirtualKey(e), Modifiers(Keyboard.Modifiers)) is not null &&
            IsTextEditingSource(e.OriginalSource as DependencyObject)) return;
        if (ShortcutConfiguration.RecentApplicationIndex(VirtualKey(e), Modifiers(Keyboard.Modifiers)) is not null &&
            MatchSceneShortcut(e) is null && !IsTextEditingSource(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
            await TryActivateRecentByKeyAsync(sceneKey, Keyboard.Modifiers, e.IsRepeat, e.OriginalSource as DependencyObject);
            return;
        }
        var command = MatchSceneShortcut(e);
        if (_drag is not null && (e.Key == Key.Escape || command is SceneShortcutCommand.Back or SceneShortcutCommand.Hide))
        { CancelDrag(); e.Handled = true; return; }
        if (_drag is not null && command is SceneShortcutCommand.PageDown or SceneShortcutCommand.PageUp)
        {
            if (command == SceneShortcutCommand.PageDown) SceneScroller.PageDown(); else SceneScroller.PageUp();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape || command == SceneShortcutCommand.Hide) { _viewModel.Hide(); e.Handled = true; }
        else if (command == SceneShortcutCommand.Back && _viewModel.Session.Stage is LauncherStage.Category or LauncherStage.Search)
        { _viewModel.Back(); e.Handled = true; }
        else if (!_busy && _drag is null && command is SceneShortcutCommand.Left or SceneShortcutCommand.Right or SceneShortcutCommand.Up or SceneShortcutCommand.Down)
        {
            var direction = command switch { SceneShortcutCommand.Left => TileDirection.Left, SceneShortcutCommand.Right => TileDirection.Right, SceneShortcutCommand.Up => TileDirection.Up, _ => TileDirection.Down };
            if (_viewModel.MoveKeyboardSelection(direction)) { OwnKeyboardScene(); e.Handled = true; }
        }
        else if (!_busy && _drag is null && command == SceneShortcutCommand.Activate && _viewModel.HasKeyboardSelection && !IsButtonKeySource(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            BeginSceneActivationHold(e);
            OwnKeyboardScene();
            await _viewModel.ActivateKeyboardSelectionAsync();
        }
        else if (IsSearchKey(e.Key, Keyboard.Modifiers))
        {
            if (SearchByKey(e.Key, Keyboard.Modifiers, e.IsRepeat, e.OriginalSource as DependencyObject)) e.Handled = true;
        }
        else if (command == SceneShortcutCommand.PageDown) { SceneScroller.PageDown(); e.Handled = true; }
        else if (command == SceneShortcutCommand.PageUp) { SceneScroller.PageUp(); e.Handled = true; }
    }

    private void HideClicked(object sender, RoutedEventArgs e) => _viewModel.Hide();
    private async void UndoLayoutClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _drag is not null ||
            ReferenceEquals(sender, QuickUndoButton) && !_viewModel.IsSceneInteractive) return;
        CancelHover();
        await _viewModel.UndoLayoutAsync();
        if (!_viewModel.IsSettingsOpen) QueueSceneFocus();
    }
    private async void RedoLayoutClicked(object sender, RoutedEventArgs e) => await _viewModel.RedoLayoutAsync();
    private async void ResetLayoutClicked(object sender, RoutedEventArgs e) => await _viewModel.ResetLayoutAsync();
    private void SettingsClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _viewModel.IsSavingLayout) return;
        _viewModel.OpenSettings();
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsWidgetLibraryOpen))
        {
            RefreshWidgetLibraryState();
            CancelHover(); CancelDrag(); UpdateInputScope();
            if (_viewModel.IsWidgetLibraryOpen)
                WidgetLibraryContent.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else
            {
                if (_viewModel.Session.Stage == LauncherStage.Overview) _hoverGuard.Reset(CategoryAt(Mouse.GetPosition(SceneScroller)));
                QueueSceneFocus();
            }
        }
        UpdateLauncherMotion(e);
        if (e.PropertyName is nameof(MainViewModel.RecentApplications) or nameof(MainViewModel.MediaRailWidth) or nameof(MainViewModel.Settings))
            RefreshRecentApplications();
        if (e.PropertyName == nameof(MainViewModel.RecentTopInset)) UpdateRecentSceneClip();
        if (e.PropertyName == nameof(MainViewModel.RecentShortcutNotice)) UpdateRecentRuntimePresence();
        if (e.PropertyName == nameof(MainViewModel.ApplicationIconPreviewBytes)) RefreshApplicationIconPreview();
        if (e.PropertyName == nameof(MainViewModel.WallpaperBytes)) RefreshWallpaper();
        if (e.PropertyName == nameof(MainViewModel.ActiveSkinId))
        {
            ApplyActiveSkin();
            RefreshRecentApplications();
            if (_viewModel.Session.Stage != LauncherStage.Hidden) SceneChanged(this, EventArgs.Empty);
        }
        if (e.PropertyName == nameof(MainViewModel.RuntimePresence))
        {
            UpdateRecentRuntimePresence();
            foreach (var tile in _viewModel.Tiles.Where(t => !t.IsCategory))
                if (_buttons.TryGetValue(tile.Id, out var button)) button.SetRuntimePresence(_viewModel.RuntimePresence.GetValueOrDefault(tile.Id), _viewModel.RuntimeDescription(tile.Id));
        }
        if (e.PropertyName == nameof(MainViewModel.IsActivationPanelOpen))
        {
            CancelHover(); CancelDrag(); UpdateInputScope();
            if (_viewModel.CanChooseWindow) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_viewModel.CanChooseWindow && !_allowClose && IsVisible) WindowChoicesList.Focus();
            }));
            else if (!_viewModel.IsActivationPanelOpen) QueueSceneFocus();
        }
        if (e.PropertyName == nameof(MainViewModel.KeyboardTileId)) UpdateKeyboardSelectionVisuals();
        if (e.PropertyName is nameof(MainViewModel.IsSettingsOpen) or nameof(MainViewModel.IsLaunchPromptOpen) or nameof(MainViewModel.IsApplicationSettingsOpen)) UpdateInputScope();
        if (e.PropertyName == nameof(MainViewModel.IsApplicationSettingsOpen))
        {
            CancelHover(); CancelDrag();
            if (_viewModel.IsApplicationSettingsOpen)
            {
                PositionApplicationContextMenu();
                FocusApplicationContextMenu();
                _ = _viewModel.RefreshApplicationIconEditorAsync(_icons);
            }
            else
            {
                _applicationContextAnchor = null;
                if (_viewModel.Session.Stage == LauncherStage.Overview) _hoverGuard.Reset(CategoryAt(Mouse.GetPosition(SceneScroller)));
                QueueSceneFocus();
            }
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.IsApplicationDetailSettingsOpen))
        {
            if (_viewModel.IsApplicationDetailSettingsOpen)
            {
                ApplicationDetailScroller?.ScrollToTop();
                FocusApplicationDetailSection();
            }
            else if (_viewModel.IsApplicationContextMenuOpen)
            {
                PositionApplicationContextMenu();
                FocusApplicationContextMenu();
            }
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.ApplicationDetailSection))
        {
            if (_viewModel.IsApplicationDetailSettingsOpen) ApplicationDetailScroller?.ScrollToTop();
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.IsLaunchPromptOpen))
        {
            CancelHover(); CancelDrag();
            if (_viewModel.IsLaunchPromptOpen) LaunchCancelButton.Focus();
            else QueueSceneFocus();
            return;
        }
        if (e.PropertyName != nameof(MainViewModel.IsSettingsOpen)) return;
        CancelHover(); CancelDrag();
        if (_viewModel.IsSettingsOpen)
        {
            _viewModel.Status = "";
            CategoryList.SelectedValue = _viewModel.Session.ActiveCategoryId;
            if (CategoryList.SelectedIndex < 0 && CategoryList.Items.Count > 0) CategoryList.SelectedIndex = 0;
            SelectedSettingsTab().Focus();
        }
        else
        {
            if (_viewModel.Session.Stage == LauncherStage.Overview)
            {
                var position = Mouse.GetPosition(SceneScroller);
                _lastPointerPosition = position;
                _hoverGuard.Reset(CategoryAt(position));
            }
            QueueSceneFocus();
        }
    }

    private void OwnKeyboardScene()
    {
        CancelHover();
        _lastPointerPosition = Mouse.GetPosition(SceneScroller);
        if (IsVisible && IsActive) RootSurface.Focus();
    }

    internal bool SearchByKey(Key key, ModifierKeys modifiers, bool isRepeat, DependencyObject? source = null)
    {
        if (_allowClose || _busy || HasTilePress || _drag is not null || _dialogOpen || ScreenLocked?.Invoke() == true ||
            !_viewModel.IsSceneInteractive || _viewModel.IsEditing || _viewModel.IsSavingLayout || _viewModel.IsRecordingShortcut ||
            IsTextEditingSource(source) || !IsSearchKey(key, modifiers) ||
            _viewModel.Session.Stage is not (LauncherStage.Overview or LauncherStage.Search)) return false;
        if (isRepeat) return _viewModel.IsSearchScene;
        var initial = key == Key.Oem1 ? InitialMatcher.SymbolInitial : (char)('A' + key - Key.A);
        var handled = _viewModel.SearchInitial(initial, modifiers.HasFlag(ModifierKeys.Shift));
        if (handled) OwnKeyboardScene();
        return handled;
    }

    internal static bool IsSearchKey(Key key, ModifierKeys modifiers) =>
        (modifiers & ~ModifierKeys.Shift) == 0 && (key is (>= Key.A and <= Key.Z) or Key.Oem1);

    private bool IsButtonKeySource(DependencyObject? source)
    {
        while (source is not null && source != RootSurface)
        {
            if (source is Button) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void UpdateKeyboardSelectionVisuals()
    {
        if (_viewModel.IsKeyboardNavigationActive) { CancelHover(); _lastPointerPosition = Mouse.GetPosition(SceneScroller); }
        foreach (var (id, button) in _buttons) button.IsKeyboardSelected = _viewModel.HasKeyboardSelection && _viewModel.KeyboardTileId == id;
        EnsureKeyboardSelectionVisible();
    }

    private void EnsureKeyboardSelectionVisible()
    {
        if (_allowClose || _dialogOpen || !_viewModel.HasKeyboardSelection || _viewModel.KeyboardTile is not { } tile || SceneScroller.ViewportHeight <= 0) return;
        var top = tile.Placement.Center.Y - tile.Placement.Radius - 6;
        var bottom = tile.Placement.Center.Y + tile.Placement.Radius + 6;
        var offset = SceneScroller.VerticalOffset;
        if (top < offset + _viewModel.RecentTopInset) offset = Math.Max(0, top - _viewModel.RecentTopInset);
        else if (bottom > offset + SceneScroller.ViewportHeight) offset = bottom - SceneScroller.ViewportHeight;
        // Submit even an unchanged offset: replace a queued scroll for a previous, rapidly cycled item.
        SceneScroller.ScrollToVerticalOffset(offset);
    }

    private async void CreateCategoryClicked(object sender, RoutedEventArgs e)
    {
        await RunCatalogAction(async () =>
        {
            var added = await _viewModel.AddCategoryAsync(CategoryNameBox.Text);
            if (added)
            {
                CategoryNameBox.Clear();
                CategoryList.SelectedIndex = CategoryList.Items.Count - 1;
                CategoryList.ScrollIntoView(CategoryList.SelectedItem);
            }
            if (SettingsPanel.Visibility == Visibility.Visible) CategoryNameBox.Focus();
        });
    }

    private void CloseSettingsClicked(object sender, RoutedEventArgs e) => CloseSettingsPanel();
    private void CloseSettingsPanel() => _viewModel.CloseSettings();

    private void SettingsEditClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || !_viewModel.CanEditLayout) return;
        CloseSettingsPanel();
        if (!_viewModel.IsEditing) _viewModel.ToggleEditing();
    }

    private async void SaveNetworkConnectionClicked(object sender, RoutedEventArgs e)
    {
        if (await _viewModel.Network.SaveConnectionAsync(ControllerSecretBox.Password, ClearControllerSecret.IsChecked == true))
        { ControllerSecretBox.Clear(); ClearControllerSecret.IsChecked = false; }
    }

    private async void TestNetworkConnectionClicked(object sender, RoutedEventArgs e)
    {
        var network = _viewModel.Network;
        if (network.Endpoint.Trim().TrimEnd('/') != network.Connection.Endpoint || ControllerSecretBox.Password.Length > 0 || ClearControllerSecret.IsChecked == true)
        { network.Status = "请先保存连接，再测试并读取代理组。"; return; }
        await network.RefreshAsync();
    }

    private async void SaveApplicationRuleClicked(object sender, RoutedEventArgs e) => await _viewModel.Network.SaveRuleAsync();
    private async void SaveInputRuleClicked(object sender, RoutedEventArgs e) => await _viewModel.SaveInputRuleAsync();
    private void CloseApplicationSettingsClicked(object sender, RoutedEventArgs e) => _viewModel.CloseApplicationSettings();
    private async void SaveLaunchOptionsClicked(object sender, RoutedEventArgs e) => await _viewModel.SaveLaunchOptionsAsync();
    private async void RefreshApplicationRuntimeClicked(object sender, RoutedEventArgs e) => await _viewModel.RefreshRuntimeStateAsync();
    private async void ActivateWindowClicked(object sender, RoutedEventArgs e) => await _viewModel.ChooseWindowAsync();
    private async void NewInstanceClicked(object sender, RoutedEventArgs e) => await _viewModel.ChooseWindowAsync(true);
    private void ChooseInputExecutableClicked(object sender, RoutedEventArgs e)
    {
        if (_nativeDialogOpen || _viewModel.IsSavingLayout) return;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            var dialog = new OpenFileDialog { Title = "选择此应用实际运行的程序", Filter = "程序 (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) _viewModel.InputExecutablePath = dialog.FileName;
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private void UpdateInputScope()
    {
        if (_nativeDialogOpen) StopLauncherMotion();
        var scene = IsVisible && !_dialogOpen && _viewModel.Session.Stage != LauncherStage.Hidden;
        ApplyInputMode(scene);
    }

    private void QueueSceneFocus()
    {
        // Wait for visibility/enabled bindings to settle. A later panel or hide must win.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_allowClose || _dialogOpen || _viewModel.Session.Stage == LauncherStage.Hidden) return;
            UpdateInputScope();
            FocusManager.SetFocusedElement(this, RootSurface);
            if (IsVisible && IsActive) RootSurface.Focus();
            EnsureKeyboardSelectionVisible();
        }));
    }

    internal void ApplyInputMode(bool scene)
    {
        _sceneInputMode = scene;
        InputMethod.SetIsInputMethodEnabled(this, !scene);
        InputMethod.SetIsInputMethodEnabled(RootSurface, !scene);
        var focused = IsKeyboardFocusWithin ? Keyboard.FocusedElement : FocusManager.GetFocusedElement(this);
        UpdateSceneInputElement(scene ? focused as DependencyObject : null);
        if (!scene) { _englishScope?.Dispose(); _englishScope = null; _englishScopeActive = false; }
        else if (!_englishScopeActive && _inputMethods is not null)
        {
            _englishScopeActive = true;
            try { _englishScope = _inputMethods.BeginLauncherEnglish(); }
            catch (Exception) { /* Disabling WPF IME still permits direct A–Z scene keys. */ }
        }
    }

    private void UpdateSceneInputElement(DependencyObject? element)
    {
        // IME availability is not inherited by every control: configure the keyboard recipient itself.
        if (element == this || element == RootSurface) element = null;
        if (ReferenceEquals(element, _sceneInputElement)) return;
        if (_sceneInputElement is not null)
            _sceneInputElement.SetCurrentValue(InputMethod.IsInputMethodEnabledProperty, _sceneInputElementImeEnabled);
        _sceneInputElement = element;
        if (element is null) return;
        _sceneInputElementImeEnabled = InputMethod.GetIsInputMethodEnabled(element);
        element.SetCurrentValue(InputMethod.IsInputMethodEnabledProperty, false);
    }
    private async void LaunchRecheckClicked(object sender, RoutedEventArgs e) => await _viewModel.RecheckNetworkAsync();
    private async void LaunchSwitchClicked(object sender, RoutedEventArgs e) => await _viewModel.SwitchNetworkAndLaunchAsync();
    private void LaunchBypassClicked(object sender, RoutedEventArgs e) => _viewModel.BypassNetworkOnce();
    private void LaunchCancelClicked(object sender, RoutedEventArgs e) => _viewModel.CancelPendingLaunch();

    private void BrowseClashClicked(object sender, RoutedEventArgs e)
    {
        _nativeDialogOpen = true;
        try
        {
            var dialog = new OpenFileDialog { Title = "选择 Clash Verge Rev 客户端", Filter = "程序 (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) _viewModel.Network.ClientPath = dialog.FileName;
        }
        finally { _nativeDialogOpen = false; }
    }

    private void OpenClashClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsDemo) { _viewModel.ReportNetworkClientError("演示模式不会打开真实代理客户端。" ); return; }
        if (OpenClashAction is null || _viewModel.IsCheckingNetwork) return;
        _nativeDialogOpen = true;
        try
        {
            OpenClashAction(_viewModel.Network.Connection.ClientPath);
            _viewModel.Network.Status = "在 Clash 中调整后，按启动器快捷键返回并重新检查。";
            Topmost = false; Hide();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        { _viewModel.ReportNetworkClientError(exception.Message); }
        finally { _nativeDialogOpen = false; }
    }

    private void EditOverviewClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || !_viewModel.CanEditLayout) return;
        CloseSettingsPanel(); _viewModel.Back(); _viewModel.ToggleEditing();
    }

    private void EditCategoryClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || !_viewModel.CanEditLayout) return;
        if (CategoryList.SelectedItem is not CategoryEntry category) { _viewModel.Status = "请先选择一个分类。"; return; }
        CloseSettingsPanel(); _viewModel.Back(); _viewModel.Expand(category.Id);
        if (_viewModel.Session.Stage == LauncherStage.Category) _viewModel.ToggleEditing();
    }

    private void EditClicked(object sender, RoutedEventArgs e) => _viewModel.ToggleEditing();
    private async void TransparencyChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_viewModel.IsSettingsOpen && Math.Abs(e.NewValue - _viewModel.TransparencyPercent) > 0.01)
            await _viewModel.SetTransparencyAsync(e.NewValue);
    }

    private async void ResetTransparencyClicked(object sender, RoutedEventArgs e) => await _viewModel.SetTransparencyAsync(20);

    private void HiddenClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _viewModel.IsSavingLayout) return;
        _viewModel.OpenSettings();
        CategoriesTab.IsChecked = true;
        HiddenList.SelectedIndex = HiddenList.Items.Count > 0 ? 0 : -1;
        HiddenList.BringIntoView();
        HiddenList.Focus();
    }

    private async void RestoreClicked(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (HiddenList.SelectedItem is HiddenEntry entry)
        {
            await _viewModel.RestoreEntryAsync(entry);
            HiddenList.SelectedIndex = HiddenList.Items.Count > 0 ? 0 : -1;
        }
        else _viewModel.Status = "请先选择一个已移除的图标。";
    }
    private async void ExportBackupClicked(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanBackupActions || _nativeDialogOpen || _busy) return;
        _nativeDialogOpen = true;
        try
        {
            var dialog = new SaveFileDialog { Title = "导出快捷方式备份", Filter = "星云启动器备份 (*.zip)|*.zip", FileName = "Nebula-Backup-" + DateTime.Now.ToString("yyyyMMdd") + ".zip", AddExtension = true };
            var chosen = dialog.ShowDialog(this) == true; _nativeDialogOpen = false; UpdateInputScope();
            if (chosen) await _viewModel.ExportBackupAsync(dialog.FileName);
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }
    private async void InspectBackupClicked(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanBackupActions || _nativeDialogOpen || _busy) return;
        _nativeDialogOpen = true;
        try
        {
            var dialog = new OpenFileDialog { Title = "读取快捷方式备份", Filter = "星云启动器备份 (*.zip)|*.zip", Multiselect = false };
            var chosen = dialog.ShowDialog(this) == true; _nativeDialogOpen = false; UpdateInputScope();
            if (chosen) await _viewModel.InspectBackupAsync(dialog.FileName);
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }
    private async void ImportBackupClicked(object sender, RoutedEventArgs e) => await _viewModel.ImportBackupAsync();
    private async void ApplyAutoStartClicked(object sender, RoutedEventArgs e) => await _viewModel.ApplyAutoStartAsync();
    private void CancelBackupClicked(object sender, RoutedEventArgs e) => _viewModel.CancelBackupPreview();
    private async void ReplaceTargetClicked(object sender, RoutedEventArgs e)
    {
        if (_nativeDialogOpen || _busy || _viewModel.IsSavingLayout) return;
        _nativeDialogOpen = true;
        try
        {
            var dialog = new OpenFileDialog { Title = "重新定位程序、文件或快捷方式", Filter = "程序或快捷方式|*.exe;*.lnk;*.url|所有文件|*.*" };
            var chosen = dialog.ShowDialog(this) == true; _nativeDialogOpen = false; UpdateInputScope();
            if (chosen) await _viewModel.ReplaceApplicationTargetAsync(dialog.FileName);
        }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }

    private void HideRequested(object? sender, EventArgs e)
    {
        StopLauncherMotion();
        _recentIconLoading?.Cancel();
        CancelHover();
        CancelDrag();
        Topmost = true;
        CloseSettingsPanel();
        _previousStage = LauncherStage.Hidden;
        _hoverGuard.Reset();
        _iconLoading?.Cancel();
        Hide();
        UpdateInputScope();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsDemo) { _viewModel.Status = "当前为独立演示模式；正式模式支持扫描开始菜单。"; return; }
        await RunCatalogAction(RefreshAction);
    }

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsDemo) { _viewModel.Status = "当前为独立演示模式；正式模式可导入真实快捷方式。"; return; }
        if (_busy || _viewModel.IsSavingLayout) return;
        _nativeDialogOpen = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入程序、文件或快捷方式", Multiselect = true,
                Filter = "所有文件|*.*|程序与快捷方式|*.lnk;*.url;*.exe", DereferenceLinks = false
            };
            if (dialog.ShowDialog(this) == true && ImportAction is not null)
                await RunCatalogAction(() => ImportAction(dialog.FileNames));
        }
        finally { _nativeDialogOpen = false; }
    }

    private async Task RunCatalogAction(Func<Task>? action, bool propagateFailure = false)
    {
        if (_busy || action is null || _viewModel.IsSavingLayout) return;
        CancelDrag();
        _busy = true;
        SettingsBody.IsEnabled = false;
        ImportButton.IsEnabled = RefreshButton.IsEnabled = false;
        EditButton.SetCurrentValue(IsEnabledProperty, false);
        SettingsButton.SetCurrentValue(IsEnabledProperty, false);
        QuickUndoButton.SetCurrentValue(IsEnabledProperty, false);
        try { await action(); }
        catch (Exception exception)
        {
            _viewModel.Status = $"操作未完成：{exception.Message}";
            if (propagateFailure) throw;
        }
        finally
        {
            _busy = false;
            SettingsBody.IsEnabled = true;
            ImportButton.IsEnabled = RefreshButton.IsEnabled = true;
            EditButton.SetCurrentValue(IsEnabledProperty, _viewModel.CanEditLayout);
            SettingsButton.SetCurrentValue(IsEnabledProperty, _viewModel.CanEditLayout);
            QuickUndoButton.SetCurrentValue(IsEnabledProperty, _viewModel.CanUndoLayout);
            RestoreCategorySelection();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; _viewModel.Hide(); return; }
        DisposeLauncherMotion();
        CancelHover();
        CancelDrag();
        _iconLoading?.Cancel();
        _iconLoading?.Dispose();
        _iconLoading = null;
        DisposeRecentApplications();
        _viewModel.SceneChanged -= SceneChanged;
        _viewModel.HideRequested -= HideRequested;
        _viewModel.PropertyChanged -= ViewModelPropertyChanged;
        _viewModel.CloseSettings();
        _viewModel.CloseWidgetLibrary();
        DisposeWidgetLibrary();
        _viewModel.CancelPendingLaunch();
        ApplyInputMode(false);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
}
