using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

/// <summary>Per-widget settings for periodic Antigravity Gemini quota and DeepSeek API balance polling.</summary>
public sealed record AiUsageWidgetSettings
{
    public const int DefaultRefreshIntervalMinutes = 15;
    public const int MinimumRefreshIntervalMinutes = 1;
    public const int MaximumRefreshIntervalMinutes = 1440;

    public int RefreshIntervalMinutes { get; init; } = DefaultRefreshIntervalMinutes;
    public bool GeminiEnabled { get; init; } = true;
    public string AgyPath { get; init; } = "";
    public bool DeepSeekEnabled { get; init; } = true;
    public string ProtectedDeepSeekApiKey { get; init; } = "";
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public void Validate()
    {
        if (RefreshIntervalMinutes is < MinimumRefreshIntervalMinutes or > MaximumRefreshIntervalMinutes)
            throw new ArgumentOutOfRangeException(nameof(RefreshIntervalMinutes), "刷新间隔应为 1 至 1440 分钟。");
        var agy = AgyPath ?? "";
        if (agy.Length > 260 || agy.Any(char.IsControl))
            throw new ArgumentException("agy 路径无效，不能包含控制字符或超过 260 个字符。");
        var key = ProtectedDeepSeekApiKey ?? "";
        if (key.Length > 8192 || key.Any(char.IsControl))
            throw new ArgumentException("DeepSeek 密钥数据无效。");
    }
}
