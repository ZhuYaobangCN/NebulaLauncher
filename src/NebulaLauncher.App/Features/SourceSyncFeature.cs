using System.Windows.Threading;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Features;

/// <summary>Coalesces source notifications and waits until a refresh will not interrupt editing.</summary>
internal sealed class SourceSyncFeature : IDisposable
{
    private readonly IApplicationSourceMonitor _monitor;
    private readonly Dispatcher _dispatcher;
    private readonly Func<Task<bool>> _refresh;
    private readonly Action<string> _report;
    private readonly DispatcherTimer _timer;
    private readonly Func<DateTime> _now;
    private DateTime _retryAt;
    private int _failures;
    private IReadOnlyList<ApplicationSource> _sources = [];
    private bool _enabled, _pending, _running, _disposed, _suspended;

    internal void SuspendForExit(bool suspended)
    {
        if (_disposed) return;
        _suspended = suspended;
        if (suspended) _timer.Stop();
        else if (_enabled && _pending) _timer.Start();
    }

    internal SourceSyncFeature(IApplicationSourceMonitor monitor, Dispatcher dispatcher, Func<Task<bool>> refresh, Action<string> report,
        Func<DateTime>? now = null)
    {
        _monitor = monitor; _dispatcher = dispatcher; _refresh = refresh; _report = report;
        _now = now ?? (() => DateTime.UtcNow);
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, Tick, dispatcher);
        _timer.Stop(); _monitor.Changed += Changed;
    }

    internal void Configure(IReadOnlyList<ApplicationSource> sources, bool enabled)
    {
        if (_disposed) return;
        _sources = sources; _enabled = enabled; _pending = false; _timer.Stop();
        _retryAt = default; _failures = 0;
        var warnings = _monitor.Configure(sources, enabled);
        _report(!enabled ? "自动同步关闭；可手动刷新来源。" : warnings.Count == 0
            ? "自动同步已开启；目录变化后更新，整理与设置期间稍后同步。"
            : "自动同步已开启；部分来源暂不可监测：" + string.Join("；", warnings));
    }

    private void Changed(object? sender, SourceChangeEventArgs e)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed || !_enabled || e.Generation != _monitor.Generation) return;
            if (e.RequiresFullRescan)
            {
                var warnings = _monitor.Configure(_sources, true);
                if (warnings.Count > 0) _report("来源监测需重试；本轮重新扫描：" + string.Join("；", warnings));
            }
            _pending = true;
            if (!_suspended) _timer.Start();
        }));
    }

    private async void Tick(object? sender, EventArgs e) => await FlushPendingAsync();

    internal async Task FlushPendingAsync()
    {
        if (_disposed || _suspended || !_enabled || !_pending || _running || _now() < _retryAt) return;
        var generation = _monitor.Generation;
        _pending = false; _running = true;
        try
        {
            var accepted = await _refresh();
            if (!accepted && !_disposed && _enabled && generation == _monitor.Generation) _pending = true;
            if (accepted) { _failures = 0; _retryAt = default; }
        }
        catch (Exception exception)
        {
            if (!_disposed && _enabled && generation == _monitor.Generation)
            {
                _pending = true;
                _retryAt = _now().AddSeconds(Math.Min(30, 5 * Math.Pow(2, Math.Min(_failures++, 3))));
                _report("自动同步未完成，将稍后重试；也可手动刷新：" + exception.Message);
            }
        }
        finally
        {
            _running = false;
            if (_disposed || _suspended || !_enabled || !_pending) _timer.Stop(); else _timer.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _pending = false; _timer.Stop(); _timer.Tick -= Tick;
        _monitor.Changed -= Changed; _monitor.Dispose();
    }
}
