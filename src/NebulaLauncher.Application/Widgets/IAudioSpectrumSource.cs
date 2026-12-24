namespace NebulaLauncher.Application.Widgets;

/// <summary>Transient recent mono output samples. Unavailable snapshots contain no previous audio.</summary>
public sealed record AudioSpectrumSamples(IReadOnlyList<float> Samples, int SampleRate, bool IsAvailable, string? Error = null)
{
    public static AudioSpectrumSamples Empty { get; } = new(Array.Empty<float>(), 0, false);
}

/// <summary>Captures output only while active; it never changes playback or stores recorded audio.</summary>
public interface IAudioSpectrumSource : IDisposable
{
    void SetActive(bool active);
    AudioSpectrumSamples Read();
}
