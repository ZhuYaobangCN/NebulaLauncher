using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class CatalogProjector
{
    public static CatalogSnapshot Apply(CatalogSnapshot discovered, IReadOnlyList<UserCustomization> customizations)
    {
        var overrides = customizations.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
        var knownCategories = discovered.Categories.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var items = discovered.Items.Select(item =>
        {
            if (!overrides.TryGetValue(item.Id, out var custom)) return item;
            return item with
            {
                Name = string.IsNullOrWhiteSpace(custom.DisplayName) ? item.Name : custom.DisplayName,
                CategoryId = custom.CategoryId is not null && knownCategories.Contains(custom.CategoryId)
                    ? custom.CategoryId : item.CategoryId
            };
        }).Where(item => !overrides.TryGetValue(item.Id, out var custom) || !custom.Hidden).ToArray();
        var populated = items.Select(x => x.CategoryId).ToHashSet(StringComparer.Ordinal);
        var categories = discovered.Categories.Where(c =>
            (!overrides.TryGetValue(VisibilityCustomizations.CategoryKey(c.Id), out var custom) || !custom.Hidden) &&
            (!FunctionalCategories.IsDefault(c) || populated.Contains(c.Id))).ToArray();
        var visibleCategories = categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return new(categories, items.Where(item => visibleCategories.Contains(item.CategoryId)).ToArray());
    }
}
