using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.App.Widgets;

public sealed partial class DesktopWidgetWindow
{
    private IWidgetWindowPresentation _windowPresentation = null!;
    private DispatcherTimer _presentationTimer = null!;
    private HwndSource? _presentationSource;
    private WidgetWindowPresentation? _appliedPresentation;
    private bool _dragModifierActive;
    private ScreenDragGesture? _bodyDrag;
    private Point _moveStart;
    private bool _moveSaving;
    private nint _returnForeground;

    internal WidgetWindowPresentation NormalPresentation { get; private set; }
    internal bool IsDragModifierActive => _dragModifierActive;
    internal bool IsSettingsOpen => _settingsOpen;
    public bool IsClosed => _disposed || (UsesDesktopProjection ? _desktopProjection?.IsClosed == true : _presentationSource?.IsDisposed == true);
    private bool OwnsMouseCapture => Mouse.Captured is DependencyObject captured && IsFrameDescendant(captured);
    internal WidgetWindowPresentation CurrentPresentation => _settingsOpen
        ? new(WidgetWindowLayer.Topmost, ClickThrough: false, AllowActivation: true)
        : NormalPresentation with { ClickThrough = NormalPresentation.ClickThrough &&
            !(_dragModifierActive || _bodyDrag is not null || _moving || _resizing || OwnsMouseCapture) };

    internal event Action<string>? PresentationFailed;

    private void InitializePresentation(IWidgetWindowPresentation? presentation)
    {
        _windowPresentation = presentation ?? new WindowsWidgetWindowPresentation();
        NormalPresentation = WidgetWindowPolicy.ForKind(Item?.Kind ?? DesktopWidgetKind.Timer);
        Topmost = NormalPresentation.Layer == WidgetWindowLayer.Topmost;
        _presentationTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(32) };
        _presentationTimer.Tick += PresentationTick;
        SourceInitialized += (_, _) =>
        {
            _presentationSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _presentationSource?.AddHook(PresentationHook);
            ApplyPresentation();
        };
        _frame.PreviewMouseLeftButtonDown += BodyPressed;
        _frame.PreviewMouseMove += BodyMoved;
        _frame.PreviewMouseLeftButtonUp += BodyReleased;
        _frame.LostMouseCapture += (_, _) => { if (_bodyDrag is not null) CancelBodyDrag(); QueuePresentation(); };
    }

    internal bool CanStartBodyDrag(DependencyObject? source)
    {
        if (_settingsOpen || CurrentPresentation.ClickThrough) return false;
        while (source is not null && source != _frame)
        {
            if (source is ButtonBase or Thumb or TextBoxBase or PasswordBox or Selector or DatePicker or ScrollBar) return false;
            source = (source is Visual || source is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source) : null) ?? LogicalTreeHelper.GetParent(source);
        }
        return source == _frame;
    }

    internal void UpdateDragModifier(bool? fixtureOverride = null)
    {
        if (_disposed) return;
        var active = NormalPresentation.ClickThrough && !_settingsOpen && !_controller.IsSaving &&
            (fixtureOverride ?? _windowPresentation.IsDragModifierDown());
        if (_dragModifierActive == active) return;
        _dragModifierActive = active;
        ApplyPresentation();
    }

    private void RefreshPresentationVisibility()
    {
        if (IsVisible && _enableTimer)
        {
            _presentationTimer.Start();
            UpdateDragModifier();
            ApplyPresentation();
        }
        else
        {
            _presentationTimer.Stop();
            _dragModifierActive = false;
            _appliedPresentation = null;
        }
    }

    private async void PresentationTick(object? sender, EventArgs e)
    {
        UpdateDragModifier();
        // NOACTIVATE desktop windows may miss messages after the pointer leaves their bounds.
        if (_bodyDrag is null) return;
        if (!_windowPresentation.IsPrimaryButtonDown()) await CompleteBodyDragAsync();
        else UpdateBodyPosition();
    }
    private void QueuePresentation() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_disposed) return;
        UpdateDragModifier(); ApplyPresentation();
    }), DispatcherPriority.Input);

    private void ApplyPresentation()
    {
        if (_disposed) return;
        var presentation = CurrentPresentation;
        var topmost = presentation.Layer == WidgetWindowLayer.Topmost;
        if (Topmost != topmost) Topmost = topmost;
        if (UsesDesktopProjection && !_settingsOpen)
        { _desktopProjection?.Resize(new(Width, Height)); _appliedPresentation = presentation; return; }
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || _appliedPresentation == presentation) return;
        try
        {
            _windowPresentation.Apply(handle, presentation);
            _appliedPresentation = presentation;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            _localError = "小组件层级未能应用：" + exception.Message;
            _presentationTimer.Stop();
            if (IsVisible) Hide();
            PresentationFailed?.Invoke(_localError);
        }
    }

    private nint PresentationHook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (UsesDesktopProjection && window == _desktopProjection?.Handle && message is 0x02E0 or 0x02E3)
            Dispatcher.BeginInvoke(new Action(() => { if (!_disposed) { CancelBodyDrag(); CancelResize(); ApplyScale(Item?.Scale ?? 1); ClampCurrentPosition(); } }));
        return _windowPresentation.ProcessMessage(window, message, wParam, lParam, CurrentPresentation, ref handled);
    }

    private void BodyPressed(object sender, MouseButtonEventArgs e)
    {
        if (_disposed || !IsVisible || _settingsOpen) return;
        UpdateDragModifier();
        if (CurrentPresentation.ClickThrough) { e.Handled = true; return; }
        // Buttons and resize grips keep normal WPF mouse handling, including Ctrl+Alt clicks.
        if (!CanStartBodyDrag(e.OriginalSource as DependencyObject) || _controller.IsSaving || _moveSaving || _resizing || e.ClickCount != 1) return;
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || ReadGestureStartPointer(e) is not { } pointer || !GetWindowRect(handle, out var rect)) return;
        var dpi = _resizeDpi();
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
        if (_resizePointer() is not { } pointer) { CancelBodyDrag(); return; }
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
        if ((position ?? _resizePointer()) is not { } pointer) { CancelBodyDrag(); return; }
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
        _bodyDrag = null; _moving = false;
        if (_frame.IsMouseCaptured) _frame.ReleaseMouseCapture();
        if (!moved || !IsVisible || _disposed) { ApplyPresentation(); return; }
        ClampCurrentPosition();
        var handle = CurrentSurfaceHandle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) { ApplyPresentation(); return; }
        _moveSaving = true;
        try
        {
            if (!await _controller.MoveAsync(_id, rect.Left, rect.Top) && !_disposed)
                MoveWindowScreen(handle, (int)_moveStart.X, (int)_moveStart.Y);
        }
        finally { _moveSaving = false; QueuePresentation(); }
    }

    private void CancelBodyDrag()
    {
        var moved = _moving;
        _bodyDrag = null; _moving = false;
        if (_frame.IsMouseCaptured) _frame.ReleaseMouseCapture();
        var handle = CurrentSurfaceHandle;
        if (moved && handle != 0 && !_disposed) MoveWindowScreen(handle, (int)_moveStart.X, (int)_moveStart.Y);
        if (!_disposed) ApplyPresentation();
    }

    private void DisposePresentation()
    {
        _presentationTimer.Stop();
        _presentationTimer.Tick -= PresentationTick;
        _presentationSource?.RemoveHook(PresentationHook);
        _presentationSource = null;
        RestoreSettingsFocus();
        var handle = CurrentSurfaceHandle;
        if (handle != 0)
        {
            try { _windowPresentation.Release(handle); }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            { System.Diagnostics.Trace.TraceWarning("Widget parent release failed: {0}", exception.Message); }
        }
    }

    private void RestoreSettingsFocus()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != 0) _windowPresentation.RestoreForegroundWindow(handle, _returnForeground);
        _returnForeground = 0;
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
            _localError = "小组件位置未能应用：" + exception.Message;
            if (IsVisible) Hide();
            PresentationFailed?.Invoke(_localError);
        }
    }
}
