using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface IInputMethodController
{
    IReadOnlyList<InputMethodProfile> GetProfiles();
    // English is temporary and local to the launcher UI thread, never a persisted Windows default.
    IDisposable? BeginLauncherEnglish();
    bool Apply(ForegroundApplication foreground, string profileId, out string? error);
}

public interface IApplicationInputResolver
{
    Task<string?> ResolveExecutableAsync(LauncherItem item, CancellationToken cancellationToken = default);
}

public interface IForegroundApplicationMonitor : IDisposable
{
    event Action<ForegroundApplication>? Changed;
    ForegroundApplication? Current { get; }
    void Start();
}
