namespace NebulaLauncher.Application.Widgets;

public sealed record AudioSpectrumDisplay(IReadOnlyList<double> Bars, bool IsSilent);

/// <summary>Maps measured amplitudes to bounded display levels; scripts receive no audio device or OS access.</summary>
public interface IAudioSpectrumScriptEngine
{
    AudioSpectrumDisplay RenderSpectrum(IReadOnlyList<double> magnitudes, IReadOnlyList<double> previousBars, double elapsedSeconds);
}
