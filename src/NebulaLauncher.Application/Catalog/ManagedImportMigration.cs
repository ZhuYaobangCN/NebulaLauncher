using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class ManagedImportMigration
{
    public static async Task<(CatalogSnapshot Catalog, IReadOnlyList<string> Warnings)> ApplyAsync(
        CatalogSnapshot catalog, IShortcutImporter importer)
    {
        var items = new List<LauncherItem>();
        var warnings = new List<string>();
        foreach (var item in catalog.Items)
        {
            if (item.SourceId != "manual" || RegisteredApplicationIdentity.TryGetAppId(item.Target, out _) || importer.IsManaged(item.Target)) { items.Add(item); continue; }
            try
            {
                var imported = await importer.ImportAsync(item.Target.Value);
                items.Add(item with { Target = imported.Item.Target }); // Existing IDs preserve names, categories, visibility, and layout keys.
            }
            catch (Exception exception)
            { items.Add(item); warnings.Add($"“{item.Name}”保留旧入口：{exception.Message}"); }
        }
        return (catalog with { Items = items }, warnings);
    }
}
