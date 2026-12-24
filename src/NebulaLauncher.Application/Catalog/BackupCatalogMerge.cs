using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class BackupCatalogMerge
{
    public static BackupImportResult Merge(LauncherBackupSnapshot current, LauncherBackupSnapshot incoming)
    {
        Validate(incoming);
        var categories = current.Catalog.Categories.ToList(); var warnings = new List<string>();
        foreach (var category in incoming.Catalog.Categories)
        {
            if (categories.Any(c => c.Id == category.Id)) continue;
            var name = category.Name;
            if (!FunctionalCategories.IsAutomatic(category))
            {
                var suffix = 1;
                while (categories.Any(c => !FunctionalCategories.IsAutomatic(c) && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    var ending = $"（导入 {suffix++}）"; name = category.Name[..Math.Min(category.Name.Length, 40 - ending.Length)] + ending;
                }
            }
            categories.Add(category with { Name = name });
            if (name != category.Name) warnings.Add($"分类“{category.Name}”改为“{name}”，保留已有分类。");
        }
        var existing = current.Catalog.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var added = incoming.Catalog.Items.Where(i => !existing.Contains(i.Id)).Select(i => i with { SourceId = "manual" }).ToArray();
        var overrides = current.Customizations.ToDictionary(c => c.ItemId, StringComparer.Ordinal);
        foreach (var customization in incoming.Customizations)
        {
            if (existing.Contains(customization.ItemId) || existing.Contains(LayoutCustomizations.ApplicationItemId(customization.ItemId) ?? "") ||
                current.Catalog.Categories.Any(c => LayoutCustomizations.CategoryKey(c.Id) == customization.ItemId || VisibilityCustomizations.CategoryKey(c.Id) == customization.ItemId)) continue;
            overrides.TryAdd(customization.ItemId, customization);
        }
        return new(new(new(categories, [.. current.Catalog.Items, .. added]), overrides.Values.ToArray()), added.Length,
            incoming.Catalog.Items.Count - added.Length, warnings);
    }

    public static void Validate(LauncherBackupSnapshot snapshot)
    {
        if (snapshot.Catalog?.Categories is null || snapshot.Catalog.Items is null || snapshot.Customizations is null) throw new InvalidDataException("备份目录不完整。");
        static bool Identity(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 1024 && !id.Any(char.IsControl);
        static bool Name(string? name) => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);
        static bool Accent(string? accent) => accent is { Length: 7 } && accent[0] == '#' && accent.Skip(1).All(char.IsAsciiHexDigit);
        if (snapshot.Catalog.Categories.Any(c => c is null || !Identity(c.Id) || !Name(c.Name) || c.Name.Length > 40 || !Accent(c.Accent)) ||
            snapshot.Catalog.Categories.Select(c => c.Id).Distinct().Count() != snapshot.Catalog.Categories.Count ||
            snapshot.Catalog.Items.Any(i => i is null || !Identity(i.Id) || !Name(i.Name) || !snapshot.Catalog.Categories.Any(c => c.Id == i.CategoryId) || i.Target is null || !Enum.IsDefined(i.Target.Kind) || string.IsNullOrWhiteSpace(i.Target.Value)) ||
            snapshot.Catalog.Items.Select(i => i.Id).Distinct().Count() != snapshot.Catalog.Items.Count ||
            snapshot.Customizations.Any(c => c is null || !Identity(c.ItemId) || c.DisplayName is not null && !Name(c.DisplayName) || c.Position is { } p && (!double.IsFinite(p.X) || !double.IsFinite(p.Y))) ||
            snapshot.Customizations.Select(c => c.ItemId).Distinct().Count() != snapshot.Customizations.Count)
            throw new InvalidDataException("备份包含重复身份、无效名称、分类颜色或位置。");
        foreach (var customization in snapshot.Customizations) customization.LaunchOptions?.Validate();
    }
}
