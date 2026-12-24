using System.Windows;
using System.Windows.Media;

namespace NebulaLauncher.App.Widgets;

public sealed partial class DesktopWidgetWindow
{
    private void RefreshSpectrumAppearance()
    {
        if (_spectrumFace is null || _disposed) return;
        var minimal = _spectrumFace.IsTransparentSkin;
        var interacting = _frame.IsMouseOver || _frame.IsKeyboardFocusWithin || OwnsMouseCapture || _bodyDrag is not null || _resizing;
        _frame.Background = _settingsOpen ? Brush("#EF101A22") : minimal ? Brushes.Transparent : _desktopSurface;
        _frame.ShowCornerMarks = _settingsOpen || !minimal;
        _spectrumFace.SetInteractionVisible(interacting);
        _resizeGrip.Visibility = !_settingsOpen && (!minimal || interacting) ? Visibility.Visible : Visibility.Collapsed;
    }
}
