using System.ComponentModel;
using System.Windows.Threading;
using Microsoft.Win32;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.App.Plugins;

/// <summary>Manages desktop/floating windows for enabled external plugins.</summary>
public sealed class ExternalPluginDesktopHost : IDisposable
{
    private readonly ExternalPluginController _controller;
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, IWidgetDesktopSurface> _createWindow;
    private readonly Dictionary<string, IWidgetDesktopSurface> _windows = new(StringComparer.Ordinal);
    private readonly bool _subscribeDisplayChanges;
    private readonly DispatcherTimer? _recovery;
    private bool _suppressed = true;
    private bool _started;
    private bool _disposed;
    private string? _reportedError;
    private long _failureRevision;

    public ExternalPluginDesktopHost(
        ExternalPluginController controller,
        IExternalPluginRuntime runtime,
        ISecretProtector? secrets = null)
        : this(controller, CreateWindowFactory(controller, runtime, secrets), subscribeDisplayChanges: true) { }

    internal ExternalPluginDesktopHost(
        ExternalPluginController controller,
        Func<string, IWidgetDesktopSurface> createWindow,
        bool subscribeDisplayChanges = false)
    {
        _controller = controller;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _createWindow = createWindow;
        _subscribeDisplayChanges = subscribeDisplayChanges;
        if (subscribeDisplayChanges)
        {
            _recovery = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _recovery.Tick += (_, _) => RecoverWindows();
        }
    }

    private static Func<string, IWidgetDesktopSurface> CreateWindowFactory(
        ExternalPluginController controller,
        IExternalPluginRuntime runtime,
        ISecretProtector? secrets)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var platform = new WindowsWidgetDesktopPlatform(action => dispatcher.BeginInvoke(action));
        return pluginId => new ExternalPluginWidgetWindow(controller, runtime, pluginId, secrets, desktopPlatform: platform);
    }

    public event Action<string>? Failed;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _controller.Changed += ControllerChanged;
        if (_subscribeDisplayChanges) SystemEvents.DisplaySettingsChanged += DisplayChanged;
        _recovery?.Start();
        Refresh();
    }

    public void SetSuppressed(bool suppressed)
    {
        if (_disposed) return;
        _suppressed = suppressed;
        Refresh();
    }

    private void ControllerChanged(object? sender, EventArgs e)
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
            ReportFailure("外部插件窗口未能显示：" + exception.Message);
        }
    }

    private void RefreshWindows()
    {
        var installed = _controller.Installed.ToDictionary(p => p.Manifest.Id, StringComparer.Ordinal);
        foreach (var id in _windows.Keys.Where(id => !installed.ContainsKey(id) || _windows[id].IsClosed).ToArray())
        {
            _windows[id].Dispose();
            _windows.Remove(id);
        }
        foreach (var plugin in installed.Values)
        {
            var id = plugin.Manifest.Id;
            var enabled = _controller.IsEnabled(id);
            if (!_windows.TryGetValue(id, out var window))
            {
                if (_suppressed || !enabled || _controller.IsSaving) continue;
                window = _createWindow(id);
                if (window is ExternalPluginWidgetWindow external) external.PresentationFailed += ReportFailure;
                _windows.Add(id, window);
            }
            if (_suppressed || !enabled)
            {
                if (window.IsVisible) window.Hide();
            }
            else
            {
                window.Refresh();
                if (!window.IsVisible && !_controller.IsSaving) window.Show();
            }
        }
    }

    private void DisplayChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(new Action(() =>
    {
        if (_disposed) return;
        try { foreach (var window in _windows.Values) window.RecheckPosition(); }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or ArgumentException)
        { ReportFailure("外部插件位置未能调整：" + exception.Message); }
    }));

    private void RecoverWindows()
    {
        if (_disposed || !_started || _suppressed || _controller.IsSaving) return;
        var missingEnabled = _controller.Installed.Any(p =>
            _controller.IsEnabled(p.Manifest.Id) &&
            (!_windows.TryGetValue(p.Manifest.Id, out var window) || !window.IsVisible));
        if (_windows.Values.Any(w => w.IsClosed) || missingEnabled) Refresh();
        foreach (var window in _windows.Values.Where(w => w.IsVisible)) window.RetryDesktopInput();
    }

    private void ReportFailure(string message)
    {
        _failureRevision++;
        if (message == _reportedError) return;
        _reportedError = message;
        _dispatcher.BeginInvoke(new Action(() => { if (!_disposed && _reportedError == message) Failed?.Invoke(message); }));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recovery?.Stop();
        _controller.Changed -= ControllerChanged;
        if (_subscribeDisplayChanges) SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        foreach (var window in _windows.Values) window.Dispose();
        _windows.Clear();
    }
}

/// <summary>
/// Zero-overhead lazy host for external plugins: allocates neither the plugin runtime
/// nor any desktop host while zero external plugins are enabled, and disposes immediately
/// as soon as the last external plugin is turned off or uninstalled.
/// </summary>
public sealed class LazyExternalPluginRuntime : IDisposable
{
    private readonly ExternalPluginController _controller;
    private readonly Func<(ExternalPluginDesktopHost Host, IDisposable? OwnedResources)> _factory;
    private readonly Action<string> _onFailed;
    private ExternalPluginDesktopHost? _host;
    private IDisposable? _ownedResources;
    private bool _suppressed = true;
    private bool _started;
    private bool _disposed;

    public LazyExternalPluginRuntime(
        ExternalPluginController controller,
        Func<(ExternalPluginDesktopHost Host, IDisposable? OwnedResources)> factory,
        Action<string> onFailed)
    {
        _controller = controller;
        _factory = factory;
        _onFailed = onFailed;
    }

    public bool IsMaterialized => _host is not null;

    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;
        Synchronize();
    }

    public void SetSuppressed(bool suppressed)
    {
        if (_disposed) return;
        _suppressed = suppressed;
        _host?.SetSuppressed(suppressed);
    }

    public void Synchronize()
    {
        if (_disposed || !_started) return;
        if (_controller.HasEnabledPlugins)
        {
            EnsureMaterialized();
            _host?.SetSuppressed(_suppressed);
        }
        else
        {
            ReleaseHost();
        }
    }

    private void EnsureMaterialized()
    {
        if (_host is not null || _disposed) return;
        var (host, owned) = _factory();
        _host = host;
        _ownedResources = owned;
        _host.Failed += _onFailed;
        _host.SetSuppressed(_suppressed);
        _host.Start();
    }

    private void ReleaseHost()
    {
        var host = _host;
        var owned = _ownedResources;
        _host = null;
        _ownedResources = null;
        if (host is not null)
        {
            host.Failed -= _onFailed;
            host.Dispose();
        }
        owned?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _started = false;
        ReleaseHost();
    }
}
