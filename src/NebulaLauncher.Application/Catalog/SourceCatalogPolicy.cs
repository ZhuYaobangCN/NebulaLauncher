using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

// The Windows boundary supplies an absolute, validated path. No filesystem access belongs here.
public static class SourceCatalogPolicy
{
    public static bool IsBuiltIn(string sourceId) => sourceId is "start-menu-user" or "start-menu-common";
    public static bool IsBuiltIn(ApplicationSource source) => IsBuiltIn(source.Id);

    public static LauncherSettings Add(LauncherSettings settings, string canonicalPath, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath)) throw new ArgumentException("请选择扫描目录。", nameof(canonicalPath));
        var path = canonicalPath.Trim();
        if (settings.Sources.Any(source => SamePath(source.DirectoryPath, path)))
            throw new ArgumentException("该目录已经在扫描来源中。", nameof(canonicalPath));
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            var components = path.TrimEnd('\\', '/').Split('\\', '/');
            name = components.LastOrDefault(component => component.Length > 0) ?? path;
        }
        var source = new ApplicationSource("folder:" + Guid.NewGuid().ToString("N"), name, path, FunctionalCategories.Other);
        return settings with { Sources = [.. settings.Sources, source] };
    }

    public static LauncherSettings Remove(LauncherSettings settings, string sourceId)
    {
        var source = settings.Sources.FirstOrDefault(source => source.Id == sourceId) ??
            throw new ArgumentException("扫描目录已不存在。", nameof(sourceId));
        if (IsBuiltIn(source)) throw new InvalidOperationException("个人和公共开始菜单是基础来源，不能移除。");
        // Removing a source stops scanning; cached items and their customization remain in the catalog.
        return settings with { Sources = settings.Sources.Where(candidate => candidate.Id != sourceId).ToArray() };
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(first.Replace('/', '\\').TrimEnd('\\'), second.Replace('/', '\\').TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);
}
