using System.Windows;
using System.Windows.Controls;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private RadioButton[] SettingsTabs() => [GeneralTab, AppearanceTab, CategoriesTab, LibraryTab, ShortcutsTab, NetworkTab];

    private RadioButton SelectedSettingsTab() => SettingsTabs().FirstOrDefault(tab => tab.IsChecked == true) ?? GeneralTab;

    private void SettingsSectionChanged(object sender, RoutedEventArgs e)
    {
        if (SettingsBody is null || sender is not RadioButton tab) return;
        foreach (var (name, section) in new (string, StackPanel)[]
        {
            ("General", GeneralSection), ("Appearance", AppearanceSection), ("Categories", CategoriesSection),
            ("Library", LibrarySection), ("Shortcuts", ShortcutsSection), ("Network", NetworkSection)
        }) section.Visibility = Equals(tab.Tag, name) ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroller.ScrollToTop();
        tab.BringIntoView();
    }
}
