using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Infrastructure.Windows.Discovery;

// The virtual AppsFolder is not a filesystem source or a FileSystemWatcher root.
public sealed class WindowsApplicationDiscovery(IApplicationDiscovery folders, ShellStaWorker worker,
    Func<CancellationToken, IReadOnlyList<RegisteredApplicationInfo>>? readRegistered = null,
    Func<LauncherItem, string?>? existingAppId = null,
    Func<IReadOnlyList<LauncherItem>>? previousItems = null,
    ILauncherStore? customizationStore = null) : IApplicationDiscovery
{
    public async Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default)
    {
        var files = await folders.DiscoverAsync(sources, cancellationToken);
        var previous = previousItems?.Invoke() ?? [];
        var refreshed = (files.RefreshedSourceIds ?? []).Append(RegisteredApplicationIdentity.SourceId).Distinct().ToArray();
        var sourceIds = sources.Select(s => s.Id).Concat(refreshed).ToHashSet(StringComparer.Ordinal);
        var excludedIds = (files.Exclusions ?? []).Select(e => e.ItemId).ToHashSet(StringComparer.Ordinal);
        var customizedIds = (customizationStore is null ? [] : await customizationStore.LoadCustomizationsAsync(cancellationToken))
            .Select(c => LayoutCustomizations.ApplicationItemId(c.ItemId) ?? c.ItemId).ToHashSet(StringComparer.Ordinal);
        try
        {
            return await worker.RunAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var registered = (readRegistered ?? new WindowsRegisteredApplications().Read)(cancellationToken);
                var fileIds = files.Items.ToDictionary(i => i.Id, ReadIdentity, StringComparer.Ordinal);
                var oldIds = previous.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
                var oldRegistered = previous.Where(i => RegisteredApplicationIdentity.TryGetAppId(i.Target, out _))
                    .Select(i => ReadIdentity(i)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var manual = previous.Where(i => i.SourceId == "manual").Select(ReadIdentity)
                    .Where(id => id is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Match the catalog merger's retention policy before introducing another identity.
                var retainedFiles = previous.Where(i => !RegisteredApplicationIdentity.TryGetAppId(i.Target, out _) &&
                    (!sourceIds.Contains(i.SourceId) || customizedIds.Contains(i.Id) ||
                     files.Warnings.Count > 0 && !excludedIds.Contains(i.Id)))
                    .Select(ReadIdentity).Where(id => id is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var items = files.Items.ToList();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var app in registered)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!RegisteredApplicationIdentity.IsValidAppId(app.AppId) || string.IsNullOrWhiteSpace(app.Name) || !seen.Add(app.AppId)) continue;
                    if (manual.Contains(app.AppId) || retainedFiles.Contains(app.AppId)) continue;
                    var matches = items.Where(i => string.Equals(fileIds.GetValueOrDefault(i.Id), app.AppId, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matches.Length > 0)
                    {
                        if (!oldRegistered.Contains(app.AppId)) continue;
                        // Keep already-established identities; don't replace a registered entry just because a .lnk appears later.
                        items.RemoveAll(i => matches.Contains(i) && !oldIds.Contains(i.Id));
                        if (matches.Any(i => oldIds.Contains(i.Id))) continue;
                    }
                    var target = RegisteredApplicationIdentity.CreateTarget(app.AppId);
                    var category = ApplicationCategoryClassifier.Classify(app.Name, new(app.AppId), app.AppId);
                    items.Add(new(RegisteredApplicationIdentity.ItemId(app.AppId), app.Name, category,
                        RegisteredApplicationIdentity.SourceId, target));
                }
                return new DiscoveryResult(items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                    files.Warnings, files.Exclusions, refreshed);
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return files with { Warnings = [.. files.Warnings, "Windows 已注册应用暂未读取，保留上次入口：" + exception.Message],
                RefreshedSourceIds = refreshed };
        }

        string? ReadIdentity(LauncherItem item)
        {
            if (RegisteredApplicationIdentity.TryGetAppId(item.Target, out var appId)) return appId;
            if (existingAppId is not null) return existingAppId(item);
            return item.Target.Kind == LaunchTargetKind.Shortcut && Path.GetExtension(item.Target.Value).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                ? WindowsRegisteredApplications.ReadShortcutAppId(item.Target.Value) : null;
        }
    }
}
