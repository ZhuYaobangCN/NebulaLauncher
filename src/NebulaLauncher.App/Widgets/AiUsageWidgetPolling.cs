using System.Windows.Threading;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.Widgets;

/// <summary>Single-flight periodic poller for AI usage. Visibility and settings generations cancel and discard stale reads.</summary>
internal sealed class AiUsageWidgetPolling : IDisposable
{
    private readonly IAiUsageSource _source;
    private readonly Func<AiUsageWidgetSettings> _settings;
    private readonly Action<AiUsageSnapshot, string?> _publish;
    private readonly Dispatcher _dispatcher;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _cancellation;
    private AiUsageWidgetSettings? _lastSettings;
    private AiUsageWidgetSettings? _inFlightSettings;
    private DateTimeOffset? _lastCompletedUtc;
    private long _generation;
    private bool _active;
    private bool _disposed;
    internal bool IsPolling { get; private set; }

    internal AiUsageWidgetPolling(IAiUsageSource source, Func<AiUsageWidgetSettings> settings,
        Action<AiUsageSnapshot, string?> publish, TimeProvider? timeProvider = null)
    {
        _source = source;
        _settings = settings;
        _publish = publish;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _time = timeProvider ?? TimeProvider.System;
    }

    internal void Configure(AiUsageWidgetSettings settings)
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        if (_lastSettings is null && !IsPolling) return;
        if (_lastSettings == settings && (!IsPolling || _inFlightSettings == settings)) return;
        _lastSettings = null;
        _lastCompletedUtc = null;
        _generation++;
        CancelInFlight();
        if (_active && !IsPolling) _ = PollAsync();
    }

    internal void SetActive(bool active)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _active == active) return;
        _active = active;
        _generation++;
        if (!active)
        {
            CancelInFlight();
            return;
        }
        if (ShouldPollNow(_settings())) _ = PollAsync();
    }

    internal void Tick()
    {
        _dispatcher.VerifyAccess();
        if (_disposed || !_active || IsPolling) return;
        if (ShouldPollNow(_settings())) _ = PollAsync();
    }

    internal async Task PollAsync()
    {
        _dispatcher.VerifyAccess();
        if (_disposed || !_active || IsPolling) return;
        var currentSettings = _settings();
        IsPolling = true;
        _inFlightSettings = currentSettings;
        var generation = _generation;
        CancelInFlight();
        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        try
        {
            var snapshot = await Task.Run(() => _source.ReadAsync(currentSettings, cancellation.Token), cancellation.Token);
            if (!_disposed && _active && generation == _generation)
            {
                _lastSettings = currentSettings;
                _lastCompletedUtc = _time.GetUtcNow();
                _publish(snapshot, null);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || _disposed || !_active || generation != _generation)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && _active && generation == _generation)
            {
                _lastSettings = currentSettings;
                _lastCompletedUtc = _time.GetUtcNow();
                _publish(AiUsageSnapshot.Empty, "暂时无法查询 AI 额度：" + exception.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_cancellation, cancellation)) _cancellation = null;
            cancellation.Dispose();
            _inFlightSettings = null;
            IsPolling = false;
            if (!_disposed && _active && generation != _generation && ShouldPollNow(_settings()))
                _ = PollAsync();
        }
    }

    private bool ShouldPollNow(AiUsageWidgetSettings settings)
    {
        if (_lastCompletedUtc is not { } completed || _lastSettings != settings) return true;
        if (!settings.GeminiEnabled && !settings.DeepSeekEnabled) return false;
        var interval = TimeSpan.FromMinutes(Math.Clamp(settings.RefreshIntervalMinutes,
            AiUsageWidgetSettings.MinimumRefreshIntervalMinutes, AiUsageWidgetSettings.MaximumRefreshIntervalMinutes));
        var elapsed = _time.GetUtcNow() - completed;
        return elapsed < TimeSpan.Zero || elapsed >= interval;
    }

    private void CancelInFlight()
    {
        var current = _cancellation;
        _cancellation = null;
        if (current is null) return;
        try { current.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _active = false;
        _generation++;
        CancelInFlight();
    }
}
