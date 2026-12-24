using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Widgets;

public enum AiProviderState { Disabled, Unconfigured, Available, Error }

/// <summary>Transient snapshot of Antigravity CLI (agy usage --json) Gemini quota.</summary>
public sealed record GeminiQuotaSnapshot(
    AiProviderState State,
    string? Plan,
    double? ShortWindowRemainingFraction,
    DateTimeOffset? ShortWindowResetUtc,
    double? WeeklyRemainingFraction,
    DateTimeOffset? WeeklyResetUtc,
    double? CreditsBalance,
    string? Error)
{
    public static GeminiQuotaSnapshot Empty { get; } = new(AiProviderState.Unconfigured, null, null, null, null, null, null, null);
}

/// <summary>Transient snapshot of DeepSeek API balance (GET https://api.deepseek.com/user/balance).</summary>
public sealed record DeepSeekBalanceSnapshot(
    AiProviderState State,
    bool? IsAvailable,
    string? Currency,
    decimal? TotalBalance,
    decimal? GrantedBalance,
    decimal? ToppedUpBalance,
    string? Error)
{
    public static DeepSeekBalanceSnapshot Empty { get; } = new(AiProviderState.Unconfigured, null, null, null, null, null, null);
}

/// <summary>Transient AI quota/balance measurements held only in memory.</summary>
public sealed record AiUsageSnapshot(
    GeminiQuotaSnapshot Gemini,
    DeepSeekBalanceSnapshot DeepSeek,
    DateTimeOffset? UpdatedUtc)
{
    public static AiUsageSnapshot Empty { get; } = new(GeminiQuotaSnapshot.Empty, DeepSeekBalanceSnapshot.Empty, null);
}

public interface IAiUsageSource : IDisposable
{
    Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default);
}

public sealed record AiUsageDisplay(
    string GeminiPrimary,
    string GeminiSecondary,
    string GeminiReset,
    double GeminiProgress,
    bool GeminiWarning,
    string DeepSeekPrimary,
    string DeepSeekDetail,
    string DeepSeekStatus,
    bool DeepSeekWarning,
    string UpdatedText);

public interface IAiUsageScriptEngine
{
    AiUsageDisplay RenderAiUsage(AiUsageSnapshot snapshot, DateTimeOffset nowUtc);
}
