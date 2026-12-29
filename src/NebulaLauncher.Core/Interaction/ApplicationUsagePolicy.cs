using System.Text.Json;
using System.Text.Json.Serialization;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Core.Interaction;

public sealed record ApplicationUsageRecord(int LaunchCount, DateTimeOffset LastUsedUtc)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public static class ApplicationUsagePolicy
{
    public const int MaximumEntries = 512;

    public static IReadOnlyDictionary<string, ApplicationUsageRecord> Normalize(
        IReadOnlyDictionary<string, ApplicationUsageRecord>? usage)
    {
        if (usage is null || usage.Count == 0)
            return new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal);
        var normalized = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal);
        foreach (var pair in usage)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null || pair.Value.LaunchCount <= 0) continue;
            var clampedCount = Math.Clamp(pair.Value.LaunchCount, 1, int.MaxValue);
            normalized[pair.Key] = pair.Value with { LaunchCount = clampedCount };
        }
        if (normalized.Count <= MaximumEntries) return normalized;
        return normalized
            .OrderByDescending(pair => pair.Value.LaunchCount)
            .ThenByDescending(pair => pair.Value.LastUsedUtc)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(MaximumEntries)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    public static IReadOnlyDictionary<string, ApplicationUsageRecord> RecordSuccessfulActivation(
        IReadOnlyDictionary<string, ApplicationUsageRecord>? current, string itemId, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return Normalize(current);
        var updated = new Dictionary<string, ApplicationUsageRecord>(Normalize(current), StringComparer.Ordinal);
        if (updated.TryGetValue(itemId, out var existing))
        {
            var nextCount = existing.LaunchCount >= int.MaxValue ? int.MaxValue : existing.LaunchCount + 1;
            var nextTime = utcNow > existing.LastUsedUtc ? utcNow : existing.LastUsedUtc;
            updated[itemId] = existing with { LaunchCount = nextCount, LastUsedUtc = nextTime };
        }
        else
        {
            updated[itemId] = new ApplicationUsageRecord(1, utcNow);
        }
        return Normalize(updated);
    }

    public static IReadOnlyList<LauncherItem> OrderByFrequency(
        IReadOnlyList<LauncherItem> items,
        IReadOnlyDictionary<string, ApplicationUsageRecord>? usage,
        IReadOnlyList<string>? recentIds = null,
        IComparer<string>? nameTieBreaker = null)
    {
        if (items.Count <= 1) return items;
        var recentRank = BuildRecentRank(recentIds);
        var indexed = new (LauncherItem Item, int Index, int Count, DateTimeOffset LastUsed, int RecentRank)[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var count = 0;
            var lastUsed = DateTimeOffset.MinValue;
            if (usage is not null && usage.TryGetValue(item.Id, out var record) && record is not null && record.LaunchCount > 0)
            {
                count = record.LaunchCount;
                lastUsed = record.LastUsedUtc;
            }
            var recent = recentRank.TryGetValue(item.Id, out var rank) ? rank : int.MaxValue;
            indexed[i] = (item, i, count, lastUsed, recent);
        }

        Array.Sort(indexed, (left, right) =>
        {
            var byCount = right.Count.CompareTo(left.Count);
            if (byCount != 0) return byCount;
            var byLastUsed = right.LastUsed.CompareTo(left.LastUsed);
            if (byLastUsed != 0) return byLastUsed;
            var byRecent = left.RecentRank.CompareTo(right.RecentRank);
            if (byRecent != 0) return byRecent;
            if (nameTieBreaker is not null)
            {
                var byName = nameTieBreaker.Compare(left.Item.Name, right.Item.Name);
                if (byName != 0) return byName;
            }
            return left.Index.CompareTo(right.Index);
        });

        var ordered = new LauncherItem[indexed.Length];
        for (var i = 0; i < indexed.Length; i++) ordered[i] = indexed[i].Item;
        return ordered;
    }

    private static Dictionary<string, int> BuildRecentRank(IReadOnlyList<string>? recentIds)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (recentIds is null) return map;
        for (var i = 0; i < recentIds.Count; i++)
        {
            var id = recentIds[i];
            if (!string.IsNullOrWhiteSpace(id) && !map.ContainsKey(id)) map[id] = i;
        }
        return map;
    }
}
