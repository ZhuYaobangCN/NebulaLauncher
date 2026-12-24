using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class CategoryAppearance
{
    public static Category Update(CatalogSnapshot catalog, string categoryId, string? name, string? accent)
    {
        var category = catalog.Categories.FirstOrDefault(c => c.Id == categoryId)
            ?? throw new ArgumentException("所选分类已不存在，请重新选择。");
        name = CustomCategories.ValidateName(catalog, name, categoryId);
        accent = accent?.Trim();
        if (accent is null || accent.Length != 7 || accent[0] != '#' || !accent.Skip(1).All(char.IsAsciiHexDigit))
            throw new ArgumentException("颜色请使用 #RRGGBB 格式，例如 #53C8E8。");
        return category with { Name = name, Accent = accent.ToUpperInvariant() };
    }
}
