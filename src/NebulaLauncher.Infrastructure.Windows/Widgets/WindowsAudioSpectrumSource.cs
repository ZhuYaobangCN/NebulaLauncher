using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Read-only default-output loopback. Audio stays in a short bounded memory window.</summary>
public sealed class WindowsAudioSpectrumSource : IAudioSpectrumSource
{
    internal const int WindowLength = 4096;
    private readonly object _gate = new();
    private readonly IAudioLoopbackFactory _factory;
    private readonly TimeProvider _time;
    private AutoResetEvent? _wake;
    private Thread? _worker;
    private bool _active, _disposed;
    private long _generation;
    private AudioSpectrumSamples _latest = AudioSpectrumSamples.Empty;

    public WindowsAudioSpectrumSource() : this(new WasapiLoopbackFactory(), TimeProvider.System) { }
    internal WindowsAudioSpectrumSource(IAudioLoopbackFactory factory, TimeProvider? time = null)
    { _factory = factory; _time = time ?? TimeProvider.System; }

    public AudioSpectrumSamples Read() { lock (_gate) return _latest; }

    public void SetActive(bool active)
    {
        lock (_gate)
        {
            if (_disposed || _active == active) return;
            _active = active; _generation++; _latest = AudioSpectrumSamples.Empty;
            if (active && _worker is null)
            {
                _wake = new(false);
                _worker = new(Work) { IsBackground = true, Name = "Nebula output spectrum" };
                _worker.SetApartmentState(ApartmentState.MTA); _worker.Start();
            }
            else _wake?.Set();
        }
    }

    private void Work()
    {
        IAudioLoopbackSession? session = null;
        IDisposable? apartment = null;
        var window = new AudioSampleWindow(WindowLength);
        var packet = new float[WindowLength];
        long sessionGeneration = -1, lastData = 0, lastDeviceCheck = 0;
        var silent = true;
        try
        {
            while (true)
            {
                bool active; long generation;
                lock (_gate) { if (_disposed) break; active = _active; generation = _generation; }
                if (!active)
                {
                    Cleanup(session); session = null; window.Clear(); Array.Clear(packet);
                    _wake!.WaitOne(); continue;
                }
                try
                {
                    if (session is not null && sessionGeneration != generation) { Cleanup(session); session = null; }
                    if (session is null)
                    {
                        apartment ??= _factory.EnterWorker();
                        session = _factory.Open(); sessionGeneration = generation;
                        if (session.SampleRate is < 8000 or > 384000) throw new InvalidOperationException("不支持的音频采样率。");
                        window.Clear(); silent = true; lastData = lastDeviceCheck = _time.GetTimestamp();
                        Publish(generation, window.Snapshot(session.SampleRate));
                    }
                    var received = false;
                    // Bound each pass even if a faulty producer never finishes its packet queue.
                    for (var index = 0; index < 128 && IsCurrent(generation); index++)
                    {
                        var read = session.Read(packet);
                        if (read.Count == 0) break;
                        if (read.Count < 0 || read.Count > packet.Length) throw new InvalidOperationException("音频缓冲区无效。");
                        if (read.Discontinuous) window.Clear();
                        window.Append(packet.AsSpan(0, read.Count)); received = true;
                    }
                    if (received)
                    {
                        lastData = _time.GetTimestamp(); silent = false;
                        Publish(generation, window.Snapshot(session.SampleRate));
                    }
                    else if (!silent && _time.GetElapsedTime(lastData) >= TimeSpan.FromMilliseconds(150))
                    {
                        window.Clear(); silent = true; Publish(generation, window.Snapshot(session.SampleRate));
                    }
                    if (_time.GetElapsedTime(lastDeviceCheck) >= TimeSpan.FromSeconds(1))
                    {
                        lastDeviceCheck = _time.GetTimestamp();
                        if (!session.IsCurrentDefault)
                        {
                            Cleanup(session); session = null; window.Clear();
                            Publish(generation, AudioSpectrumSamples.Empty); continue;
                        }
                    }
                    _wake!.WaitOne(33);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    Cleanup(session); session = null; window.Clear(); Array.Clear(packet);
                    var reason = exception.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (reason.Length > 180) reason = reason[..180];
                    Publish(generation, new(Array.Empty<float>(), 0, false,
                        string.IsNullOrEmpty(reason) ? "音频输出暂不可用，正在重试。" : "音频输出暂不可用：" + reason));
                    _wake!.WaitOne(1000);
                }
            }
        }
        finally
        {
            Cleanup(session); Cleanup(apartment); window.Clear(); Array.Clear(packet);
            lock (_gate) { _wake?.Dispose(); _wake = null; _latest = AudioSpectrumSamples.Empty; }
        }
    }

    private bool IsCurrent(long generation) { lock (_gate) return !_disposed && _active && generation == _generation; }
    private void Publish(long generation, AudioSpectrumSamples value)
    { lock (_gate) { if (!_disposed && _active && generation == _generation) _latest = value; } }
    private static void Cleanup(IDisposable? value) { try { value?.Dispose(); } catch { } }

    public void Dispose()
    {
        Thread? worker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _active = false; _generation++; _latest = AudioSpectrumSamples.Empty;
            _wake?.Set(); worker = _worker;
        }
        // Never wait indefinitely on an audio driver or COM provider during UI shutdown.
        if (worker is not null && worker != Thread.CurrentThread) worker.Join(200);
    }
}

internal readonly record struct AudioLoopbackPacket(int Count, bool Discontinuous = false);
internal interface IAudioLoopbackFactory
{
    IDisposable EnterWorker();
    IAudioLoopbackSession Open();
}
internal interface IAudioLoopbackSession : IDisposable
{
    int SampleRate { get; }
    bool IsCurrentDefault { get; }
    AudioLoopbackPacket Read(float[] destination);
}

internal sealed class AudioSampleWindow(int length)
{
    private readonly float[] _samples = new float[length];
    private int _next, _count;
    public void Clear() { Array.Clear(_samples); _next = _count = 0; }
    public void Append(ReadOnlySpan<float> values)
    {
        foreach (var sample in values)
        {
            _samples[_next] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0;
            _next = (_next + 1) % _samples.Length; _count = Math.Min(_count + 1, _samples.Length);
        }
    }
    public AudioSpectrumSamples Snapshot(int sampleRate)
    {
        var ordered = new float[_samples.Length];
        var first = (_next - _count + _samples.Length) % _samples.Length;
        for (var index = 0; index < _count; index++) ordered[ordered.Length - _count + index] = _samples[(first + index) % _samples.Length];
        return new(Array.AsReadOnly(ordered), sampleRate, true);
    }
}
