using System.Windows;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    public Action<string>? SelectTaskbarEntryAction { get; set; }

    private async void PinTaskbarClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanRequestTaskbarPin) return;
        var generation = _viewModel.TaskbarEditorToken;
        var wasTopmost = Topmost;
        _nativeDialogOpen = true; UpdateInputScope();
        // The system confirmation has no owner HWND; yield the topmost layer without losing the editor.
        Topmost = false;
        try { await _viewModel.RequestTaskbarPinAsync(); }
        finally
        {
            _nativeDialogOpen = false;
            if (_viewModel.IsTaskbarEditorCurrent(generation) && IsVisible && ScreenLocked?.Invoke() != true)
                Topmost = wasTopmost;
            UpdateInputScope();
        }
    }

    private async void ManualTaskbarClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanConfigureTaskbar || SelectTaskbarEntryAction is null) return;
        var generation = _viewModel.TaskbarEditorToken;
        var result = await _viewModel.CreateTaskbarEntryAsync();
        if (!_viewModel.IsTaskbarEditorCurrent(generation) || ScreenLocked?.Invoke() == true || result is not { ShortcutPath: { } path } || result.State == TaskbarPinState.Failed) return;
        _nativeDialogOpen = true; UpdateInputScope();
        try
        {
            SelectTaskbarEntryAction(path);
            // Keep the settings context while yielding the fullscreen topmost overlay to Explorer.
            if (!_allowClose && _viewModel.IsTaskbarEditorCurrent(generation) && ScreenLocked?.Invoke() != true)
            { Topmost = false; Hide(); }
        }
        catch (Exception exception)
        { if (!_allowClose && _viewModel.IsTaskbarEditorCurrent(generation)) _viewModel.SetTaskbarUnavailable("无法显示任务栏入口：" + exception.Message); }
        finally { _nativeDialogOpen = false; UpdateInputScope(); }
    }
}
