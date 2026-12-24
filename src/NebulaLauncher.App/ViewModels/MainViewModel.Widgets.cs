using NebulaLauncher.Core.Interaction;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool _isWidgetLibraryOpen;
    public bool IsWidgetLibraryOpen => _isWidgetLibraryOpen;

    public bool OpenWidgetLibrary()
    {
        if (!IsSceneInteractive || IsSavingLayout || IsEditing || Session.Stage == LauncherStage.Hidden) return false;
        SetProperty(ref _isWidgetLibraryOpen, true, nameof(IsWidgetLibraryOpen));
        OnPropertyChanged(nameof(IsSceneInteractive));
        return true;
    }

    public void CloseWidgetLibrary()
    {
        if (!SetProperty(ref _isWidgetLibraryOpen, false, nameof(IsWidgetLibraryOpen))) return;
        OnPropertyChanged(nameof(IsSceneInteractive));
    }
}
