namespace NebulaLauncher.Application.Contracts;

public sealed record AutoStartState(bool Enabled, bool IsCurrentCommand, bool CanConfigure, string Message, string? Command = null);

public interface IAutoStartController
{
    AutoStartState Read();
    Task<AutoStartState> SetEnabledAsync(bool enabled, AutoStartState expected, CancellationToken cancellationToken);
}
