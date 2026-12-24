using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class SettingsRefinementChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var applied = new List<(AuxiliaryFeature Feature, bool Enabled)>();
            var saved = new List<(AuxiliaryFeature Feature, bool Enabled)>();
            TaskCompletionSource? pending = null;
            var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true)
            {
                ApplyAuxiliaryFeature = (feature, enabled) => { applied.Add((feature, enabled)); return new(true, enabled); },
                SaveAuxiliaryFeature = (feature, enabled) => { saved.Add((feature, enabled)); return pending?.Task ?? Task.CompletedTask; }
            };
            var window = new NebulaLauncher.App.MainWindow(model, new NeverMove(), false);
            window.ConfigureWidgets(new DesktopWidgetController([], _ => Task.CompletedTask, new LuaWidgetScriptEngine()));
            try
            {
                model.Open(); model.SearchInitial('A'); model.OpenSettings(); Pump();
                var surface = window.SnapshotSurface;
                surface.Width = 960; surface.Height = 600;
                surface.Measure(new Size(960, 600)); surface.Arrange(new Rect(0, 0, 960, 600)); surface.UpdateLayout(); Pump();
                var pages = new[] { "General", "Appearance", "Categories", "Library", "Shortcuts", "Network" };
                Require(Find<RadioButton>(surface, "GeneralTab").IsChecked == true, "Settings did not start on the general page.");
                Require(applied.Count == 0 && saved.Count == 0, "Opening settings applied a feature or saved a toggle.");
                foreach (var page in pages)
                {
                    Find<RadioButton>(surface, page + "Tab").IsChecked = true; Pump();
                    foreach (var candidate in pages)
                        Require(Find<StackPanel>(surface, candidate + "Section").Visibility ==
                            (candidate == page ? Visibility.Visible : Visibility.Collapsed), "Settings navigation displayed the wrong section.");
                    Capture(surface, 960, 600, Path.Combine(output, "settings-" + page.ToLowerInvariant() + ".png"));
                    Capture(surface, 640, 480, Path.Combine(output, "settings-" + page.ToLowerInvariant() + "-compact.png"));
                    var navigation = Find<ScrollViewer>(surface, "SettingsNavigationScroller");
                    Require(navigation.ActualWidth > 0 && navigation.ActualHeight > 0 && navigation.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
                        "Compact settings navigation did not retain its independent scrollbar.");
                }
                Find<RadioButton>(surface, "GeneralTab").IsChecked = true; Pump();
                Capture(surface, 480, 600, Path.Combine(output, "settings-general-narrow.png"));
                Require(!Descendants<FrameworkElement>(surface).Any(element => element.Name is "AuxiliaryFeaturesCard" or "ScreenFlipEnabledToggle" or "ScreenLockEnabledToggle"),
                    "General settings still duplicate the unified widget feature switches.");
                model.CloseSettings(); Require(model.OpenWidgetLibrary(), "Widget management could not open after settings closed."); Pump();
                Require(Equals(ById<Button>(surface, "WidgetToggleScreenFlip").Content, "关闭") &&
                    Equals(ById<Button>(surface, "WidgetToggleScreenLock").Content, "关闭") &&
                    ById<Button>(surface, "WidgetToggleScreenFlip").IsEnabled && ById<Button>(surface, "WidgetToggleScreenLock").IsEnabled,
                    "Unified feature switches did not present their default persisted state.");
                Capture(surface, 960, 600, Path.Combine(output, "settings-widget-features.png"));
                Capture(surface, 640, 480, Path.Combine(output, "settings-widget-features-compact.png"));
                Toggle(surface, "WidgetToggleScreenFlip");
                Require(model.ScreenFlipEnabled == false && model.ScreenLockEnabled &&
                    Equals(ById<Button>(surface, "WidgetToggleScreenFlip").Content, "启用") && Equals(ById<Button>(surface, "WidgetToggleScreenLock").Content, "关闭") &&
                    applied.SequenceEqual(new[] { (AuxiliaryFeature.ScreenFlip, false) }) && saved.SequenceEqual(applied),
                    "Closing screen flip changed the lock switch or did not save its own field.");
                Toggle(surface, "WidgetToggleScreenLock");
                Require(!model.ScreenFlipEnabled && !model.ScreenLockEnabled && applied.Last() == (AuxiliaryFeature.ScreenLock, false),
                    "Closing screen lock changed the independent flip state.");

                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Toggle(surface, "WidgetToggleScreenFlip");
                Require(model.IsSavingAuxiliaryFeatures && !ById<Button>(surface, "WidgetToggleScreenFlip").IsEnabled &&
                    !ById<Button>(surface, "WidgetToggleScreenLock").IsEnabled,
                    "A pending feature save did not suspend both switches.");
                Require(model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == 'A' && model.IsWidgetLibraryOpen,
                    "A feature save replaced the original search or closed widget management.");
                pending.SetResult(); Until(() => !model.IsSavingAuxiliaryFeatures); pending = null;
                Require(model.ScreenFlipEnabled && !model.ScreenLockEnabled &&
                    Equals(ById<Button>(surface, "WidgetToggleScreenFlip").Content, "关闭") &&
                    Equals(ById<Button>(surface, "WidgetToggleScreenLock").Content, "启用") && ById<Button>(surface, "WidgetToggleScreenFlip").IsEnabled,
                    "Completed save did not restore the independent switch bindings.");

                model.SaveAuxiliaryFeature = (_, _) => Task.FromException(new IOException("fixture save failure"));
                Toggle(surface, "WidgetToggleScreenFlip");
                Require(model.ScreenFlipEnabled && Equals(ById<Button>(surface, "WidgetToggleScreenFlip").Content, "关闭") &&
                    !model.ScreenLockEnabled && model.AuxiliaryFeatureStatus.Contains("恢复"),
                    "Save failure did not restore the actual switch or report its rollback.");
                model.SaveAuxiliaryFeature = (_, _) => Task.CompletedTask;
                var count = applied.Count;
                window.ScreenLocked = () => true;
                Toggle(surface, "WidgetToggleScreenLock");
                Require(!model.ScreenLockEnabled && Equals(ById<Button>(surface, "WidgetToggleScreenLock").Content, "启用") && applied.Count == count,
                    "A locked UI request applied a feature state or left the switch checked.");
                window.ScreenLocked = () => false;

                model.CloseWidgetLibrary(); Pump();
                Require(model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == 'A', "Closing widget management lost the original search.");
                model.Back(); model.Expand("create"); model.OpenSettings(); Pump();
                Find<RadioButton>(surface, "LibraryTab").IsChecked = true; Pump();
                model.CloseSettings(); Pump();
                Require(model.Session.Stage == LauncherStage.Category && model.Session.ActiveCategoryId == "create",
                    "Library settings navigation changed the active category.");
            }
            finally { window.Quit(); }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: six settings pages and compact navigation, unified widget feature switches without duplicate general controls, queued save suspension, rollback and preserved scene; no real flip, lock, launch or system settings.");
    }

    private static void Toggle(FrameworkElement surface, string id)
    {
        ById<Button>(surface, id).BringIntoView();
        Pump(); surface.UpdateLayout();
        ById<Button>(surface, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        surface.Width = width; surface.Height = height;
        surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout(); Pump(); surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(surface);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement => Descendants<T>(root).Single(element => element.Name == name);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T element) yield return element;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
    }
    private static void Until(Func<bool> predicate)
    { var end = DateTime.UtcNow.AddSeconds(5); while (!predicate() && DateTime.UtcNow < end) { Pump(); Thread.Sleep(1); } Require(predicate(), "Feature save fixture did not finish."); Pump(); }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Settings checks must not move the pointer."); }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Settings checks must not launch applications."); }
}
