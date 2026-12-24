using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public sealed record AppLaunchOptions
{
    public bool PreferExistingWindow { get; init; } = true;
    public bool RunAsAdministrator { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public void Validate()
    {
        if (Arguments is { Length: > 32767 } || Arguments?.Any(c => c is '\0' or '\r' or '\n') == true ||
            WorkingDirectory is { Length: > 32767 } || WorkingDirectory?.Any(char.IsControl) == true)
            throw new ArgumentException("启动参数或工作目录格式无效。");
    }
}
