using System.ComponentModel;
using System.Windows.Threading;
using Microsoft.Win32;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.App.Widgets;

internal interface IWidgetDesktopSurface : IDisposable
{
    bool IsVisible { get; }
    bool IsClosed => false;
    void Show();
    void Hide();
    void Refresh();
    void RecheckPosition();
    void RetryDesktopInput() { }
    void Reveal() { if (!IsVisible) Show(); }
}

public sealed class WidgetDesktopHost : IDisposable
{
    private readonly DesktopWidgetController _controller;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, IWidgetDesktopSurface> _windows = [];
    private readonly Func<string, IWidgetDesktopSurface> _createWindow;
    private readonly bool _subscribeDisplayChanges;
    private bool _suppressed = true;
    private bool _started;
    private bool _disposed;
    private string? _reportedError;
    private long _failureRevision;
    private readonly DispatcherTimer? _desktopRecovery;

    public WidgetDesktopHost(DesktopWidgetController controller,
        ISystemStatusSource? systemStatusSource = null, ISystemStatusScriptEngine? systemStatusScript = null,
        Func<IAudioSpectrumSource>? audioSpectrumSourceFactory = null, IAudioSpectrumScriptEngine? audioSpectrumScript = null,
        IAiUsageSource? aiUsageSource = null, IAiUsageScriptEngine? aiUsageScript = null, ISecretProtector? secretProtector = null)
        : this(controller, CreateWindowFactory(controller, systemStatusSource, systemStatusScript,
            audioSpectrumSourceFactory, audioSpectrumScript, aiUsageSource, aiUsageScript, secretProtector), true) { }

    private static Func<string, IWidgetDesktopSurface> CreateWindowFactory(DesktopWidgetController controller,
        ISystemStatusSource? statusSource, ISystemStatusScriptEngine? statusScript,
        Func<IAudioSpectrumSource>? spectrumFactory, IAudioSpectrumScriptEngine? spectrumScript,
        IAiUsageSource? aiUsageSource, IAiUsageScriptEngine? aiUsageScript, ISecretProtector? secretProtector)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var platform = new WindowsWidgetDesktopPlatform(action => dispatcher.BeginInvoke(action));
        return id =>
        {
            var source = controller.Items.FirstOrDefault(item => item.Id == id)?.Kind == DesktopWidgetKind.AudioSpectrum
                ? (spectrumFactory ?? (() => new WindowsAudioSpectrumSource()))() : null;
            try { return new DesktopWidgetWindow(controller, id, systemStatusSource: statusSource,
                systemStatusScript: statusScript, desktopPlatform: platform, audioSpectrumSource: source,
                audioSpectrumScript: spectrumScript, aiUsageSource: aiUsageSource, aiUsageScript: aiUsageScript,
                secretProtector: secretProtector); }
            catch { source?.Dispose(); throw; }
        };
    }

    internal WidgetDesktopHost(DesktopWidgetController controller,
        Func<string, IWidgetDesktopSurface> createWindow, bool subscribeDisplayChanges = false)
    {
        _controller = controller;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _createWindow = createWindow;
        _subscribeDisplayChanges = subscribeDisplayChanges;
        if (subscribeDisplayChanges)
        {
            _desktopRecovery = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _desktopRecovery.Tick += RecoverClosedWindows;
        }
    }

    public event Action<string>? Failed;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _controller.Changed += Changed;
        if (_subscribeDisplayChanges) SystemEvents.DisplaySettingsChanged += DisplayChanged;
        _desktopRecovery?.Start();
        Refresh();
    }

    public void SetSuppressed(bool suppressed)
    {
        if (_disposed) return;
        _suppressed = suppressed;
        Refresh();
    }

    public void Reveal(DesktopWidgetKind kind)
    {
        if (_disposed || !_started || _suppressed || _controller.IsSaving || _controller.ModuleItem(kind) is not { IsVisible: true } item) return;
        Refresh();
        if (_windows.TryGetValue(item.Id, out var window)) window.Reveal();
    }

    private void Changed(object? sender, EventArgs e)
    {
        if (_dispatcher.CheckAccess()) Refresh();
        else _dispatcher.BeginInvoke(new Action(Refresh));
    }

    private void Refresh()
    {
        if (_disposed || !_started) return;
        try
        {
            var revision = _failureRevision;
            RefreshWindows();
            if (revision == _failureRevision) _reportedError = null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or ArgumentException)
        {
            ReportFailure("小组件窗口未能显示：" + exception.Message);
        }
    }

    private void RefreshWindows()
    {
        var items = Enum.GetValues<DesktopWidgetKind>().Select(_controller.ModuleItem)
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => item!).DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        foreach (var id in _windows.Keys.Where(id => !items.ContainsKey(id) || _windows[id].IsClosed).ToArray())
        { _windows[id].Dispose(); _windows.Remove(id); }
        foreach (var item in items.Values)
        {
            if (!_windows.TryGetValue(item.Id, out var window))
            {
                if (_suppressed || !item.IsVisible || _controller.IsSaving) continue;
                window = _createWindow(item.Id);
                if (window is DesktopWidgetWindow desktop) desktop.PresentationFailed += ReportFailure;
                _windows.Add(item.Id, window);
            }
            if (_suppressed || !item.IsVisible) { if (window.IsVisible) window.Hide(); }
            else
            {
                window.Refresh();
                // Changed also fires before persistence, while Items still contains the old
                // enabled value. Do not retry display before a pending close can commit.
                if (!window.IsVisible && !_controller.IsSaving) window.Show();
            }
        }
    }

    private void DisplayChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(new Action(() =>
    {
        if (_disposed) return;
        try { foreach (var window in _windows.Values) window.RecheckPosition(); }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or ArgumentException)
        { ReportFailure("小组件位置未能调整：" + exception.Message); }
    }));

    private void RecoverClosedWindows(object? sender, EventArgs e) => RecoverDesktopWindows();

    internal void RecoverDesktopWindows()
    {
        if (_disposed || !_started || _suppressed || _controller.IsSaving) return;
        // First construction or Show can fail before a projection exists. Such a window is
        // hidden, not closed; retry only the modules the user still wants to display.
        var missingEnabledSurface = Enum.GetValues<DesktopWidgetKind>().Select(_controller.ModuleItem)
            .Any(item => item is { IsVisible: true } && !string.IsNullOrWhiteSpace(item.Id) &&
                (!_windows.TryGetValue(item.Id, out var window) || !window.IsVisible));
        if (_windows.Values.Any(window => window.IsClosed) || missingEnabledSurface) Refresh();
        foreach (var window in _windows.Values.Where(window => window.IsVisible)) window.RetryDesktopInput();
    }

    private void ReportFailure(string message)
    {
        _failureRevision++;
        if (message == _reportedError) return;
        _reportedError = message;
        // Notification belongs to the UI dispatcher, outside the controller's save event.
        _dispatcher.BeginInvoke(new Action(() => { if (!_disposed && _reportedError == message) Failed?.Invoke(message); }));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _desktopRecovery?.Stop();
        if (_desktopRecovery is not null) _desktopRecovery.Tick -= RecoverClosedWindows;
        _controller.Changed -= Changed;
        if (_subscribeDisplayChanges) SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        foreach (var window in _windows.Values) window.Dispose();
        _windows.Clear();
    }
}
