using System.Windows;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private async void ApplicationTileSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_viewModel.CanAdjustApplicationSize && Math.Abs(e.NewValue - _viewModel.ApplicationTileDiameter) > 0.01)
            await _viewModel.SetApplicationTileDiameterAsync(e.NewValue);
    }

    private async void ApplicationIconScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_viewModel.CanAdjustApplicationSize && Math.Abs(e.NewValue - _viewModel.ApplicationIconScalePercent) > 0.01)
            await _viewModel.SetApplicationIconScaleAsync(e.NewValue);
    }

    private async void ResetApplicationSizingClicked(object sender, RoutedEventArgs e) => await _viewModel.ResetApplicationSizingAsync();
}
