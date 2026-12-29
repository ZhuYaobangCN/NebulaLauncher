using System.Windows;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    public void ConfigureWidgets(DesktopWidgetController controller, Func<DesktopWidgetKind, bool, Task<bool>>? toggleDesktop = null)
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl previous) previous.Dispose();
        var library = new WidgetLibraryControl(controller, _viewModel, toggleDesktop,
            () => _busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true);
        library.SetPanelActive(_viewModel.IsWidgetLibraryOpen);
        WidgetLibraryContent.Content = library;
        CloseWidgetLibraryButton.Style = WidgetActionStyles.Quiet;
    }

    private void RefreshWidgetLibraryState()
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl library)
            library.SetPanelActive(_viewModel.IsWidgetLibraryOpen);
    }

    private void DisposeWidgetLibrary()
    {
        if (WidgetLibraryContent.Content is WidgetLibraryControl library) library.Dispose();
    }

    private void WidgetsClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || _drag is not null || HasTilePress || ScreenLocked?.Invoke() == true || WidgetLibraryContent.Content is null) return;
        _viewModel.OpenWidgetLibrary();
    }

    private void CloseWidgetsClicked(object sender, RoutedEventArgs e) => _viewModel.CloseWidgetLibrary();

    private async void EnableNetworkComponentClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.NetworkRules, true);
    }

    private async void EnableInputComponentClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.InputMethodRules, true);
    }

}
