using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

// Versioned keys distinguish these coordinates from the older, unused item Position field.
// No catalog identities, user names, categories, or database columns are modified.
public static class LayoutCustomizations
{
    private const string CategoryPrefix = "layout:v1:category:";
    private const string AppPrefix = "layout:v1:app:";
    public static string CategoryKey(string id) => CategoryPrefix + Uri.EscapeDataString(id);
    public static string ApplicationKey(string categoryId, string itemId) =>
        AppPrefix + Uri.EscapeDataString(categoryId) + ":" + Uri.EscapeDataString(itemId);
    public static bool IsCategoryPositionKey(string key) => key.StartsWith(CategoryPrefix, StringComparison.Ordinal);
    public static bool IsApplicationPositionKey(string key, string categoryId) => key.StartsWith(AppPrefix + Uri.EscapeDataString(categoryId) + ":", StringComparison.Ordinal);

    public static string? ApplicationItemId(string key)
    {
        if (!key.StartsWith(AppPrefix, StringComparison.Ordinal)) return null;
        var separator = key.IndexOf(':', AppPrefix.Length);
        return separator < 0 ? null : Uri.UnescapeDataString(key[(separator + 1)..]);
    }

    public static IReadOnlyDictionary<string, LayoutPoint> Positions(IEnumerable<string> ids,
        IReadOnlyDictionary<string, UserCustomization> saved, string? categoryId = null) => ids
        .Select(id => (Id: id, Value: saved.GetValueOrDefault(categoryId is null ? CategoryKey(id) : ApplicationKey(categoryId, id))))
        .Where(x => x.Value?.Position is not null).ToDictionary(x => x.Id, x => x.Value!.Position!.Value, StringComparer.Ordinal);
}
