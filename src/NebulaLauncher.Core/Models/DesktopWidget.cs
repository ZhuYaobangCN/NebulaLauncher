using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public enum DesktopWidgetKind { Timer, Date, SystemStatus, AudioSpectrum, AiUsage }

/// <summary>Persisted widget identity and state. Running timers use an absolute UTC deadline.</summary>
public sealed record DesktopWidget
{
    public string Id { get; init; } = "";
    public DesktopWidgetKind Kind { get; init; }
    public string Title { get; init; } = "";
    public bool IsVisible { get; init; } = true;
    public int DurationSeconds { get; init; } = 1500;
    public int RemainingSeconds { get; init; } = 1500;
    public DateTimeOffset? EndsAtUtc { get; init; }
    public DateOnly? TargetDate { get; init; }
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double Scale { get; init; } = 1;
    public string? AudioSpectrumSkinId { get; init; } = AudioSpectrumSkins.SilverSilk;
    public AiUsageWidgetSettings? AiUsage { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}
