using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NebulaLauncher.App.Controls;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private Point? _applicationContextAnchor;
    private bool _applicationContextOpensUp;

    internal ContextMenuBounds LastApplicationContextBounds { get; private set; } = new(0, 0, false, false);

    internal void SetApplicationContextAnchor(Point anchor)
    {
        _applicationContextAnchor = anchor;
        if (_viewModel.IsApplicationContextMenuOpen) PositionApplicationContextMenu();
    }

    private Point ResolveApplicationContextAnchor(MouseButtonEventArgs e, Button? tileButton)
    {
        var pointer = e.GetPosition(RootSurface);
        if (tileButton is not null && tileButton.ActualWidth > 0 && tileButton.ActualHeight > 0 &&
            RootSurface.IsAncestorOf(tileButton) && tileButton.TransformToAncestor(RootSurface) is { } transform)
        {
            var bounds = transform.TransformBounds(new Rect(0, 0, tileButton.ActualWidth, tileButton.ActualHeight));
            var hitArea = bounds;
            hitArea.Inflate(2, 2);
            if (IsVisible && double.IsFinite(pointer.X) && double.IsFinite(pointer.Y) && hitArea.Contains(pointer))
                return pointer;
            return new Point(bounds.Left + bounds.Width * 0.65, bounds.Top + bounds.Height * 0.55);
        }

        if (IsVisible && double.IsFinite(pointer.X) && double.IsFinite(pointer.Y) && (pointer.X > 0 || pointer.Y > 0))
            return pointer;

        return ResolveFallbackApplicationContextAnchor();
    }

    private Point ResolveFallbackApplicationContextAnchor()
    {
        if (_viewModel.ApplicationSettingsId is { } id)
        {
            if (_buttons.TryGetValue(id, out var tileButton) && tileButton.ActualWidth > 0 && tileButton.ActualHeight > 0 &&
                RootSurface.IsAncestorOf(tileButton) && tileButton.TransformToAncestor(RootSurface) is { } tileTransform)
            {
                var bounds = tileTransform.TransformBounds(new Rect(0, 0, tileButton.ActualWidth, tileButton.ActualHeight));
                return new Point(bounds.Left + bounds.Width * 0.65, bounds.Top + bounds.Height * 0.55);
            }

            if (RecentApplicationsPanel is not null)
            {
                foreach (var child in RecentApplicationsPanel.Children.OfType<Grid>())
                {
                    var recentButton = child.Children.OfType<HexTileButton>()
                        .FirstOrDefault(button => button.Tag is SceneTile tile && tile.Id == id);
                    if (recentButton is not null && recentButton.ActualWidth > 0 && recentButton.ActualHeight > 0 &&
                        RootSurface.IsAncestorOf(recentButton) && recentButton.TransformToAncestor(RootSurface) is { } recentTransform)
                    {
                        var bounds = recentTransform.TransformBounds(new Rect(0, 0, recentButton.ActualWidth, recentButton.ActualHeight));
                        return new Point(bounds.Left + bounds.Width * 0.65, bounds.Top + bounds.Height * 0.55);
                    }
                }
            }
        }

        var viewWidth = RootSurface.ActualWidth > 0 ? RootSurface.ActualWidth : Width;
        var viewHeight = RootSurface.ActualHeight > 0 ? RootSurface.ActualHeight : Height;
        return new Point(Math.Max(0, viewWidth / 2), Math.Max(0, viewHeight / 2));
    }

    private void PositionApplicationContextMenu()
    {
        if (ApplicationSettingsPanel is null || RootSurface is null) return;
        var viewWidth = RootSurface.ActualWidth > 0 ? RootSurface.ActualWidth : Width;
        var viewHeight = RootSurface.ActualHeight > 0 ? RootSurface.ActualHeight : Height;
        if (viewWidth <= 0 || viewHeight <= 0) return;

        ApplicationSettingsPanel.MaxHeight = Math.Max(160, viewHeight - 24);
        var menuWidth = ApplicationSettingsPanel.ActualWidth;
        var menuHeight = ApplicationSettingsPanel.ActualHeight;
        if (menuWidth <= 0 || menuHeight <= 0)
        {
            ApplicationSettingsPanel.Measure(new Size(Math.Max(200, viewWidth - 24), ApplicationSettingsPanel.MaxHeight));
            if (menuWidth <= 0) menuWidth = ApplicationSettingsPanel.DesiredSize.Width;
            if (menuHeight <= 0) menuHeight = ApplicationSettingsPanel.DesiredSize.Height;
        }
        if (menuWidth <= 0) menuWidth = ApplicationSettingsPanel.Width > 0 ? ApplicationSettingsPanel.Width : 264;
        if (menuHeight <= 0) menuHeight = 300;

        var anchor = _applicationContextAnchor ?? ResolveFallbackApplicationContextAnchor();
        var bounds = ContextMenuPlacement.Place(
            new LayoutPoint(anchor.X, anchor.Y),
            menuWidth,
            menuHeight,
            new Viewport(viewWidth, viewHeight));
        LastApplicationContextBounds = bounds;
        _applicationContextOpensUp = bounds.OpensUp;
        Canvas.SetLeft(ApplicationSettingsPanel, Math.Round(bounds.Left));
        Canvas.SetTop(ApplicationSettingsPanel, Math.Round(bounds.Top));
    }

    private void ApplicationContextMenuSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_viewModel.IsApplicationContextMenuOpen) PositionApplicationContextMenu();
    }

    private void ApplicationContextMenuBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_nativeDialogOpen) _viewModel.CloseApplicationSettings();
        e.Handled = true;
    }

    private async void OpenApplicationFromMenuClicked(object sender, RoutedEventArgs e) =>
        await OpenApplicationFromMenuAsync();

    private async Task OpenApplicationFromMenuAsync()
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.OpenApplicationFromMenuAsync();
    }

    private async void RunApplicationAsAdministratorClicked(object sender, RoutedEventArgs e) =>
        await RunApplicationAsAdministratorAsync();

    private async Task RunApplicationAsAdministratorAsync()
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        await _viewModel.RunApplicationAsAdministratorAsync();
    }

    private async void DeleteApplicationClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true || !_viewModel.CanDeleteApplication) return;
        await _viewModel.DeleteApplicationAsync();
    }

    private void OpenApplicationDetailClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen || ScreenLocked?.Invoke() == true) return;
        var section = ParseApplicationDetailSection((sender as FrameworkElement)?.Tag as string);
        _viewModel.OpenApplicationDetailSettings(section);
    }

    private void ApplicationDetailTabClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen) return;
        var section = ParseApplicationDetailSection((sender as FrameworkElement)?.Tag as string);
        if (_viewModel.SelectApplicationDetailSection(section))
            ApplicationDetailScroller?.ScrollToTop();
    }

    private void BackToApplicationMenuClicked(object sender, RoutedEventArgs e)
    {
        if (_busy || _nativeDialogOpen) return;
        _viewModel.ReturnToApplicationContextMenu();
    }

    private static ApplicationDetailSection ParseApplicationDetailSection(string? tag) => tag switch
    {
        "Icon" => ApplicationDetailSection.Icon,
        "Input" => ApplicationDetailSection.Input,
        "Network" => ApplicationDetailSection.Network,
        _ => ApplicationDetailSection.Launch
    };

    private Button[] ApplicationContextMenuButtons() =>
    [
        OpenApplicationFromMenuButton,
        RunApplicationAsAdministratorButton,
        OpenLaunchSettingsButton,
        OpenIconSettingsButton,
        OpenInputSettingsButton,
        OpenNetworkSettingsButton,
        DeleteApplicationButton
    ];

    private void FocusApplicationContextMenu()
    {
        var first = ApplicationContextMenuButtons().FirstOrDefault(button => button is not null && button.IsEnabled);
        first?.Focus();
    }

    private void FocusApplicationDetailSection()
    {
        UIElement target = _viewModel.ApplicationDetailSection switch
        {
            ApplicationDetailSection.Icon => ChooseApplicationIconButton.IsEnabled ? ChooseApplicationIconButton : CloseApplicationSettingsButton,
            ApplicationDetailSection.Input => InputProfileBox,
            ApplicationDetailSection.Network => NetworkConditionBox,
            _ => PreferExistingBox
        };
        target.Focus();
    }

    private void HandleApplicationContextMenuKeyDown(KeyEventArgs e)
    {
        if (!_viewModel.IsApplicationContextMenuOpen) return;
        if (e.Key is Key.Down or Key.Up)
        {
            var items = ApplicationContextMenuButtons().Where(button => button.IsEnabled).ToArray();
            if (items.Length == 0) return;
            var focused = Keyboard.FocusedElement as Button ?? FocusManager.GetFocusedElement(this) as Button;
            var current = Array.IndexOf(items, focused);
            var next = e.Key == Key.Down
                ? current < 0 ? 0 : (current + 1) % items.Length
                : current <= 0 ? items.Length - 1 : current - 1;
            items[next].Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Right && e.OriginalSource is Button { Tag: string tag })
        {
            _viewModel.OpenApplicationDetailSettings(ParseApplicationDetailSection(tag));
            e.Handled = true;
        }
    }
}
