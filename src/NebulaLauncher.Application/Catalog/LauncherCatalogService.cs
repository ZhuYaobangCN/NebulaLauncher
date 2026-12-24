using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public sealed class LauncherCatalogService(ILauncherStore store, IApplicationDiscovery discovery)
{
    public async Task<(CatalogSnapshot Catalog, IReadOnlyList<string> Warnings, IReadOnlyList<DiscoveryExclusion> Exclusions)> RefreshAsync(
        CatalogSnapshot current, LauncherSettings settings, CancellationToken cancellationToken = default)
    {
        var discovered = await discovery.DiscoverAsync(settings.Sources, cancellationToken);
        var sourceIds = settings.Sources.Select(x => x.Id).Concat(discovered.RefreshedSourceIds ?? []).ToHashSet(StringComparer.Ordinal);
        var exclusions = discovered.Exclusions ?? [];
        var excludedIds = exclusions.Select(x => x.ItemId).ToHashSet(StringComparer.Ordinal);
        var customizedIds = (await store.LoadCustomizationsAsync(cancellationToken))
            .Select(x => LayoutCustomizations.ApplicationItemId(x.ItemId) ?? x.ItemId).ToHashSet(StringComparer.Ordinal);
        // A partial scan must not turn a temporarily unavailable source into mass deletion.
        var preserved = current.Items.Where(x => !sourceIds.Contains(x.SourceId) || customizedIds.Contains(x.Id) ||
            discovered.Warnings.Count > 0 && !excludedIds.Contains(x.Id));
        var existingItems = current.Items.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var customCategoryIds = current.Categories.Where(c => !FunctionalCategories.IsAutomatic(c))
            .Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var refreshed = discovered.Items.Select(item => existingItems.TryGetValue(item.Id, out var previous) &&
            (customizedIds.Contains(item.Id) || customCategoryIds.Contains(previous.CategoryId))
                ? item with { CategoryId = previous.CategoryId } : item);
        var merged = preserved.Concat(refreshed).GroupBy(x => x.Id, StringComparer.Ordinal)
            .Select(group => group.FirstOrDefault(x => x.SourceId == "manual") ?? group.Last()).ToArray();
        var categories = FunctionalCategories.Merge(current.Categories, settings.Sources);
        var snapshot = new CatalogSnapshot(categories, merged);
        await store.SaveCatalogAsync(snapshot, cancellationToken);
        return (snapshot, discovered.Warnings, exclusions);
    }
}
