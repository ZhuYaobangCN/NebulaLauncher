namespace NebulaLauncher.Core.Models;

public sealed record UnlockAttempt(string? Credential = null);
public sealed record UnlockDecision(bool Approved, string? Message = null);
public sealed record ScreenLockResult(bool Success, bool IsLocked, string Message);
public sealed record SystemSessionState(bool IsInteractive, long Version, string Message, bool IsSessionBlocked = false);
