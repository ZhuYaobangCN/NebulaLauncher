using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public sealed record ApplicationWindow(string Token, string Title, string ExecutablePath, uint ProcessId);
public sealed record PreparedApplication(LauncherItem Item, string? ExecutablePath);
public sealed record ApplicationRuntimePresence(string? ExecutablePath, int WindowCount, bool ProcessRunning)
{
    public bool HasWindows => WindowCount > 0;
    public bool IsRunning => ProcessRunning || HasWindows;
}

public interface IApplicationRuntime
{
    Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken cancellationToken);
    Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string executablePath, CancellationToken cancellationToken);
    bool TryActivate(ApplicationWindow window);
    Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken);
    async Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken)
    {
        var running = await RunningItemsAsync(items, cancellationToken);
        return items.ToDictionary(i => i.Id, i => new ApplicationRuntimePresence(null, 0, running.Contains(i.Id)), StringComparer.Ordinal);
    }
    Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken);
}
