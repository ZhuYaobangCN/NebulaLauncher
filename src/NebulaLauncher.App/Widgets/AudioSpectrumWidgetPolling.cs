using System.Windows.Threading;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.App.Widgets;

/// <summary>Consumes bounded in-memory output snapshots; hiding immediately drops both capture and stale bars.</summary>
internal sealed class AudioSpectrumWidgetPolling : IDisposable
{
    private readonly IAudioSpectrumSource _source;
    private readonly IAudioSpectrumScriptEngine _script;
    private readonly AudioSpectrumProcessor _processor = new();
    private readonly Action<AudioSpectrumDisplay, string?> _publish;
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<float>? _lastSamples;
    private IReadOnlyList<double> _magnitudes = new double[AudioSpectrumProcessor.BandCount];
    private IReadOnlyList<double> _bars = new double[AudioSpectrumProcessor.BandCount];
    private long _lastTick;
    private bool _active, _disposed;

    internal AudioSpectrumWidgetPolling(IAudioSpectrumSource source, IAudioSpectrumScriptEngine script,
        Action<AudioSpectrumDisplay, string?> publish, bool animate = true, TimeProvider? timeProvider = null)
    {
        _source = source; _script = script; _publish = publish;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(animate ? 33 : 100) };
        _timer.Tick += Tick;
    }

    internal void SetActive(bool active)
    {
        _timer.Dispatcher.VerifyAccess();
        if (_disposed || _active == active) return;
        _active = active; _timer.Stop(); _lastSamples = null;
        _bars = _magnitudes = new double[AudioSpectrumProcessor.BandCount]; _lastTick = _timeProvider.GetTimestamp();
        _source.SetActive(active);
        if (active) { Poll(); _timer.Start(); }
        else _publish(new(_bars, true), null);
    }

    private void Tick(object? sender, EventArgs e) => Poll();
    internal void Poll()
    {
        if (_disposed || !_active) return;
        var now = _timeProvider.GetTimestamp();
        var elapsed = Math.Clamp(_timeProvider.GetElapsedTime(_lastTick, now).TotalSeconds, 0, .25); _lastTick = now;
        try
        {
            var samples = _source.Read();
            if (!samples.IsAvailable)
            {
                _lastSamples = null; _bars = new double[AudioSpectrumProcessor.BandCount];
                _publish(new(_bars, true), samples.Error); return;
            }
            if (!ReferenceEquals(_lastSamples, samples.Samples))
            {
                _magnitudes = _processor.Analyze(samples.Samples, samples.SampleRate); _lastSamples = samples.Samples;
            }
            var display = _script.RenderSpectrum(_magnitudes, _bars, elapsed); _bars = display.Bars;
            _publish(display, samples.Error);
        }
        catch (Exception error)
        {
            _lastSamples = null; _bars = new double[AudioSpectrumProcessor.BandCount];
            _publish(new(_bars, true), "音频频谱暂时不可用：" + error.Message);
        }
    }

    public void Dispose()
    {
        _timer.Dispatcher.VerifyAccess(); if (_disposed) return;
        _disposed = true; _active = false; _timer.Stop(); _timer.Tick -= Tick;
        _source.Dispose(); _lastSamples = null; _bars = _magnitudes = Array.Empty<double>();
    }
}
