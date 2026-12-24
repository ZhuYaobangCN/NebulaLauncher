using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public enum NetworkConditionKind { None, ProxyOff, SelectedProxy }

public sealed record AppNetworkRule(NetworkConditionKind Kind = NetworkConditionKind.None,
    string? Group = null, string? Selection = null, bool AllowBypass = false)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || Kind == NetworkConditionKind.SelectedProxy &&
            (string.IsNullOrWhiteSpace(Group) || string.IsNullOrWhiteSpace(Selection)))
            throw new ArgumentException("请选择代理组和节点。" );
    }
}

public sealed record MihomoConnectionSettings
{
    public string Endpoint { get; init; } = "http://127.0.0.1:9097";
    public string ProtectedSecret { get; init; } = "";
    public string ClientPath { get; init; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public Uri ControllerUri()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
            uri.Scheme is not ("http" or "https") || uri.AbsolutePath != "/" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("控制地址应为本机 HTTP 地址，例如 http://127.0.0.1:9097，不含路径或密钥。" );
        return uri;
    }
}

public sealed record ProxyGroupState(string Name, string Type, string? Selected, IReadOnlyList<string> Members)
{
    public bool CanSelect => Type == "Selector";
}

public sealed record NetworkEnvironmentState(bool? SystemProxyEnabled, bool? TunEnabled, string? Mode,
    IReadOnlyList<ProxyGroupState> Groups, string? Error = null, string? Version = null);

public enum NetworkCheckStatus { Satisfied, Mismatch, Unknown }
public sealed record NetworkCheckResult(NetworkCheckStatus Status, string Message, string Current, string Required,
    bool CanSwitch = false);
