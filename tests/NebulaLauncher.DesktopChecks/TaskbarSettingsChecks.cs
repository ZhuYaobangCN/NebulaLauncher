using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class TaskbarSettingsChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var service = new Fixture();
            var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true) { TaskbarPinning = service };
            var window = new NebulaLauncher.App.MainWindow(model, new NeverMove(), false);
            var selectedEntries = new List<string>();
            window.SelectTaskbarEntryAction = selectedEntries.Add;
            try
            {
                model.Open(); model.SearchInitial('A'); model.OpenSettings();
                ((RadioButton)window.FindName("GeneralTab")).IsChecked = true;
                CaptureCard(window, 960, 600, Path.Combine(output, "taskbar-settings.png"));
                var pin = Find<Button>(window.SnapshotSurface, "PinTaskbarButton");
                Require(pin.IsEnabled && service.Requests == 0, "Merely opening taskbar settings requested a pin.");
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Require(service.Requests == 1 && model.TaskbarPinStatus.Contains("取消") && selectedEntries.Count == 0 && model.IsSettingsOpen,
                    "Declining confirmation opened Explorer or lost the settings context.");
                Find<Button>(window.SnapshotSurface, "ManualTaskbarButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Require(selectedEntries.SequenceEqual(new[] { @"D:\Fixture\Nebula.lnk" }) && service.ManualRequests == 1 && model.IsSettingsOpen,
                    "Explicit manual pinning did not select the independent shortcut or preserve settings.");
                Require(model.Session.Stage == LauncherStage.Search && model.Session.SearchInitial == 'A', "Preparing the entry destroyed the original search.");
                CaptureCard(window, 640, 480, Path.Combine(output, "taskbar-settings-compact.png"));

                window.Topmost = true;
                window.SelectTaskbarEntryAction = _ => { model.CloseSettings(); model.OpenSettings(); };
                Find<Button>(window.SnapshotSurface, "ManualTaskbarButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Require(window.Topmost && model.IsSettingsOpen, "Old Explorer completion changed a newly opened editor.");

                service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Require(model.IsSavingLayout, "Pending pin operation did not suspend settings mutations.");
                Require(!window.Topmost, "Pending Windows confirmation remained behind the topmost overlay.");
                model.Hide(); Require(service.Token.IsCancellationRequested, "Hiding did not cancel the pin request.");
                service.Pending.SetResult(new(TaskbarPinState.Pinned, "late result"));
                Until(() => !model.IsSavingLayout);
                Require(!model.IsSettingsOpen && model.Session.Stage == LauncherStage.Hidden && model.TaskbarPinStatus != "late result",
                    "Late pin response reopened or changed the hidden editor.");
                window.ScreenLocked = () => true;
                window.ActivateExistingOverlay();
                Require(!window.IsVisible && model.Session.Stage == LauncherStage.Hidden, "External activation reopened a locked launcher.");
                window.ScreenLocked = () => false;
                model.Open(); model.OpenSettings();
                service.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                window.Quit();
                Require(service.Token.IsCancellationRequested, "Quitting did not cancel the Windows pin request.");
                service.Pending.SetResult(new(TaskbarPinState.Pinned, "late exit result"));
                Until(() => !model.IsSavingLayout);
                Require(!model.IsSettingsOpen && model.TaskbarPinStatus != "late exit result", "Exit accepted a late pin result.");
            }
            finally { window.Quit(); }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: taskbar settings explicit requests, decline/manual separation, compact UI, hidden editor cancellation and lock guard; pinning and Explorer use fixtures only.");
    }

    private static void CaptureCard(NebulaLauncher.App.MainWindow window, int width, int height, string path)
    {
        var surface = window.SnapshotSurface; surface.Width = width; surface.Height = height;
        surface.Measure(new(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout();
        Find<Border>(surface, "TaskbarCard").BringIntoView(); Pump(); surface.UpdateLayout();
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
    { var end = DateTime.UtcNow.AddSeconds(5); while (!predicate() && DateTime.UtcNow < end) { Pump(); Thread.Sleep(1); } Require(predicate(), "Taskbar fixture did not finish."); Pump(); }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class NeverMove : IPointerController { public bool MoveTo(int x, int y) => throw new InvalidOperationException("Taskbar checks must not move the pointer."); }
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Taskbar checks must not launch applications."); }
    private sealed class Fixture : ITaskbarPinning
    {
        public int Requests, ManualRequests;
        public CancellationToken Token;
        public TaskCompletionSource<TaskbarPinResult>? Pending;
        public Task<TaskbarPinResult> GetStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(new TaskbarPinResult(TaskbarPinState.Ready, "可请求 Windows 确认。"));
        public Task<TaskbarPinResult> RequestPinAsync(CancellationToken cancellationToken = default)
        { Requests++; Token = cancellationToken; return Pending?.Task ?? Task.FromResult(new TaskbarPinResult(TaskbarPinState.Declined, "Windows 确认已取消。")); }
        public Task<TaskbarPinResult> CreateManualEntryAsync(CancellationToken cancellationToken = default)
        { ManualRequests++; return Task.FromResult(new TaskbarPinResult(TaskbarPinState.ManualRequired, "右键入口固定到任务栏。", @"D:\Fixture\Nebula.lnk")); }
    }
}
