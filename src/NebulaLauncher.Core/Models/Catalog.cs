using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public enum LaunchTargetKind { Shortcut, Executable, Uri, ShellItem }

public sealed record LaunchTarget(
    LaunchTargetKind Kind, string Value, string? Arguments = null, string? WorkingDirectory = null)
{
    public bool RunAsAdministrator { get; init; }
}

public sealed record LauncherItem(
    string Id, string Name, string CategoryId, string SourceId, LaunchTarget Target, bool IsDemo = false);

public sealed record Category(string Id, string Name, string Accent);

public sealed record CatalogSnapshot(IReadOnlyList<Category> Categories, IReadOnlyList<LauncherItem> Items)
{
    public static CatalogSnapshot Empty { get; } = new([], []);
}

// Separate from discovered metadata so that rescanning cannot erase user choices.
public sealed record UserCustomization(
    string ItemId, string? DisplayName = null, string? CategoryId = null, LayoutPoint? Position = null, bool Hidden = false,
    AppNetworkRule? NetworkRule = null, AppInputRule? InputRule = null)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
    public AppLaunchOptions? LaunchOptions { get; init; }
    public string? CustomIconPath { get; init; }
}

public sealed record ApplicationSource(string Id, string Name, string DirectoryPath, string CategoryId)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public readonly record struct LayoutPoint(double X, double Y)
{
    public double DistanceTo(LayoutPoint other) => Math.Sqrt(
        (X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
}

public readonly record struct Viewport(double Width, double Height);
