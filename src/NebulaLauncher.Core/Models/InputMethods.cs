using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public sealed record InputMethodProfile(string Id, string Name);

public sealed record AppInputRule(string ProfileId, string DisplayName)
{
    public string? ExecutablePath { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

// A window token is opaque to the policy layer; only Windows infrastructure interprets it.
public sealed record ForegroundApplication(long WindowToken, string ExecutablePath);
public sealed record ApplicationInputBinding(string ItemId, string ExecutablePath, AppInputRule Rule);
