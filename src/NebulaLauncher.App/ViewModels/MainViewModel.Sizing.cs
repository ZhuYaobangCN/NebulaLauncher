using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private const double MaximumApplicationTileDiameter = 144;
    private double _applicationTileDiameter;
    private double _applicationIconScalePercent;
    private long _applicationSizingRevision;
    public double ApplicationTileDiameter => _applicationTileDiameter;
    public double ApplicationIconScalePercent => _applicationIconScalePercent;
    public bool CanAdjustApplicationSize => IsSettingsOpen && !IsSavingLayout && !IsSavingShortcuts && !IsRecordingShortcut;
    public Func<double, double, Task>? SaveApplicationSizingAsync { get; set; }

    private void InitializeApplicationSizing()
    {
        _applicationTileDiameter = Settings.Layout.ApplicationRadius * 2;
        _applicationIconScalePercent = Settings.Layout.ApplicationIconScalePercent;
    }

    public Task SetApplicationTileDiameterAsync(double diameter) => SetApplicationSizingAsync(diameter, ApplicationIconScalePercent);
    public Task SetApplicationIconScaleAsync(double percent) => SetApplicationSizingAsync(ApplicationTileDiameter, percent);
    public Task ResetApplicationSizingAsync() => SetApplicationSizingAsync(96, 50);

    private async Task SetApplicationSizingAsync(double diameter, double iconScale)
    {
        if (!double.IsFinite(diameter) || !double.IsFinite(iconScale) || IsSavingLayout || IsSavingShortcuts || IsRecordingShortcut) return;
        diameter = Math.Round(Math.Clamp(diameter, 64, MaximumApplicationTileDiameter));
        iconScale = Math.Round(Math.Clamp(iconScale, 35, 60));
        if (diameter == ApplicationTileDiameter && iconScale == ApplicationIconScalePercent) return;
        var revision = ++_applicationSizingRevision;
        SetApplicationSizingPreview(diameter, iconScale);
        await _appearanceSaveGate.WaitAsync();
        try
        {
            // Changes during an in-flight save share one latest preview, including both controls.
            if (revision != _applicationSizingRevision ||
                diameter == Settings.Layout.ApplicationRadius * 2 && iconScale == Settings.Layout.ApplicationIconScalePercent) return;
            if (SaveApplicationSizingAsync is not null) await SaveApplicationSizingAsync(diameter, iconScale);
            else if (!IsDemo) throw new InvalidOperationException("设置存储尚未就绪。");
            Settings = Settings with { Layout = Settings.Layout with
                { ApplicationRadius = diameter / 2, ApplicationIconScalePercent = iconScale } };
        }
        catch (Exception exception)
        {
            if (revision == _applicationSizingRevision)
                SetApplicationSizingPreview(Settings.Layout.ApplicationRadius * 2, Settings.Layout.ApplicationIconScalePercent);
            Status = $"图标尺寸未保存，已保留原设置：{exception.Message}";
        }
        finally { _appearanceSaveGate.Release(); }
    }

    private void SetApplicationSizingPreview(double diameter, double iconScale)
    {
        _applicationTileDiameter = diameter;
        _applicationIconScalePercent = iconScale;
        OnPropertyChanged(nameof(ApplicationTileDiameter));
        OnPropertyChanged(nameof(ApplicationIconScalePercent));
        // Re-project saved coordinates at the new pitch without saving or resetting those positions.
        if (Session.Stage == LauncherStage.Category)
        {
            var category = ArrangeCategories().Tiles.First(tile => tile.Id == Session.ActiveCategoryId);
            _anchor = category.Center;
            _selectedCategoryRadius = category.Radius;
        }
        Rebuild();
    }
}
