using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

// The platform boundary supplies canonical folder paths; this policy never touches the filesystem.
public static class MediaLibraryPolicy
{
    public const int MaximumNameLength = 40;

    public static IReadOnlyList<MediaFolderEntry> Add(IReadOnlyList<MediaFolderEntry> entries,
        string canonicalPath, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath)) throw new ArgumentException("请选择媒体库文件夹。", nameof(canonicalPath));
        var path = canonicalPath.Trim();
        if (entries.Any(entry => SamePath(entry.Path, path)))
            throw new ArgumentException("该文件夹已经在媒体库中。", nameof(canonicalPath));
        if (string.IsNullOrWhiteSpace(name))
        {
            var components = path.Replace('/', '\\').TrimEnd('\\').Split('\\');
            name = components.LastOrDefault(component => component.Length > 0) ?? path;
            var stem = name.Length > MaximumNameLength ? name[..MaximumNameLength] : name;
            name = stem;
            for (var suffix = 2; entries.Any(entry => string.Equals(entry.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); suffix++)
            {
                var ending = $" ({suffix})";
                name = stem[..Math.Min(stem.Length, MaximumNameLength - ending.Length)] + ending;
            }
        }
        name = ValidateName(entries, name);
        return [.. entries, new("media:" + Guid.NewGuid().ToString("N"), name, path)];
    }

    public static IReadOnlyList<MediaFolderEntry> Rename(IReadOnlyList<MediaFolderEntry> entries,
        string entryId, string? name)
    {
        var entry = Find(entries, entryId);
        var renamed = entry with { Name = ValidateName(entries, name, entryId) };
        return entries.Select(candidate => candidate.Id == entry.Id ? renamed : candidate).ToArray();
    }

    public static IReadOnlyList<MediaFolderEntry> Remove(IReadOnlyList<MediaFolderEntry> entries, string entryId)
    {
        Find(entries, entryId);
        return entries.Where(entry => entry.Id != entryId).ToArray();
    }

    public static IReadOnlyList<MediaFolderEntry> Move(IReadOnlyList<MediaFolderEntry> entries,
        string entryId, int targetIndex)
    {
        var entry = Find(entries, entryId);
        if (targetIndex < 0 || targetIndex >= entries.Count)
            throw new ArgumentOutOfRangeException(nameof(targetIndex), "媒体库排序位置已不可用。");
        var result = entries.ToList();
        result.Remove(entry);
        result.Insert(targetIndex, entry);
        return result;
    }

    public static IReadOnlyList<MediaFolderEntry> MoveBy(IReadOnlyList<MediaFolderEntry> entries,
        string entryId, int offset)
    {
        var entry = Find(entries, entryId);
        var index = entries.ToList().IndexOf(entry);
        // Up/down actions at the end of the list are harmless, without wrapping to the opposite end.
        var target = (int)Math.Clamp((long)index + offset, 0, entries.Count - 1);
        return target == index ? entries : Move(entries, entryId, target);
    }

    private static MediaFolderEntry Find(IReadOnlyList<MediaFolderEntry> entries, string entryId) =>
        entries.FirstOrDefault(entry => entry.Id == entryId) ??
        throw new ArgumentException("所选媒体库入口已不存在，请重新选择。", nameof(entryId));

    private static string ValidateName(IReadOnlyList<MediaFolderEntry> entries, string? name, string? editingId = null)
    {
        name = name?.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入媒体库名称。");
        if (name.Length > MaximumNameLength) throw new ArgumentException($"媒体库名称最多 {MaximumNameLength} 个字符。");
        if (name.Any(char.IsControl)) throw new ArgumentException("媒体库名称不能包含换行或控制字符。");
        if (entries.Any(entry => entry.Id != editingId &&
            string.Equals(entry.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("已有同名媒体库入口，请使用其他名称。");
        return name;
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(first.Replace('/', '\\').TrimEnd('\\'), second.Replace('/', '\\').TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);
}
