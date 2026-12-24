using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public sealed record ShortcutImportResult(LauncherItem Item, bool IconCaptured);

public interface IShortcutImporter
{
    bool IsManaged(LaunchTarget target);
    Task<ShortcutImportResult> ImportAsync(string path, CancellationToken cancellationToken = default);
}
