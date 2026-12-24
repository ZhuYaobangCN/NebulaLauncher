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
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;
using ShapePath = System.Windows.Shapes.Path;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.App.Widgets;

public sealed partial class DesktopWidgetWindow : Window, IWidgetDesktopSurface
{
    internal const double BaseWidth = 360;
    internal const double BaseHeight = 190;
    private readonly DesktopWidgetController _controller;
    private readonly string _id;
    private readonly DispatcherTimer _timer;
    private readonly bool _enableTimer;
    private readonly WidgetFrame _frame;
    private readonly Grid _display = new() { Width = BaseWidth, Height = BaseHeight };
    private readonly Viewbox _displayScale;
    private readonly Grid _settings = new() { Margin = new(22, 20, 22, 20), Visibility = Visibility.Collapsed };
    private readonly ContentControl _parameterHost = new();
    private readonly CountdownWidgetFace _face = new();
    private readonly SystemStatusWidgetFace? _systemFace;
    private readonly AudioSpectrumWidgetFace? _spectrumFace;
    private readonly AudioSpectrumWidgetPolling? _spectrumPolling;
    private string? _spectrumError;
    private readonly AiUsageWidgetFace? _aiUsageFace;
    private readonly IAiUsageScriptEngine? _aiUsageScript;
    private readonly AiUsageWidgetPolling? _aiUsagePolling;
    private readonly ISecretProtector? _secretProtector;
    private AiUsageSnapshot _aiUsageSnapshot = AiUsageSnapshot.Empty;
    private string? _aiUsageError;
    private readonly ISystemStatusScriptEngine? _systemScript;
    private readonly SystemStatusWidgetPolling? _systemPolling;
    private readonly SystemStatusHistory _systemHistory = new();
    private SystemStatusSnapshot _systemSnapshot = SystemStatusSnapshot.Empty;
    private string? _systemError;
    private readonly Brush _desktopSurface;
    private readonly Button _toggle;
    private readonly Button _close;
    private readonly Button _settingsButton;
    private readonly Button _save;
    private readonly Button _cancel;
    private readonly Thumb _resizeGrip;
    private WidgetParameterControl? _parameters;
    private bool _settingsOpen;
    private bool _disposed;
    private bool _allowClose;
    private bool _moving;
    private bool _resizing;
    private bool _resizeSaving;
    private double _previewScale = 1;
    private readonly Func<Point?> _resizePointer;
    private readonly bool _useEventPointer;
    private readonly Func<Vector> _resizeDpi;
    private ProportionalResizeGesture? _resizeGesture;
    private long _settingsGeneration;
    private string? _localError;
    private Point? _settingsReturnPosition;
    private bool _positionInitialized;

    public DesktopWidgetWindow(DesktopWidgetController controller, string id, bool enableTimer = true,
        ISystemStatusSource? systemStatusSource = null, ISystemStatusScriptEngine? systemStatusScript = null,
        Func<Point?>? resizePointer = null, Func<Vector>? resizeDpi = null,
        IWidgetWindowPresentation? windowPresentation = null, IWidgetDesktopPlatform? desktopPlatform = null,
        IAudioSpectrumSource? audioSpectrumSource = null, IAudioSpectrumScriptEngine? audioSpectrumScript = null,
        IAiUsageSource? aiUsageSource = null, IAiUsageScriptEngine? aiUsageScript = null,
        ISecretProtector? secretProtector = null)
    {
        _controller = controller; _id = id; _enableTimer = enableTimer; _desktopPlatform = desktopPlatform; _secretProtector = secretProtector;
        _desktopSurface = Brush(Item?.Kind switch { DesktopWidgetKind.AudioSpectrum => "#64101A22",
            DesktopWidgetKind.SystemStatus or DesktopWidgetKind.AiUsage => "#A0101A22", _ => "#B8101A22" });
        _useEventPointer = resizePointer is null;
        _resizePointer = resizePointer ?? ReadResizePointer; _resizeDpi = resizeDpi ?? ReadResizeDpi;
        Title = "星云小组件"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (Item?.Kind == DesktopWidgetKind.SystemStatus)
        {
            ArgumentNullException.ThrowIfNull(systemStatusSource);
            ArgumentNullException.ThrowIfNull(systemStatusScript);
            _systemFace = new(); _systemScript = systemStatusScript;
            _systemPolling = new(systemStatusSource, (snapshot, error) => ApplySystemStatusSample(snapshot, error));
        }
        if (Item?.Kind == DesktopWidgetKind.AudioSpectrum)
        {
            ArgumentNullException.ThrowIfNull(audioSpectrumSource);
            ArgumentNullException.ThrowIfNull(audioSpectrumScript);
            _spectrumFace = new();
            _spectrumPolling = new(audioSpectrumSource, audioSpectrumScript, (display, error) =>
            {
                if (_disposed) return;
                _spectrumError = error; _spectrumFace.SetSpectrum(display, _controller.Error ?? _localError ?? error);
            }, SystemParameters.ClientAreaAnimation);
        }
        if (Item?.Kind == DesktopWidgetKind.AiUsage)
        {
            ArgumentNullException.ThrowIfNull(aiUsageSource);
            ArgumentNullException.ThrowIfNull(aiUsageScript);
            _aiUsageFace = new(); _aiUsageScript = aiUsageScript;
            _aiUsagePolling = new(aiUsageSource, () => Item?.AiUsage ?? new AiUsageWidgetSettings(),
                (snapshot, error) => ApplyAiUsageSample(snapshot, error));
        }
        _settingsButton = _systemFace?.SettingsButton ?? _spectrumFace?.SettingsButton ?? _aiUsageFace?.SettingsButton ?? _face.SettingsButton;
        _close = _systemFace?.CloseButton ?? _spectrumFace?.CloseButton ?? _aiUsageFace?.CloseButton ?? _face.CloseButton;
        _toggle = _face.TimerToggleButton;
        AttachAction(_settingsButton, () => { SetSettingsOpen(true); return Task.CompletedTask; });
        AttachAction(_close, async () => { await _controller.SetVisibleAsync(_id, false); });
        AttachAction(_toggle, async () =>
        {
            if (Item is not { } item) return;
            var display = _controller.Render(item);
            if (item.EndsAtUtc is not null && !display.IsComplete) await _controller.PauseAsync(_id);
            else await _controller.StartAsync(_id);
        });
        AttachAction(_face.ResetButton, async () => { await _controller.ResetAsync(_id); });
        var widgetFace = (FrameworkElement?)_systemFace ?? (FrameworkElement?)_spectrumFace ?? (FrameworkElement?)_aiUsageFace ?? _face;
        _display.Width = widgetFace.Width; _display.Height = widgetFace.Height;
        _display.Children.Add(widgetFace);
        _resizeGrip = new Thumb { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNWSE, Margin = new(0, 0, 6, 5), Background = Brushes.Transparent, Focusable = false };
        var gripTemplate = new ControlTemplate(typeof(Thumb));
        var gripSurface = new FrameworkElementFactory(typeof(Border)); gripSurface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var gripPath = new FrameworkElementFactory(typeof(ShapePath)); gripPath.SetValue(ShapePath.DataProperty, Geometry.Parse("M 5,17 L 17,5 M 11,17 L 17,11")); gripPath.SetValue(ShapePath.StrokeProperty, Brush("#6B91A4")); gripPath.SetValue(ShapePath.StrokeThicknessProperty, 1d);
        gripSurface.AppendChild(gripPath); gripTemplate.VisualTree = gripSurface; _resizeGrip.Template = gripTemplate;
        AutomationProperties.SetName(_resizeGrip, "调整小组件大小"); AutomationProperties.SetAutomationId(_resizeGrip, "WidgetResizeGrip");
        _resizeGrip.DragStarted += ResizeStarted; _resizeGrip.DragDelta += ResizeDelta; _resizeGrip.DragCompleted += ResizeCompleted;
        _displayScale = new Viewbox { Child = _display, Stretch = Stretch.Uniform };
        _settings.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); _settings.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _settings.Children.Add(new ScrollViewer { Content = _parameterHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var settingsActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 15, 0, 0) };
        _cancel = PlainButton("取消", () => SetSettingsOpen(false)); AutomationProperties.SetAutomationId(_cancel, "WidgetCancel");
        _save = PlainButton("保存", async () => { await SaveSettingsAsync(); }, primary: true); AutomationProperties.SetAutomationId(_save, "WidgetSave");
        settingsActions.Children.Add(_cancel); settingsActions.Children.Add(_save); Grid.SetRow(settingsActions, 1); _settings.Children.Add(settingsActions);
        var root = new Grid(); root.Children.Add(_displayScale); root.Children.Add(_settings); root.Children.Add(_resizeGrip);
        _frame = new WidgetFrame { Child = root, Background = _desktopSurface };
        _frame.MouseEnter += (_, _) => RefreshSpectrumAppearance();
        _frame.MouseLeave += (_, _) => RefreshSpectrumAppearance();
        _frame.IsKeyboardFocusWithinChanged += (_, _) => RefreshSpectrumAppearance();
        _frame.LostMouseCapture += (_, _) => RefreshSpectrumAppearance();
        Content = _frame;
        InitializePresentation(windowPresentation);
        _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) }; _timer.Tick += TimerTick;
        _controller.Changed += ControllerChanged;
        SourceInitialized += (_, _) => RestorePosition();
        SizeChanged += (_, _) => ClampCurrentPosition();
        DpiChanged += (_, _) => { CancelBodyDrag(); CancelResize(); Dispatcher.BeginInvoke(new Action(ClampCurrentPosition), DispatcherPriority.Loaded); };
        ContentRendered += (_, _) => ClampCurrentPosition();
        IsVisibleChanged += (_, _) => { if (!UsesDesktopProjection) SurfaceVisibilityChanged(); };
        PreviewKeyDown += HandleWidgetKeyDown;
        _frame.PreviewKeyDown += HandleWidgetKeyDown;
        Closing += HandleClosing; Closed += (_, _) => Dispose();
        Refresh();
    }

    private void HandleWidgetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape) return;
        if (_bodyDrag is not null) { CancelBodyDrag(); e.Handled = true; }
        else if (_resizing) { CancelResize(); e.Handled = true; }
        else if (_settingsOpen) { SetSettingsOpen(false); e.Handled = true; }
    }

    private DesktopWidget? Item => _controller.Items.FirstOrDefault(item => item.Id == _id);
    public FrameworkElement SnapshotSurface => _frame;
    public void Reveal()
    {
        if (_disposed) return;
        if (!IsVisible) Show();
        var handle = CurrentSurfaceHandle;
        if (handle != 0) ApplyPresentation();
    }
    internal double CurrentScale => _previewScale;

    internal void ApplySystemStatusSample(SystemStatusSnapshot snapshot, string? error = null, DateTimeOffset? timestamp = null)
    {
        if (_disposed || _systemFace is null) return;
        _systemSnapshot = snapshot; _systemError = error;
        _systemHistory.Add(snapshot, timestamp ?? DateTimeOffset.UtcNow);
        Refresh();
    }

    internal void ApplyAiUsageSample(AiUsageSnapshot snapshot, string? error = null)
    {
        if (_disposed || _aiUsageFace is null) return;
        _aiUsageSnapshot = snapshot; _aiUsageError = error;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed || Item is not { } item) return;
        if (_spectrumFace is not null)
            _spectrumFace.Render(item, _controller.IsSaving, _controller.Error ?? _localError ?? _spectrumError);
        else if (_systemFace is not null && _systemScript is not null)
        {
            var history = _systemHistory.Snapshot(DateTimeOffset.UtcNow);
            string networkScale;
            SystemStatusDisplay display;
            try
            {
                display = _systemScript.RenderSystemStatus(_systemSnapshot);
                networkScale = _systemScript.RenderNetworkScale(history.NetworkScaleBytesPerSecond);
            }
            catch (Exception exception)
            {
                display = new("—", "—", "", "—", "—", 0, 0);
                networkScale = "—";
                _systemError = "小组件显示失败：" + exception.Message;
            }
            _systemFace.Render(item, display, _controller.IsSaving, _controller.Error ?? _localError ?? _systemError, history, networkScale);
        }
        else if (_aiUsageFace is not null && _aiUsageScript is not null)
        {
            _aiUsagePolling?.Configure(item.AiUsage ?? new AiUsageWidgetSettings());
            AiUsageDisplay display;
            string? scriptError = null;
            try
            {
                display = _aiUsageScript.RenderAiUsage(_aiUsageSnapshot, DateTimeOffset.UtcNow);
            }
            catch (Exception exception)
            {
                display = new("—", "", "", 0, true, "—", "", "异常", true, "—");
                scriptError = "小组件显示失败：" + exception.Message;
            }
            _aiUsageFace.Render(item, display, _controller.IsSaving, _controller.Error ?? _localError ?? scriptError ?? _aiUsageError);
        }
        else
        {
            var display = _controller.Render(item);
            _face.Render(item, display, _controller.IsSaving, _controller.Error ?? _localError);
            _frame.IsComplete = display.IsComplete;
        }
        _save.IsEnabled = !_controller.IsSaving;
        _resizeGrip.IsEnabled = !_controller.IsSaving;
        if (_parameters is not null) _parameters.IsEnabled = !_controller.IsSaving;
        if (!_resizing && !_resizeSaving) ApplyScale(item.Scale);
    }

    internal void SetSettingsOpen(bool open)
    {
        if (_disposed || _settingsOpen == open || open && Item is null) return;
        CancelBodyDrag();
        CancelResize();
        if (open && IsVisible) _returnForeground = _windowPresentation.CaptureForegroundWindow();
        var handle = CurrentSurfaceHandle;
        if (open) _settingsReturnPosition = handle != 0 && GetWindowRect(handle, out var current) ? new Point(current.Left, current.Top) : null;
        _settingsOpen = open; _settingsGeneration++;
        _dragModifierActive = false;
        if (!open) RestoreSettingsFocus();
        PrepareDesktopSettings(open);
        if (!UsesDesktopProjection) ApplyPresentation();
        if (_settingsOpen != open || _disposed) return;
        UpdateSystemSampling();
        _frame.Background = open ? Brush("#EF101A22") : _desktopSurface;
        _displayScale.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        _settings.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _resizeGrip.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open)
        {
            _parameters = new WidgetParameterControl(Item!, _secretProtector); _parameterHost.Content = _parameters;
            _parameters.ShowError(_controller.Error);
        }
        else { _parameterHost.Content = null; _parameters = null; }
        ApplyScale(Item?.Scale ?? 1);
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

    internal async Task<bool> SaveSettingsAsync()
    {
        if (_disposed || !_settingsOpen || _controller.IsSaving || _parameters is null || Item is not { } item || !_parameters.TryGetDraft(item, out var draft)) return false;
        var generation = _settingsGeneration;
        var success = draft == item || await _controller.UpdateAsync(draft);
        if (_disposed || !_settingsOpen || generation != _settingsGeneration) return success;
        if (success) SetSettingsOpen(false); else _parameters.ShowError(_controller.Error ?? "设置未能保存。");
        Refresh();
        return success;
    }

    private void ApplyScale(double scale)
    {
        _previewScale = double.IsFinite(scale) ? Math.Clamp(scale, 0.65, 2) : 1;
        Width = _settingsOpen ? Math.Max(_display.Width, _display.Width * _previewScale) : _display.Width * _previewScale;
        Height = _settingsOpen ? 390 : _display.Height * _previewScale;
        if (UsesDesktopProjection && !_settingsOpen) _desktopProjection?.Resize(new(Width, Height));
        RefreshSpectrumAppearance();
    }

    internal void PreviewScale(double scale)
    {
        if (_disposed || _settingsOpen) return;
        _resizing = true;
        ApplyScale(scale);
    }

    internal async Task<bool> CommitResizeAsync(double scale)
    {
        if (_disposed || _resizeSaving) return false;
        if (_settingsOpen || _controller.IsSaving) { CancelResize(); ApplyScale(Item?.Scale ?? 1); return false; }
        _resizing = false; _resizeGesture = null;
        _resizeSaving = true;
        try { return await _controller.ResizeAsync(_id, Math.Clamp(scale, 0.65, 2)); }
        finally { _resizeSaving = false; if (!_disposed) { ApplyScale(Item?.Scale ?? 1); ClampCurrentPosition(); } }
    }

    private void ResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (_disposed || _settingsOpen || _controller.IsSaving || _resizeSaving || ReadGestureStartPointer() is not { } origin)
        { _resizeGrip.CancelDrag(); return; }
        var dpi = _resizeDpi();
        _resizeGesture = new(_display.Width, _display.Height, _previewScale, origin.X, origin.Y,
            dpi.X, dpi.Y, DesktopWidgetController.MinimumScale, DesktopWidgetController.MaximumScale);
        _resizing = true;
    }
    private void ResizeDelta(object sender, DragDeltaEventArgs e)
    {
        // Thumb reports a residual in its own moving coordinates. Resizing moves the
        // bottom-right grip, so accumulating Horizontal/VerticalChange creates feedback.
        UpdateResizeFromPointer();
    }
    private async void ResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_resizing) return;
        if (!e.Canceled && IsVisible) UpdateResizeFromPointer();
        await CompleteResizeGestureAsync(e.Canceled || !IsVisible);
    }
    private void UpdateResizeFromPointer()
    {
        if (!_resizing || _disposed || _resizeGesture is null) return;
        if (_resizePointer() is not { } pointer) { CancelResize(); return; }
        PreviewScale(_resizeGesture.ScaleAt(pointer.X, pointer.Y));
    }
    internal async Task<bool> CompleteResizeGestureAsync(bool canceled)
    {
        if (!_resizing) return false;
        var scale = _previewScale; _resizing = false; _resizeGesture = null;
        if (canceled || _disposed) { if (!_disposed) ApplyScale(Item?.Scale ?? 1); return false; }
        try { return await CommitResizeAsync(scale); }
        finally { QueuePresentation(); }
    }
    private void CancelResize()
    {
        if (!_resizing) return;
        _resizing = false; _resizeGesture = null; _resizeGrip.CancelDrag();
        if (!_disposed) ApplyScale(Item?.Scale ?? 1);
    }
    private static Point? ReadResizePointer() => WindowsPointerController.ReadPosition() is { } point ? new(point.X, point.Y) : null;
    private Point? ReadGestureStartPointer(MouseEventArgs? input = null)
    {
        // Queued press messages can be processed after the physical cursor has already moved.
        // Start at the WPF message position; final movement still samples the physical pointer.
        if (_useEventPointer && PresentationSource.FromVisual(_frame) is not null)
            return _frame.PointToScreen(input?.GetPosition(_frame) ?? Mouse.GetPosition(_frame));
        return _resizePointer();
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

    private void RestorePosition()
    {
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || Item is not { } item) return;
        if (_positionInitialized && item.Left is null && item.Top is null) { ClampCurrentPosition(); return; }
        var x = double.IsFinite(item.Left ?? double.NaN) ? item.Left!.Value : double.NaN;
        var y = double.IsFinite(item.Top ?? double.NaN) ? item.Top!.Value : double.NaN;
        var screen = double.IsFinite(x) && double.IsFinite(y) ? Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Clamp(x, int.MinValue, int.MaxValue), (int)Math.Clamp(y, int.MinValue, int.MaxValue))) : Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        var bounds = screen.WorkingArea; var dpiScale = GetDpiForWindow(handle) / 96d; if (dpiScale <= 0) dpiScale = 1;
        var index = Math.Max(0, _controller.Items.ToList().FindIndex(entry => entry.Id == _id));
        if (!double.IsFinite(x)) x = bounds.Right - Width * dpiScale - 24 - index % 3 * 26;
        if (!double.IsFinite(y)) y = bounds.Top + 24 + index % 8 * 28;
        var position = ClampPosition(x, y, Width * dpiScale, Height * dpiScale, new(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        MoveWindowScreen(handle, (int)position.X, (int)position.Y);
        _positionInitialized = true;
    }
    private void ClampCurrentPosition()
    {
        if (_disposed || _moving || _resizing || !IsVisible) return;
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) return;
        var bounds = Forms.Screen.FromRectangle(new System.Drawing.Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top)).WorkingArea;
        var dpiScale = GetDpiForWindow(handle) / 96d; if (dpiScale <= 0) dpiScale = 1;
        var position = ClampPosition(rect.Left, rect.Top, Width * dpiScale, Height * dpiScale, new(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        MoveWindowScreen(handle, (int)position.X, (int)position.Y);
    }
    internal static Point ClampPosition(double x, double y, double width, double height, Rect bounds) => new(Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - width)), Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height)));
    public void RecheckPosition() { if (!_disposed && !_moving && !_resizing && IsVisible) { _desktopProjection?.RefreshDesktop(); _appliedPresentation = null; ApplyPresentation(); RestorePosition(); } }
    private void UpdateSystemSampling()
    {
        _spectrumPolling?.SetActive(IsVisible && !_settingsOpen && _enableTimer);
        _aiUsagePolling?.SetActive(IsVisible && !_settingsOpen && _enableTimer);
        if (_systemPolling is null) return;
        var active = IsVisible && !_settingsOpen && _enableTimer;
        if (active) { _systemSnapshot = SystemStatusSnapshot.Empty; _systemError = null; }
        else _systemHistory.Pause(DateTimeOffset.UtcNow);
        _systemPolling.SetActive(active);
    }
    private void TimerTick(object? sender, EventArgs e)
    {
        if (_systemPolling is not null) _ = _systemPolling.PollAsync();
        else if (_aiUsagePolling is not null) { _aiUsagePolling.Tick(); Refresh(); }
        else Refresh();
    }
    private void ControllerChanged(object? sender, EventArgs e) { if (_disposed) return; if (Dispatcher.CheckAccess()) Refresh(); else Dispatcher.BeginInvoke(new Action(Refresh)); }
    private async void HandleClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true; if (_controller.IsSaving) return;
        try { await _controller.SetVisibleAsync(_id, false); } catch (Exception exception) { _localError = exception.Message; Refresh(); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _settingsGeneration++; _disposed = true; CancelBodyDrag(); CancelResize(); _timer.Stop(); _timer.Tick -= TimerTick; _controller.Changed -= ControllerChanged;
        _systemPolling?.Dispose();
        _spectrumPolling?.Dispose();
        _aiUsagePolling?.Dispose();
        DisposePresentation();
        try { _desktopProjection?.Dispose(); }
        finally { _desktopProjection = null; _allowClose = true; Close(); }
    }
    private static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static SolidColorBrush Brush(string hex) => new(Color(hex));
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
