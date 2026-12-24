using System.Windows.Threading;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.App.Widgets;

/// <summary>At most one native sample in flight. Visibility generations discard stale completions.</summary>
internal sealed class SystemStatusWidgetPolling : IDisposable
{
    private readonly ISystemStatusSource _source;
    private readonly Action<SystemStatusSnapshot, string?> _publish;
    private readonly Dispatcher _dispatcher;
    private long _generation;
    private bool _active;
    private bool _disposed;
    private bool _reset = true;
    internal bool IsSampling { get; private set; }

    internal SystemStatusWidgetPolling(ISystemStatusSource source, Action<SystemStatusSnapshot, string?> publish)
    { _source = source; _publish = publish; _dispatcher = Dispatcher.CurrentDispatcher; }

    internal void SetActive(bool active)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _active == active) return;
        _active = active; _generation++; _reset = true;
        if (active) _ = PollAsync();
    }

    internal async Task PollAsync()
    {
        _dispatcher.VerifyAccess();
        if (_disposed || !_active || IsSampling) return;
        IsSampling = true;
        var generation = _generation; var reset = _reset; _reset = false;
        try
        {
            var snapshot = await Task.Run(() => { if (reset) _source.Reset(); return _source.Sample(); });
            if (!_disposed && _active && generation == _generation) _publish(snapshot, null);
        }
        catch (Exception exception)
        {
            _reset = true;
            if (!_disposed && _active && generation == _generation)
                _publish(SystemStatusSnapshot.Empty, "暂时无法读取系统状态：" + exception.Message);
        }
        finally
        {
            IsSampling = false;
            // A hide/show while sampling waits for that read before resetting the baseline.
            if (!_disposed && _active && generation != _generation) _ = PollAsync();
        }
    }

    public void Dispose()
    { _dispatcher.VerifyAccess(); _disposed = true; _active = false; _generation++; }
}
