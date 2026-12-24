namespace NebulaLauncher.Application.Contracts;

public enum TaskbarPinState { Ready, Pinned, ManualRequired, Declined, Failed }

public sealed record TaskbarPinResult(TaskbarPinState State, string Message, string? ShortcutPath = null);

/// <summary>Only explicit settings actions create an entry or request the Windows confirmation.</summary>
public interface ITaskbarPinning
{
    Task<TaskbarPinResult> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<TaskbarPinResult> RequestPinAsync(CancellationToken cancellationToken = default);
    Task<TaskbarPinResult> CreateManualEntryAsync(CancellationToken cancellationToken = default);
}
