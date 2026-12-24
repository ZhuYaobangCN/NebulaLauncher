using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

// The ordered settings list, rather than the display name, owns the identity and position.
public sealed record MediaFolderEntry(string Id, string Name, string Path)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}
