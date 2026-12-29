using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public enum OptionalLauncherComponent
{
    NetworkRules = 0,
    InputMethodRules = 1
}

public sealed record LauncherComponentSettings
{
    public bool NetworkRulesEnabled { get; init; } = true;
    public bool InputMethodRulesEnabled { get; init; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public bool IsEnabled(OptionalLauncherComponent component) => component switch
    {
        OptionalLauncherComponent.NetworkRules => NetworkRulesEnabled,
        OptionalLauncherComponent.InputMethodRules => InputMethodRulesEnabled,
        _ => false
    };

    public LauncherComponentSettings WithEnabled(OptionalLauncherComponent component, bool enabled) => component switch
    {
        OptionalLauncherComponent.NetworkRules => this with { NetworkRulesEnabled = enabled },
        OptionalLauncherComponent.InputMethodRules => this with { InputMethodRulesEnabled = enabled },
        _ => this
    };

    public static LauncherComponentSettings LightweightDefaults { get; } = new()
    {
        NetworkRulesEnabled = false,
        InputMethodRulesEnabled = false
    };
}
