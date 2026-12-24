using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class FunctionalCategories
{
    public const string Games = "auto:games";
    public const string Office = "auto:office";
    public const string Creative = "auto:creative";
    public const string Media = "auto:media";
    public const string Development = "auto:development";
    public const string Internet = "auto:internet";
    public const string System = "system";
    // Reuse the original uncategorized bucket; no persistence-format migration is required.
    public const string Other = "installed";
    public static IReadOnlyList<Category> All { get; } = Array.AsReadOnly<Category>(
    [
        new(Games, "游戏", "#B7A7ED"), new(Office, "办公学习", "#E2BC88"),
        new(Creative, "创作设计", "#EDACCF"), new(Media, "影音娱乐", "#90C8EA"),
        new(Development, "开发工具", "#87CBB7"), new(Internet, "网络通讯", "#A6B9F1"),
        new(System, "系统工具", "#E2BC88"), new(Other, "其他应用", "#87CBB7")
    ]);

    public static bool IsDefault(Category category) => All.Contains(category);
    // Display customization never changes the classification identity of an automatic group.
    public static bool IsAutomatic(Category category) => All.Any(c => c.Id == category.Id);
    public static bool IsLegacyDefault(Category category) => category == new Category(Other, "应用程序", "#87CBB7");

    public static IReadOnlyList<Category> Merge(IReadOnlyList<Category> current, IReadOnlyList<ApplicationSource> sources)
    {
        var hasFunctionalGroups = current.Any(c => c.Id.StartsWith("auto:", StringComparison.Ordinal) && IsAutomatic(c));
        var existing = current.Select(c => !hasFunctionalGroups && IsLegacyDefault(c) ? All.Single(x => x.Id == Other) : c);
        // Existing order, names and colors belong to the current catalog, including manually arranged groups.
        return existing.Concat(All).Concat(sources.Select(s => new Category(s.CategoryId, s.Name, "#87CBB7")))
            .DistinctBy(c => c.Id).ToArray();
    }
}
