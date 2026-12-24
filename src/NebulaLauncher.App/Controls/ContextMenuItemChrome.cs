using System.Windows;
using System.Windows.Media;

namespace NebulaLauncher.App.Controls;

public static class ContextMenuItemChrome
{
    public static readonly DependencyProperty IconDataProperty = DependencyProperty.RegisterAttached(
        "IconData", typeof(Geometry), typeof(ContextMenuItemChrome), new PropertyMetadata(null));

    public static readonly DependencyProperty SummaryTextProperty = DependencyProperty.RegisterAttached(
        "SummaryText", typeof(string), typeof(ContextMenuItemChrome), new PropertyMetadata(""));

    public static readonly DependencyProperty ShowChevronProperty = DependencyProperty.RegisterAttached(
        "ShowChevron", typeof(bool), typeof(ContextMenuItemChrome), new PropertyMetadata(false));

    public static readonly DependencyProperty IsDestructiveProperty = DependencyProperty.RegisterAttached(
        "IsDestructive", typeof(bool), typeof(ContextMenuItemChrome), new PropertyMetadata(false));

    public static Geometry? GetIconData(DependencyObject element) => (Geometry?)element.GetValue(IconDataProperty);
    public static void SetIconData(DependencyObject element, Geometry? value) => element.SetValue(IconDataProperty, value);

    public static string GetSummaryText(DependencyObject element) => (string)element.GetValue(SummaryTextProperty);
    public static void SetSummaryText(DependencyObject element, string value) => element.SetValue(SummaryTextProperty, value);

    public static bool GetShowChevron(DependencyObject element) => (bool)element.GetValue(ShowChevronProperty);
    public static void SetShowChevron(DependencyObject element, bool value) => element.SetValue(ShowChevronProperty, value);

    public static bool GetIsDestructive(DependencyObject element) => (bool)element.GetValue(IsDestructiveProperty);
    public static void SetIsDestructive(DependencyObject element, bool value) => element.SetValue(IsDestructiveProperty, value);
}
