using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class CustomCategories
{
    public const int MaximumNameLength = 40;

    public static Category Create(CatalogSnapshot catalog, string? name)
    {
        name = ValidateName(catalog, name);
        var count = catalog.Categories.Count(c => c.Id.StartsWith("custom:", StringComparison.Ordinal));
        return new Category("custom:" + Guid.NewGuid().ToString("N"), name,
            FunctionalCategories.All[count % FunctionalCategories.All.Count].Accent);
    }

    internal static string ValidateName(CatalogSnapshot catalog, string? name, string? editingId = null)
    {
        name = name?.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入分类名称。");
        if (name.Length > MaximumNameLength) throw new ArgumentException($"分类名称最多 {MaximumNameLength} 个字符。");
        if (name.Any(char.IsControl)) throw new ArgumentException("分类名称不能包含换行或控制字符。");
        // Automatic groups may share a display name; user-created groups have independent identities.
        var editingAutomatic = editingId is not null && catalog.Categories.Any(c => c.Id == editingId && FunctionalCategories.IsAutomatic(c));
        if (!editingAutomatic && catalog.Categories.Any(c => c.Id != editingId && !FunctionalCategories.IsAutomatic(c) &&
            string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("已有同名分类；若已移除，请在“分类与应用 → 已移除”中恢复。");
        return name;
    }
}
