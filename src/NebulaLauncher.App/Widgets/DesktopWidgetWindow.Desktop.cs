using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

public sealed partial class DesktopWidgetWindow
{
    private readonly IWidgetDesktopPlatform? _desktopPlatform;
    private WidgetDesktopProjection? _desktopProjection;
    private bool _desktopVisible;
    private bool UsesDesktopProjection => _desktopPlatform is not null &&
        WidgetWindowPolicy.ForKind(Item?.Kind ?? DesktopWidgetKind.Timer).Layer == WidgetWindowLayer.Desktop;
    public new bool IsVisible => UsesDesktopProjection ? _desktopVisible : base.IsVisible;
    private nint CurrentSurfaceHandle => UsesDesktopProjection && !_settingsOpen
        ? _desktopProjection?.Handle ?? 0 : new WindowInteropHelper(this).Handle;

    public void RetryDesktopInput()
    { if (!_disposed && IsVisible && !_settingsOpen) _desktopProjection?.RetryPendingInput(); }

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
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning("Widget show rollback failed: {0}", cleanup.Message); }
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

    private void SurfaceVisibilityChanged()
    {
        if (IsVisible && _enableTimer) _timer.Start(); else _timer.Stop();
        if (!IsVisible) { CancelBodyDrag(); SetSettingsOpen(false); CancelResize(); }
        RefreshPresentationVisibility(); UpdateSystemSampling(); Refresh();
    }

    private void EnsureDesktopProjection()
    {
        if (_desktopProjection is not null) return;
        if (ReferenceEquals(Content, _frame)) Content = null;
        try
        {
            _desktopProjection = new(_desktopPlatform!, _frame, new(Width, Height), PresentationHook);
            _desktopProjection.Failed += DesktopProjectionFailed;
        }
        catch { if (_frame.Parent is null) Content = _frame; throw; }
    }

    private void DesktopProjectionFailed(string message)
    {
        if (_disposed) return;
        _localError = message; Refresh(); PresentationFailed?.Invoke(message);
    }

    private void PrepareDesktopSettings(bool open)
    {
        if (!UsesDesktopProjection || _desktopProjection is null) return;
        _desktopProjection.SetVisible(false);
        if (open)
        {
            _desktopProjection.ReleaseFrame(); Content = _frame;
        }
        else
        {
            if (base.IsVisible) base.Hide();
            if (ReferenceEquals(Content, _frame)) Content = null;
            _desktopProjection.MountFrame();
        }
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
}
