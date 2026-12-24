namespace NebulaLauncher.Application.Widgets;

/// <summary>Transforms a recent mono PCM window into logarithmic-band amplitudes, without retaining captured audio.</summary>
public sealed class AudioSpectrumProcessor
{
    public const int BandCount = 32;
    public const int WindowSize = 4096;
    private readonly object _gate = new();
    private readonly double[] _real = new double[WindowSize];
    private readonly double[] _imaginary = new double[WindowSize];
    private readonly double[] _window = Enumerable.Range(0, WindowSize)
        .Select(index => .5 - .5 * Math.Cos(2 * Math.PI * index / WindowSize)).ToArray();

    public IReadOnlyList<double> Analyze(IReadOnlyList<float> samples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ValidateRate(sampleRate);
        lock (_gate)
        {
            var count = Math.Min(samples.Count, WindowSize);
            Array.Clear(_real); Array.Clear(_imaginary);
            for (var index = 0; index < count; index++) _real[WindowSize - count + index] = Normalize(samples[samples.Count - count + index]);
            return Transform(count, sampleRate);
        }
    }

    public IReadOnlyList<double> Analyze(ReadOnlySpan<float> samples, int sampleRate)
    {
        ValidateRate(sampleRate);
        lock (_gate)
        {
            var count = Math.Min(samples.Length, WindowSize);
            Array.Clear(_real); Array.Clear(_imaginary);
            for (var index = 0; index < count; index++) _real[WindowSize - count + index] = Normalize(samples[samples.Length - count + index]);
            return Transform(count, sampleRate);
        }
    }

    private IReadOnlyList<double> Transform(int count, int sampleRate)
    {
        if (count == 0) return Array.AsReadOnly(new double[BandCount]);
        var average = _real.Sum() / count;
        for (var index = 0; index < WindowSize; index++)
            _real[index] = (index < WindowSize - count ? 0 : _real[index] - average) * _window[index];

        // In-place radix-two FFT. Only this bounded workspace survives between frames.
        for (int index = 1, reversed = 0; index < WindowSize; index++)
        {
            var bit = WindowSize >> 1;
            for (; (reversed & bit) != 0; bit >>= 1) reversed ^= bit;
            reversed ^= bit;
            if (index < reversed) (_real[index], _real[reversed]) = (_real[reversed], _real[index]);
        }
        for (var length = 2; length <= WindowSize; length <<= 1)
        {
            var angle = -2 * Math.PI / length;
            var phaseReal = Math.Cos(angle); var phaseImaginary = Math.Sin(angle);
            for (var start = 0; start < WindowSize; start += length)
            {
                double weightReal = 1, weightImaginary = 0;
                for (var offset = 0; offset < length / 2; offset++)
                {
                    var left = start + offset; var right = left + length / 2;
                    var transformedReal = _real[right] * weightReal - _imaginary[right] * weightImaginary;
                    var transformedImaginary = _real[right] * weightImaginary + _imaginary[right] * weightReal;
                    _real[right] = _real[left] - transformedReal; _imaginary[right] = _imaginary[left] - transformedImaginary;
                    _real[left] += transformedReal; _imaginary[left] += transformedImaginary;
                    var nextReal = weightReal * phaseReal - weightImaginary * phaseImaginary;
                    weightImaginary = weightReal * phaseImaginary + weightImaginary * phaseReal; weightReal = nextReal;
                }
            }
        }

        var result = new double[BandCount];
        var maximum = Math.Min(16_000, sampleRate / 2d);
        var ratio = maximum / 40;
        var amplitudeScale = 2 / _window.Sum();
        for (var band = 0; band < BandCount; band++)
        {
            var lower = 40 * Math.Pow(ratio, band / (double)BandCount);
            var upper = 40 * Math.Pow(ratio, (band + 1d) / BandCount);
            var first = Math.Clamp((int)Math.Ceiling(lower * WindowSize / sampleRate), 1, WindowSize / 2);
            var last = Math.Clamp((int)Math.Floor(upper * WindowSize / sampleRate), first, WindowSize / 2);
            for (var bin = first; bin <= last; bin++)
                result[band] = Math.Max(result[band], Math.Sqrt(_real[bin] * _real[bin] + _imaginary[bin] * _imaginary[bin]) * amplitudeScale);
            result[band] = Math.Clamp(result[band], 0, 1);
        }
        // The source owns the audio window; FFT scratch is cleared before returning display-only data.
        Array.Clear(_real); Array.Clear(_imaginary);
        return Array.AsReadOnly(result);
    }

    private static double Normalize(float sample) => float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) : 0;
    private static void ValidateRate(int sampleRate)
    { if (sampleRate is < 8_000 or > 384_000) throw new ArgumentOutOfRangeException(nameof(sampleRate)); }
}
