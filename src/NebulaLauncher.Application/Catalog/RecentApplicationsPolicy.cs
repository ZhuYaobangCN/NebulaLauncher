using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class RecentApplicationsPolicy
{
    public const int MaximumVisibleCount = 10;
    public const int MaximumStoredCount = 50;

    // The caller records only completed launches or window activations, after existing guards succeed.
    public static IReadOnlyList<string> RecordSuccessfulActivation(IReadOnlyList<string>? history, string? itemId)
    {
        var result = new List<string>(MaximumStoredCount);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            result.Add(itemId);
            seen.Add(itemId);
        }
        foreach (var id in history ?? [])
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
            result.Add(id);
            if (result.Count == MaximumStoredCount) break;
        }
        return result.ToArray();
    }

    // Hidden, unavailable and removed identities remain in history and may return in a later projection.
    public static IReadOnlyList<LauncherItem> Project(IReadOnlyList<string>? history, CatalogSnapshot visibleCatalog)
    {
        ArgumentNullException.ThrowIfNull(visibleCatalog);
        var items = new Dictionary<string, LauncherItem>(StringComparer.Ordinal);
        foreach (var item in visibleCatalog.Items)
            if (!string.IsNullOrWhiteSpace(item.Id)) items.TryAdd(item.Id, item);
        var result = new List<LauncherItem>(MaximumVisibleCount);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in history ?? [])
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id) || !items.TryGetValue(id, out var item)) continue;
            result.Add(item);
            if (result.Count == MaximumVisibleCount) break;
        }
        return result.ToArray();
    }

    public static string ShortcutLabel(int index)
    {
        if (index < 0 || index >= MaximumVisibleCount) throw new ArgumentOutOfRangeException(nameof(index));
        return index == MaximumVisibleCount - 1 ? "0" : (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
