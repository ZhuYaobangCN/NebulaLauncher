using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Infrastructure.Windows.Input;

public sealed class WindowsApplicationInputResolver(ShellStaWorker worker, Func<string, ShortcutMetadata>? readMetadata = null) : IApplicationInputResolver
{
    public Task<string?> ResolveExecutableAsync(LauncherItem item, CancellationToken cancellationToken = default) =>
        worker.RunAsync(() => Resolve(item), cancellationToken);

    private string? Resolve(LauncherItem item)
    {
        if (item.IsDemo || item.Target.Kind is LaunchTargetKind.Uri or LaunchTargetKind.ShellItem) return null;
        var target = Environment.ExpandEnvironmentVariables(item.Target.Value);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var depth = 0; depth < 8; depth++)
        {
            if (!Path.IsPathRooted(target)) return null;
            target = Path.GetFullPath(target);
            if (!seen.Add(target)) return null;
            if (Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return target;
            if (!Path.GetExtension(target).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
            var metadata = (readMetadata ?? WindowsShortcutInspector.Read)(target);
            if (string.IsNullOrWhiteSpace(metadata.TargetPath)) return null;
            target = Environment.ExpandEnvironmentVariables(metadata.TargetPath);
        }
        return null;
    }
}
