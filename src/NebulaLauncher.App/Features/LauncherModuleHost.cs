using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Input;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Input;
using NebulaLauncher.Infrastructure.Windows.Network;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.App.Features;

/// <summary>
/// Defers allocating MoonSharp's Lua script runtime until a desktop widget actually executes.
/// </summary>
public sealed class LazyWidgetScriptEngine :
    IWidgetScriptEngine,
    ISystemStatusScriptEngine,
    IAudioSpectrumScriptEngine,
    IAiUsageScriptEngine
{
    private readonly Lazy<LuaWidgetScriptEngine> _inner = new(() => new LuaWidgetScriptEngine());

    public bool IsMaterialized => _inner.IsValueCreated;

    public WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today) =>
        _inner.Value.Render(widget, now, today);

    public DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now) =>
        _inner.Value.Apply(widget, action, now);

    public SystemStatusDisplay RenderSystemStatus(SystemStatusSnapshot snapshot) =>
        _inner.Value.RenderSystemStatus(snapshot);

    public string RenderNetworkScale(double bytesPerSecond) =>
        _inner.Value.RenderNetworkScale(bytesPerSecond);

    public AudioSpectrumDisplay RenderSpectrum(IReadOnlyList<double> magnitudes, IReadOnlyList<double> previousBars, double elapsedSeconds) =>
        _inner.Value.RenderSpectrum(magnitudes, previousBars, elapsedSeconds);

    public AiUsageDisplay RenderAiUsage(AiUsageSnapshot snapshot, DateTimeOffset nowUtc) =>
        _inner.Value.RenderAiUsage(snapshot, nowUtc);
}

/// <summary>
/// Lazily constructs and disposes the Clash / Mihomo network environment based on user assembly state.
/// When disabled, no HTTP client or network adapter instance is retained.
/// </summary>
public sealed class LazyNetworkEnvironment : INetworkEnvironment, IDisposable
{
    private readonly Func<INetworkEnvironment> _factory;
    private readonly object _gate = new();
    private INetworkEnvironment? _inner;
    private bool _enabled;
    private bool _disposed;

    public LazyNetworkEnvironment(Func<INetworkEnvironment> factory, bool initialEnabled)
    {
        _factory = factory;
        _enabled = initialEnabled;
    }

    public bool IsEnabled
    {
        get { lock (_gate) return _enabled; }
    }

    public bool IsMaterialized
    {
        get { lock (_gate) return _inner is not null; }
    }

    public void SetEnabled(bool enabled)
    {
        INetworkEnvironment? toDispose = null;
        lock (_gate)
        {
            if (_disposed || _enabled == enabled) return;
            _enabled = enabled;
            if (!enabled && _inner is not null)
            {
                toDispose = _inner;
                _inner = null;
            }
        }
        (toDispose as IDisposable)?.Dispose();
    }

    public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings connection, CancellationToken cancellationToken)
    {
        var active = GetOrCreateActive();
        if (active is null)
            return Task.FromResult(new NetworkEnvironmentState(null, null, null, [], "网络环境组件未装配，可在“组件装配”中按需启用。"));
        return active.ReadAsync(connection, cancellationToken);
    }

    public Task SelectAsync(MihomoConnectionSettings connection, string group, string selection, CancellationToken cancellationToken)
    {
        var active = GetOrCreateActive()
            ?? throw new InvalidOperationException("网络环境组件未装配，请在“组件装配”中启用后再操作。");
        return active.SelectAsync(connection, group, selection, cancellationToken);
    }

    private INetworkEnvironment? GetOrCreateActive()
    {
        lock (_gate)
        {
            if (_disposed || !_enabled) return null;
            return _inner ??= _factory();
        }
    }

    public void Dispose()
    {
        INetworkEnvironment? toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _enabled = false;
            toDispose = _inner;
            _inner = null;
        }
        (toDispose as IDisposable)?.Dispose();
    }
}

/// <summary>
/// Manages foreground-window WinEventHook monitoring on demand so disabling the per-app IME
/// component unhooks immediately and leaves zero background window tracking active.
/// </summary>
public sealed class ForegroundInputModule : IDisposable
{
    private readonly IInputMethodController _inputMethods;
    private readonly Dispatcher _dispatcher;
    private readonly Func<bool> _isActiveContext;
    private readonly Action<string> _reportError;
    private readonly Func<IForegroundApplicationMonitor> _monitorFactory;
    private ApplicationInputService? _service;
    private IForegroundApplicationMonitor? _monitor;
    private IReadOnlyList<ApplicationInputBinding> _bindings = [];
    private bool _enabled;
    private bool _suspended;
    private bool _disposed;

    public ForegroundInputModule(
        IInputMethodController inputMethods,
        Dispatcher dispatcher,
        Func<bool> isActiveContext,
        Action<string> reportError,
        Func<IForegroundApplicationMonitor>? monitorFactory = null)
    {
        _inputMethods = inputMethods;
        _dispatcher = dispatcher;
        _isActiveContext = isActiveContext;
        _reportError = reportError;
        _monitorFactory = monitorFactory ?? (() => new WindowsForegroundMonitor());
    }

    public bool IsEnabled => _enabled;
    public bool IsRunning => _monitor is not null;

    public bool TrySetEnabled(bool enabled, out string? error)
    {
        error = null;
        if (_disposed) { error = "输入法模块已停止。"; return false; }
        if (_enabled == enabled) return true;
        if (!enabled)
        {
            StopMonitor();
            _enabled = false;
            return true;
        }

        try
        {
            StartMonitor();
            _enabled = true;
            ApplyCurrent();
            return true;
        }
        catch (Exception exception)
        {
            StopMonitor();
            _enabled = false;
            error = "无法启动前台输入法监听：" + exception.Message;
            return false;
        }
    }

    public void SetBindings(IReadOnlyList<ApplicationInputBinding> bindings)
    {
        _bindings = bindings;
        _service?.SetBindings(bindings);
        if (_enabled) ApplyCurrent();
    }

    public void Suspend(bool suspended)
    {
        _suspended = suspended;
        _service?.Suspend(suspended);
        if (_enabled && !suspended) ApplyCurrent();
    }

    public void LeavingLauncher()
    {
        if (!_enabled) return;
        _service?.LeavingLauncher();
        _dispatcher.BeginInvoke(new Action(ApplyCurrent));
    }

    public void ApplyCurrent()
    {
        if (_disposed || !_enabled || _suspended || _monitor is null || _service is null) return;
        if (!_isActiveContext()) return;
        if (_monitor.Current is { } current) _service.Enter(current);
    }

    private void StartMonitor()
    {
        if (_monitor is not null) return;
        var service = new ApplicationInputService(_inputMethods);
        service.SetBindings(_bindings);
        service.Suspend(_suspended);
        service.Failed += _reportError;
        var monitor = _monitorFactory();
        monitor.Changed += foreground => _dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_disposed && _enabled && ReferenceEquals(_monitor, monitor) &&
                monitor.Current?.WindowToken == foreground.WindowToken)
                ApplyCurrent();
        }));
        try
        {
            monitor.Start();
            _service = service;
            _monitor = monitor;
        }
        catch
        {
            monitor.Dispose();
            throw;
        }
    }

    private void StopMonitor()
    {
        var monitor = _monitor;
        _monitor = null;
        _service = null;
        monitor?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        StopMonitor();
    }
}

/// <summary>
/// Lazily constructs WidgetDesktopHost and background data sources (system status / AI usage) only while at
/// least one desktop widget is enabled; disposes them immediately when all desktop widgets are turned off.
/// </summary>
public sealed class LazyDesktopWidgetRuntime : IDisposable
{
    private readonly DesktopWidgetController _controller;
    private readonly Func<(WidgetDesktopHost Host, IDisposable? OwnedResources)> _factory;
    private readonly Action<string> _onFailed;
    private WidgetDesktopHost? _host;
    private IDisposable? _ownedResources;
    private bool _suppressed = true;
    private bool _started;
    private bool _disposed;

    public LazyDesktopWidgetRuntime(
        DesktopWidgetController controller,
        Func<(WidgetDesktopHost Host, IDisposable? OwnedResources)> factory,
        Action<string> onFailed)
    {
        _controller = controller;
        _factory = factory;
        _onFailed = onFailed;
    }

    public bool IsMaterialized => _host is not null;
    public bool HasEnabledDesktopWidgets => Enum.GetValues<DesktopWidgetKind>()
        .Any(kind => _controller.ModuleItem(kind)?.IsVisible == true);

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

    public void Reveal(DesktopWidgetKind kind)
    {
        if (_disposed || !_started || !HasEnabledDesktopWidgets) return;
        EnsureMaterialized();
        _host?.Reveal(kind);
    }

    public void Synchronize()
    {
        if (_disposed || !_started) return;
        if (HasEnabledDesktopWidgets)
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
        var (host, resources) = _factory();
        _host = host;
        _ownedResources = resources;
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
