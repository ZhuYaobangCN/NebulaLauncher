namespace NebulaLauncher.Core.Models;

/// <summary>A stable built-in skin identity. Rendering resources stay outside Core.</summary>
public sealed record AudioSpectrumSkinDefinition(string Id, string Name);

public static class AudioSpectrumSkins
{
    public const string SilverSilk = "silver-silk";
    public const string ClassicBars = "classic-bars";

    public static IReadOnlyList<AudioSpectrumSkinDefinition> All { get; } = Array.AsReadOnly(new[]
    {
        new AudioSpectrumSkinDefinition(SilverSilk, "银白丝线"),
        new AudioSpectrumSkinDefinition(ClassicBars, "经典细柱")
    });

    public static bool IsKnown(string? id) => All.Any(skin => string.Equals(skin.Id, id, StringComparison.Ordinal));

    /// <summary>Unknown saved identities use a display fallback without rewriting the saved choice.</summary>
    public static AudioSpectrumSkinDefinition GetEffective(string? id) =>
        All.FirstOrDefault(skin => string.Equals(skin.Id, id, StringComparison.Ordinal)) ?? All[0];
}
