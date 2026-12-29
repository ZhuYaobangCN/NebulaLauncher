using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Plugins;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Widgets;
using Forms = System.Windows.Forms;
using ShapePath = System.Windows.Shapes.Path;

namespace NebulaLauncher.App.Plugins;

/// <summary>
/// Desktop or floating widget window hosting a single external Lua plugin.
/// Reuses Nebula Launcher's tested desktop projection, topmost Ctrl+Alt pass-through,
/// proportional resize grip, and inline declarative settings drawer.
/// </summary>
internal sealed class ExternalPluginWidgetWindow : Window, IWidgetDesktopSurface
{
    private readonly ExternalPluginController _controller;
    private readonly IExternalPluginRuntime _runtime;
    private readonly ISecretProtector? _secrets;
    private readonly string _pluginId;
    private readonly IWidgetDesktopPlatform? _desktopPlatform;
    private readonly IWidgetWindowPresentation _windowPresentation;
    private readonly bool _enableTimer;
    private readonly WidgetFrame _frame;
    private readonly ExternalPluginWidgetFace _face;
    private readonly Grid _display = new();
    private readonly Viewbox _displayScale;
    private readonly Grid _settings = new() { Margin = new(22, 20, 22, 20), Visibility = Visibility.Collapsed };
    private readonly ContentControl _parameterHost = new();
    private readonly Button _save;
    private readonly Button _cancel;
    private readonly Thumb _resizeGrip;
    private readonly Brush _surfaceBrush = Brush("#A4101A22");
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _presentationTimer;
    private WidgetDesktopProjection? _desktopProjection;
    private HwndSource? _presentationSource;
    private WidgetWindowPresentation _normalPresentation;
    private WidgetWindowPresentation? _appliedPresentation;
    private ExternalPluginParameterControl? _parameters;
    private PluginCardDisplay _displayState;
    private CancellationTokenSource? _fetchCts;
    private DateTimeOffset? _lastFetchUtc;
    private long _lastScriptReloadVersion = -1;
    private bool _fetching;
    private bool _desktopVisible;
    private bool _settingsOpen;
    private bool _disposed;
    private bool _allowClose;
    private bool _moving;
    private bool _resizing;
    private bool _resizeSaving;
    private bool _moveSaving;
    private bool _dragModifierActive;
    private bool _positionInitialized;
    private double _previewScale = 1;
    private ScreenDragGesture? _bodyDrag;
    private ProportionalResizeGesture? _resizeGesture;
    private Point _moveStart;
    private Point? _settingsReturnPosition;
    private nint _returnForeground;
    private long _settingsGeneration;
    private string? _localError;

    public ExternalPluginWidgetWindow(
        ExternalPluginController controller,
        IExternalPluginRuntime runtime,
        string pluginId,
        ISecretProtector? secrets = null,
        IWidgetDesktopPlatform? desktopPlatform = null,
        IWidgetWindowPresentation? windowPresentation = null,
        bool enableTimer = true)
    {
        _controller = controller;
        _runtime = runtime;
        _secrets = secrets;
        _pluginId = pluginId;
        _desktopPlatform = desktopPlatform;
        _windowPresentation = windowPresentation ?? new WindowsWidgetWindowPresentation();
        _enableTimer = enableTimer;

        var plugin = Plugin ?? throw new InvalidOperationException($"找不到外部插件：{pluginId}");
        var state = CurrentState;
        _normalPresentation = plugin.Manifest.Placement == ExternalPluginPlacement.Floating
            ? new(WidgetWindowLayer.Topmost, ClickThrough: true, AllowActivation: false)
            : new(WidgetWindowLayer.Desktop, ClickThrough: false, AllowActivation: false);

        Title = plugin.Manifest.Name;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = _normalPresentation.Layer == WidgetWindowLayer.Topmost;

        _face = new ExternalPluginWidgetFace(plugin.Manifest);
        _display.Width = _face.Width;
        _display.Height = _face.Height;
        _display.Children.Add(_face);
        _displayState = PluginCardDisplay.Loading(
            string.IsNullOrWhiteSpace(state?.Title) ? plugin.Manifest.Name : state.Title,
            ExternalPluginController.ResolveRefreshIntervalSeconds(plugin.Manifest, state));

        AttachAction(_face.RefreshButton, () => { TriggerFetch(force: true); return Task.CompletedTask; });
        AttachAction(_face.SettingsButton, () => { SetSettingsOpen(true); return Task.CompletedTask; });
        AttachAction(_face.CloseButton, async () => { await _controller.SetEnabledAsync(_pluginId, false); });

        _resizeGrip = new Thumb
        {
            Width = 20, Height = 20,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Margin = new(0, 0, 6, 5),
            Background = Brushes.Transparent,
            Focusable = false
        };
        var gripTemplate = new ControlTemplate(typeof(Thumb));
        var gripSurface = new FrameworkElementFactory(typeof(Border));
        gripSurface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var gripPath = new FrameworkElementFactory(typeof(ShapePath));
        gripPath.SetValue(ShapePath.DataProperty, Geometry.Parse("M 5,17 L 17,5 M 11,17 L 17,11"));
        gripPath.SetValue(ShapePath.StrokeProperty, Brush("#6B91A4"));
        gripPath.SetValue(ShapePath.StrokeThicknessProperty, 1d);
        gripSurface.AppendChild(gripPath);
        gripTemplate.VisualTree = gripSurface;
        _resizeGrip.Template = gripTemplate;
        AutomationProperties.SetName(_resizeGrip, "调整插件大小");
        AutomationProperties.SetAutomationId(_resizeGrip, "ExternalPluginResizeGrip");
        _resizeGrip.DragStarted += ResizeStarted;
        _resizeGrip.DragDelta += (_, _) => UpdateResizeFromPointer();
        _resizeGrip.DragCompleted += ResizeCompleted;

        _displayScale = new Viewbox { Child = _display, Stretch = Stretch.Uniform };
        _settings.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        _settings.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _settings.Children.Add(new ScrollViewer
        {
            Content = _parameterHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        _cancel = PlainButton("取消", () => SetSettingsOpen(false));
        _save = PlainButton("保存", async () => { await SaveSettingsAsync(); }, primary: true);
        AutomationProperties.SetAutomationId(_cancel, "ExternalPluginCancel");
        AutomationProperties.SetAutomationId(_save, "ExternalPluginSave");
        actions.Children.Add(_cancel);
        actions.Children.Add(_save);
        Grid.SetRow(actions, 1);
        _settings.Children.Add(actions);

        var root = new Grid();
        root.Children.Add(_displayScale);
        root.Children.Add(_settings);
        root.Children.Add(_resizeGrip);
        _frame = new WidgetFrame { Child = root, Background = _surfaceBrush };
        _frame.PreviewMouseLeftButtonDown += BodyPressed;
        _frame.PreviewMouseMove += BodyMoved;
        _frame.PreviewMouseLeftButtonUp += BodyReleased;
        _frame.LostMouseCapture += (_, _) => { if (_bodyDrag is not null) CancelBodyDrag(); QueuePresentation(); };
        Content = _frame;

        _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += TimerTick;
        _presentationTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(32) };
        _presentationTimer.Tick += PresentationTick;
        _controller.Changed += ControllerChanged;

        SourceInitialized += (_, _) =>
        {
            _presentationSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _presentationSource?.AddHook(PresentationHook);
            ApplyPresentation();
            RestorePosition();
        };
        SizeChanged += (_, _) => ClampCurrentPosition();
        DpiChanged += (_, _) => { CancelBodyDrag(); CancelResize(); Dispatcher.BeginInvoke(new Action(ClampCurrentPosition), DispatcherPriority.Loaded); };
        ContentRendered += (_, _) => ClampCurrentPosition();
        IsVisibleChanged += (_, _) => { if (!UsesDesktopProjection) SurfaceVisibilityChanged(); };
        PreviewKeyDown += HandleKeyDown;
        _frame.PreviewKeyDown += HandleKeyDown;
        Closing += HandleClosing;
        Closed += (_, _) => Dispose();
        Refresh();
    }

    public event Action<string>? PresentationFailed;

    private InstalledExternalPlugin? Plugin => _controller.FindInstalled(_pluginId);
    private ExternalPluginInstanceState? CurrentState => _controller.FindState(_pluginId);
    private bool UsesDesktopProjection => _desktopPlatform is not null && _normalPresentation.Layer == WidgetWindowLayer.Desktop;
    public new bool IsVisible => UsesDesktopProjection ? _desktopVisible : base.IsVisible;
    public bool IsClosed => _disposed || (UsesDesktopProjection ? _desktopProjection?.IsClosed == true : _presentationSource?.IsDisposed == true);
    private nint CurrentSurfaceHandle => UsesDesktopProjection && !_settingsOpen
        ? _desktopProjection?.Handle ?? 0 : new WindowInteropHelper(this).Handle;
    private bool OwnsMouseCapture => Mouse.Captured is DependencyObject captured && IsFrameDescendant(captured);
    private WidgetWindowPresentation CurrentPresentation => _settingsOpen
        ? new(WidgetWindowLayer.Topmost, ClickThrough: false, AllowActivation: true)
        : _normalPresentation with
        {
            ClickThrough = _normalPresentation.ClickThrough &&
                !(_dragModifierActive || _bodyDrag is not null || _moving || _resizing || OwnsMouseCapture)
        };

    public void RetryDesktopInput()
    {
        if (!_disposed && IsVisible && !_settingsOpen) _desktopProjection?.RetryPendingInput();
    }

    public new void Show()
    {
        if (!UsesDesktopProjection) { base.Show(); return; }
        if (_disposed || _desktopVisible) return;
        try
        {
            EnsureDesktopProjection();
            if (_settingsOpen) PrepareDesktopSettings(true);
            RestorePosition();
            _desktopVisible = true;
            if (_settingsOpen) CompleteDesktopSettings(true);
            else _desktopProjection!.SetVisible(true);
            SurfaceVisibilityChanged();
        }
        catch
        {
            _desktopVisible = false;
            try
            {
                _desktopProjection?.SetVisible(false);
                if (base.IsVisible) base.Hide();
                SurfaceVisibilityChanged();
            }
            catch { }
            throw;
        }
    }

    public new void Hide()
    {
        if (!UsesDesktopProjection) { base.Hide(); return; }
        if (!_desktopVisible) return;
        _desktopVisible = false;
        if (_settingsOpen) SetSettingsOpen(false);
        _desktopProjection?.SetVisible(false);
        if (base.IsVisible) base.Hide();
        SurfaceVisibilityChanged();
    }

    public void Refresh()
    {
        if (_disposed || Plugin is not { } plugin) return;
        var state = CurrentState ?? ExternalPluginController.CreateDefaultState(plugin, isVisible: false, approved: false);
        var effectiveTitle = string.IsNullOrWhiteSpace(state.Title) ? plugin.Manifest.Name : state.Title;
        var rendered = _displayState with { Title = string.IsNullOrWhiteSpace(_displayState.Title) ? effectiveTitle : _displayState.Title };
        _face.Render(rendered, _controller.IsSaving || _fetching, _controller.Error ?? _localError);
        _save.IsEnabled = !_controller.IsSaving;
        _resizeGrip.IsEnabled = !_controller.IsSaving;
        if (_parameters is not null) _parameters.IsEnabled = !_controller.IsSaving;
        if (!_resizing && !_resizeSaving) ApplyScale(state.Scale);

        if (_controller.ScriptReloadVersion != _lastScriptReloadVersion && IsVisible && !_settingsOpen && _enableTimer)
        {
            _lastScriptReloadVersion = _controller.ScriptReloadVersion;
            TriggerFetch(force: true);
        }
    }

    public void RecheckPosition()
    {
        if (!_disposed && !_moving && !_resizing && IsVisible)
        {
            _desktopProjection?.RefreshDesktop();
            _appliedPresentation = null;
            ApplyPresentation();
            RestorePosition();
        }
    }

    private void SurfaceVisibilityChanged()
    {
        if (IsVisible && _enableTimer)
        {
            _timer.Start();
            _presentationTimer.Start();
            UpdateDragModifier();
            ApplyPresentation();
            if (!_settingsOpen) TriggerFetch(force: _lastFetchUtc is null);
        }
        else
        {
            _timer.Stop();
            _presentationTimer.Stop();
            _dragModifierActive = false;
            _appliedPresentation = null;
            CancelPendingFetch();
            CancelBodyDrag();
            SetSettingsOpen(false);
            CancelResize();
        }
        Refresh();
    }

    private void TimerTick(object? sender, EventArgs e)
    {
        if (_disposed || !IsVisible || _settingsOpen || _fetching || Plugin is not { } plugin) return;
        var intervalSeconds = ExternalPluginController.ResolveRefreshIntervalSeconds(plugin.Manifest, CurrentState);
        if (_lastFetchUtc is null || (DateTimeOffset.UtcNow - _lastFetchUtc.Value).TotalSeconds >= intervalSeconds)
            TriggerFetch(force: false);
    }

    private void TriggerFetch(bool force)
    {
        if (_disposed || Plugin is not { } plugin) return;
        if (_fetching && !force) return;
        CancelPendingFetch();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        _fetching = true;
        _lastScriptReloadVersion = _controller.ScriptReloadVersion;
        var state = CurrentState ?? ExternalPluginController.CreateDefaultState(plugin, isVisible: true, approved: false);
        _ = RunFetchAsync(plugin, state, cts);
    }

    private async Task RunFetchAsync(InstalledExternalPlugin plugin, ExternalPluginInstanceState state, CancellationTokenSource cts)
    {
        try
        {
            var result = await _runtime.ExecuteAsync(plugin, state, cts.Token);
            if (_disposed || cts.IsCancellationRequested) return;
            _displayState = result;
            _lastFetchUtc = DateTimeOffset.UtcNow;
            _localError = null;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception exception)
        {
            if (_disposed || cts.IsCancellationRequested) return;
            _localError = "插件刷新失败：" + exception.Message;
            _lastFetchUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            if (ReferenceEquals(_fetchCts, cts))
            {
                _fetching = false;
                _fetchCts = null;
            }
            cts.Dispose();
            if (!_disposed) _ = Dispatcher.BeginInvoke(new Action(Refresh));
        }
    }

    private void CancelPendingFetch()
    {
        var cts = _fetchCts;
        _fetchCts = null;
        _fetching = false;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }
    }

    internal void SetSettingsOpen(bool open)
    {
        if (_disposed || _settingsOpen == open || (open && Plugin is null)) return;
        CancelBodyDrag();
        CancelResize();
        if (open && IsVisible) _returnForeground = _windowPresentation.CaptureForegroundWindow();
        var handle = CurrentSurfaceHandle;
        if (open) _settingsReturnPosition = handle != 0 && GetWindowRect(handle, out var current) ? new Point(current.Left, current.Top) : null;
        _settingsOpen = open;
        _settingsGeneration++;
        _dragModifierActive = false;
        if (!open) RestoreSettingsFocus();
        PrepareDesktopSettings(open);
        if (!UsesDesktopProjection) ApplyPresentation();
        if (_settingsOpen != open || _disposed) return;

        _frame.Background = open ? Brush("#EF101A22") : _surfaceBrush;
        _displayScale.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        _settings.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _resizeGrip.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open && Plugin is { } plugin)
        {
            var state = CurrentState ?? ExternalPluginController.CreateDefaultState(plugin, isVisible: true, approved: false);
            _parameters = new ExternalPluginParameterControl(plugin.Manifest, state, _secrets, () =>
            {
                _controller.ReloadFromDisk();
                SetSettingsOpen(false);
                TriggerFetch(force: true);
            });
            _parameterHost.Content = _parameters;
            _parameters.ShowError(_controller.Error);
        }
        else
        {
            _parameterHost.Content = null;
            _parameters = null;
        }
        ApplyScale(CurrentState?.Scale ?? 1);
        CompleteDesktopSettings(open);
        handle = CurrentSurfaceHandle;
        if (!open && _settingsReturnPosition is { } original)
        {
            if (handle != 0) MoveWindowScreen(handle, (int)original.X, (int)original.Y);
            _settingsReturnPosition = null;
        }
        else if (!open && UsesDesktopProjection) RestorePosition();
        if (open && IsVisible) { Activate(); _parameterHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); }
        if (!open) { UpdateDragModifier(); ApplyPresentation(); }
        ClampCurrentPosition();
    }

    private async Task<bool> SaveSettingsAsync()
    {
        if (_disposed || !_settingsOpen || _controller.IsSaving || _parameters is null || Plugin is not { } plugin) return false;
        var current = CurrentState ?? ExternalPluginController.CreateDefaultState(plugin, isVisible: true, approved: true);
        if (!_parameters.TryGetDraft(current, out var draft)) return false;
        var generation = _settingsGeneration;
        var success = await _controller.UpdateStateAsync(_pluginId, _ => draft);
        if (_disposed || !_settingsOpen || generation != _settingsGeneration) return success;
        if (success)
        {
            SetSettingsOpen(false);
            TriggerFetch(force: true);
        }
        else _parameters.ShowError(_controller.Error ?? "设置未能保存。");
        Refresh();
        return success;
    }

    private void ApplyScale(double scale)
    {
        _previewScale = double.IsFinite(scale)
            ? Math.Clamp(scale, ExternalPluginInstanceState.MinimumScale, ExternalPluginInstanceState.MaximumScale)
            : 1;
        Width = _settingsOpen ? Math.Max(360, _display.Width * _previewScale) : _display.Width * _previewScale;
        Height = _settingsOpen ? 420 : _display.Height * _previewScale;
        if (UsesDesktopProjection && !_settingsOpen) _desktopProjection?.Resize(new(Width, Height));
    }

    private void EnsureDesktopProjection()
    {
        if (_desktopProjection is not null) return;
        if (ReferenceEquals(Content, _frame)) Content = null;
        try
        {
            _desktopProjection = new(_desktopPlatform!, _frame, new(Width, Height), PresentationHook);
            _desktopProjection.Failed += message => { if (!_disposed) { _localError = message; Refresh(); PresentationFailed?.Invoke(message); } };
        }
        catch { if (_frame.Parent is null) Content = _frame; throw; }
    }

    private void PrepareDesktopSettings(bool open)
    {
        if (!UsesDesktopProjection || _desktopProjection is null) return;
        _desktopProjection.SetVisible(false);
        if (open) { _desktopProjection.ReleaseFrame(); Content = _frame; }
        else { if (base.IsVisible) base.Hide(); if (ReferenceEquals(Content, _frame)) Content = null; _desktopProjection.MountFrame(); }
        _appliedPresentation = null;
    }

    private void CompleteDesktopSettings(bool open)
    {
        if (!UsesDesktopProjection || !IsVisible) return;
        if (open)
        {
            var handle = new WindowInteropHelper(this).EnsureHandle();
            ApplyPresentation();
            if (_settingsReturnPosition is { } origin) MoveWindowScreen(handle, (int)origin.X, (int)origin.Y);
            base.Show();
        }
        else
        {
            _desktopProjection?.Resize(new(Width, Height));
            _desktopProjection?.SetVisible(true);
        }
    }

    private void ApplyPresentation()
    {
        if (_disposed) return;
        var presentation = CurrentPresentation;
        var topmost = presentation.Layer == WidgetWindowLayer.Topmost;
        if (Topmost != topmost) Topmost = topmost;
        if (UsesDesktopProjection && !_settingsOpen)
        {
            _desktopProjection?.Resize(new(Width, Height));
            _appliedPresentation = presentation;
            return;
        }
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || _appliedPresentation == presentation) return;
        try
        {
            _windowPresentation.Apply(handle, presentation);
            _appliedPresentation = presentation;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            _localError = "插件层级未能应用：" + exception.Message;
            _presentationTimer.Stop();
            if (IsVisible) Hide();
            PresentationFailed?.Invoke(_localError);
        }
    }

    private nint PresentationHook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (UsesDesktopProjection && window == _desktopProjection?.Handle && message is 0x02E0 or 0x02E3)
            Dispatcher.BeginInvoke(new Action(() => { if (!_disposed) { CancelBodyDrag(); CancelResize(); ApplyScale(CurrentState?.Scale ?? 1); ClampCurrentPosition(); } }));
        return _windowPresentation.ProcessMessage(window, message, wParam, lParam, CurrentPresentation, ref handled);
    }

    private void UpdateDragModifier()
    {
        if (_disposed) return;
        var active = _normalPresentation.ClickThrough && !_settingsOpen && !_controller.IsSaving &&
            _windowPresentation.IsDragModifierDown();
        if (_dragModifierActive == active) return;
        _dragModifierActive = active;
        ApplyPresentation();
    }

    private async void PresentationTick(object? sender, EventArgs e)
    {
        UpdateDragModifier();
        if (_bodyDrag is null) return;
        if (!_windowPresentation.IsPrimaryButtonDown()) await CompleteBodyDragAsync();
        else UpdateBodyPosition();
    }

    private void QueuePresentation() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_disposed) return;
        UpdateDragModifier();
        ApplyPresentation();
    }), DispatcherPriority.Input);

    private void BodyPressed(object sender, MouseButtonEventArgs e)
    {
        if (_disposed || !IsVisible || _settingsOpen) return;
        UpdateDragModifier();
        if (CurrentPresentation.ClickThrough) { e.Handled = true; return; }
        if (!CanStartBodyDrag(e.OriginalSource as DependencyObject) || _controller.IsSaving || _moveSaving || _resizing || e.ClickCount != 1) return;
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || ReadGestureStartPointer(e) is not { } pointer || !GetWindowRect(handle, out var rect)) return;
        var dpi = ReadResizeDpi();
        _moveStart = new(rect.Left, rect.Top);
        _bodyDrag = new(pointer.X, pointer.Y, rect.Left, rect.Top,
            SystemParameters.MinimumHorizontalDragDistance * dpi.X, SystemParameters.MinimumVerticalDragDistance * dpi.Y);
        if (!_frame.CaptureMouse()) { _bodyDrag = null; return; }
        e.Handled = true;
    }

    private async void BodyMoved(object sender, MouseEventArgs e)
    {
        if (_bodyDrag is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { await CompleteBodyDragAsync(); return; }
        if (ReadResizePointer() is not { } pointer) { CancelBodyDrag(); return; }
        UpdateBodyPosition(pointer);
        e.Handled = true;
    }

    private async void BodyReleased(object sender, MouseButtonEventArgs e)
    {
        if (_bodyDrag is null) { QueuePresentation(); return; }
        e.Handled = true;
        await CompleteBodyDragAsync();
    }

    private void UpdateBodyPosition(Point? position = null)
    {
        if (_bodyDrag is null) return;
        if ((position ?? ReadResizePointer()) is not { } pointer) { CancelBodyDrag(); return; }
        if (!_bodyDrag.TryMove(pointer.X, pointer.Y, out var x, out var y)) return;
        _moving = true;
        MoveWindowScreen(CurrentSurfaceHandle, (int)x, (int)y);
    }

    private async Task CompleteBodyDragAsync()
    {
        if (_bodyDrag is null) return;
        UpdateBodyPosition();
        if (_bodyDrag is null) return;
        var moved = _moving;
        _bodyDrag = null;
        _moving = false;
        if (_frame.IsMouseCaptured) _frame.ReleaseMouseCapture();
        if (!moved || !IsVisible || _disposed) { ApplyPresentation(); return; }
        ClampCurrentPosition();
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) { ApplyPresentation(); return; }
        _moveSaving = true;
        try
        {
            if (!await _controller.UpdateStateAsync(_pluginId, state => state with { Left = rect.Left, Top = rect.Top }) && !_disposed)
                MoveWindowScreen(handle, (int)_moveStart.X, (int)_moveStart.Y);
        }
        finally { _moveSaving = false; QueuePresentation(); }
    }

    private void CancelBodyDrag()
    {
        var moved = _moving;
        _bodyDrag = null;
        _moving = false;
        if (_frame.IsMouseCaptured) _frame.ReleaseMouseCapture();
        var handle = CurrentSurfaceHandle;
        if (moved && handle != 0 && !_disposed) MoveWindowScreen(handle, (int)_moveStart.X, (int)_moveStart.Y);
        if (!_disposed) ApplyPresentation();
    }

    private void ResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (_disposed || _settingsOpen || _controller.IsSaving || _resizeSaving || ReadGestureStartPointer() is not { } origin)
        {
            _resizeGrip.CancelDrag();
            return;
        }
        var dpi = ReadResizeDpi();
        _resizeGesture = new(_display.Width, _display.Height, _previewScale, origin.X, origin.Y,
            dpi.X, dpi.Y, ExternalPluginInstanceState.MinimumScale, ExternalPluginInstanceState.MaximumScale);
        _resizing = true;
    }

    private void UpdateResizeFromPointer()
    {
        if (!_resizing || _disposed || _resizeGesture is null) return;
        if (ReadResizePointer() is not { } pointer) { CancelResize(); return; }
        ApplyScale(_resizeGesture.ScaleAt(pointer.X, pointer.Y));
    }

    private async void ResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_resizing) return;
        if (!e.Canceled && IsVisible) UpdateResizeFromPointer();
        var scale = _previewScale;
        _resizing = false;
        _resizeGesture = null;
        if (e.Canceled || !IsVisible || _disposed) { if (!_disposed) ApplyScale(CurrentState?.Scale ?? 1); return; }
        _resizeSaving = true;
        try { await _controller.UpdateStateAsync(_pluginId, state => state with { Scale = scale }); }
        finally { _resizeSaving = false; if (!_disposed) { ApplyScale(CurrentState?.Scale ?? 1); ClampCurrentPosition(); QueuePresentation(); } }
    }

    private void CancelResize()
    {
        if (!_resizing) return;
        _resizing = false;
        _resizeGesture = null;
        _resizeGrip.CancelDrag();
        if (!_disposed) ApplyScale(CurrentState?.Scale ?? 1);
    }

    private void RestorePosition()
    {
        var handle = CurrentSurfaceHandle;
        if (handle == 0) return;
        var state = CurrentState;
        if (_positionInitialized && state?.Left is null && state?.Top is null) { ClampCurrentPosition(); return; }
        var x = double.IsFinite(state?.Left ?? double.NaN) ? state!.Left!.Value : double.NaN;
        var y = double.IsFinite(state?.Top ?? double.NaN) ? state!.Top!.Value : double.NaN;
        var screen = double.IsFinite(x) && double.IsFinite(y)
            ? Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Clamp(x, int.MinValue, int.MaxValue), (int)Math.Clamp(y, int.MinValue, int.MaxValue)))
            : Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        var bounds = screen.WorkingArea;
        var dpiScale = GetDpiForWindow(handle) / 96d;
        if (dpiScale <= 0) dpiScale = 1;
        if (!double.IsFinite(x)) x = bounds.Right - Width * dpiScale - 28;
        if (!double.IsFinite(y)) y = bounds.Top + 28;
        var position = DesktopWidgetWindow.ClampPosition(x, y, Width * dpiScale, Height * dpiScale, new(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        MoveWindowScreen(handle, (int)position.X, (int)position.Y);
        _positionInitialized = true;
    }

    private void ClampCurrentPosition()
    {
        if (_disposed || _moving || _resizing || !IsVisible) return;
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) return;
        var bounds = Forms.Screen.FromRectangle(new System.Drawing.Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top)).WorkingArea;
        var dpiScale = GetDpiForWindow(handle) / 96d;
        if (dpiScale <= 0) dpiScale = 1;
        var position = DesktopWidgetWindow.ClampPosition(rect.Left, rect.Top, Width * dpiScale, Height * dpiScale, new(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        MoveWindowScreen(handle, (int)position.X, (int)position.Y);
    }

    private void MoveWindowScreen(nint handle, int x, int y)
    {
        if (handle == 0 || _disposed) return;
        try
        {
            if (UsesDesktopProjection && !_settingsOpen && handle == _desktopProjection?.Handle) _desktopProjection.Move(x, y);
            else _windowPresentation.MoveWindowScreen(handle, x, y);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            _localError = "插件位置未能应用：" + exception.Message;
            if (IsVisible) Hide();
            PresentationFailed?.Invoke(_localError);
        }
    }

    private bool CanStartBodyDrag(DependencyObject? source)
    {
        if (_settingsOpen || CurrentPresentation.ClickThrough) return false;
        while (source is not null && source != _frame)
        {
            if (source is ButtonBase or Thumb or TextBoxBase or PasswordBox or Selector or ScrollBar) return false;
            source = (source is Visual || source is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source) : null) ?? LogicalTreeHelper.GetParent(source);
        }
        return source == _frame;
    }

    private bool IsFrameDescendant(DependencyObject? element)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, _frame)) return true;
            element = (element is Visual || element is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element) : null) ?? LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private static Point? ReadResizePointer() => WindowsPointerController.ReadPosition() is { } p ? new(p.X, p.Y) : null;

    private Point? ReadGestureStartPointer(MouseEventArgs? input = null)
    {
        if (PresentationSource.FromVisual(_frame) is not null)
            return _frame.PointToScreen(input?.GetPosition(_frame) ?? Mouse.GetPosition(_frame));
        return ReadResizePointer();
    }

    private Vector ReadResizeDpi()
    {
        var matrix = PresentationSource.FromVisual(_frame)?.CompositionTarget?.TransformToDevice;
        if (matrix is { } transform) return new(transform.M11, transform.M22);
        var handle = CurrentSurfaceHandle;
        var scale = handle == 0 ? 1 : GetDpiForWindow(handle) / 96d;
        return new(scale > 0 ? scale : 1, scale > 0 ? scale : 1);
    }

    private Button PlainButton(string text, Action action, bool primary = false) =>
        PlainButton(text, () => { action(); return Task.CompletedTask; }, primary);

    private Button PlainButton(string text, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = text, Padding = new(14, 7, 14, 7), Margin = new(5, 0, 0, 0), FontSize = 13, MinHeight = 34 };
        button.Style = primary ? WidgetActionStyles.Primary : WidgetActionStyles.Quiet;
        AttachAction(button, action);
        return button;
    }

    private void AttachAction(Button button, Func<Task> action)
    {
        button.Click += async (_, _) =>
        {
            if (_disposed || !IsVisible || _controller.IsSaving) return;
            _localError = null;
            try { await action(); }
            catch (Exception exception)
            {
                _localError = exception.Message;
                if (_settingsOpen) _parameters?.ShowError(_localError);
            }
            if (!_disposed) Refresh();
        };
    }

    private void HandleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape) return;
        if (_bodyDrag is not null) { CancelBodyDrag(); e.Handled = true; }
        else if (_resizing) { CancelResize(); e.Handled = true; }
        else if (_settingsOpen) { SetSettingsOpen(false); e.Handled = true; }
    }

    private void ControllerChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) Refresh();
        else Dispatcher.BeginInvoke(new Action(Refresh));
    }

    private async void HandleClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_controller.IsSaving) return;
        try { await _controller.SetEnabledAsync(_pluginId, false); }
        catch (Exception exception) { _localError = exception.Message; Refresh(); }
    }

    private void RestoreSettingsFocus()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != 0) _windowPresentation.RestoreForegroundWindow(handle, _returnForeground);
        _returnForeground = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _settingsGeneration++;
        _disposed = true;
        CancelPendingFetch();
        CancelBodyDrag();
        CancelResize();
        _timer.Stop();
        _timer.Tick -= TimerTick;
        _presentationTimer.Stop();
        _presentationTimer.Tick -= PresentationTick;
        _controller.Changed -= ControllerChanged;
        _presentationSource?.RemoveHook(PresentationHook);
        _presentationSource = null;
        RestoreSettingsFocus();
        var handle = CurrentSurfaceHandle;
        if (handle != 0)
        {
            try { _windowPresentation.Release(handle); } catch { }
        }
        try { _desktopProjection?.Dispose(); }
        finally { _desktopProjection = null; _allowClose = true; Close(); }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
