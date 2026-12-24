using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public sealed record LayoutHistoryEntry(string Description, IReadOnlyList<(UserCustomization Before, UserCustomization After)> Changes)
{
    public IReadOnlyList<UserCustomization> Apply(IReadOnlyDictionary<string, UserCustomization> current, bool undo) => Changes.Select(change =>
    {
        var target = undo ? change.Before : change.After;
        var value = current.GetValueOrDefault(target.ItemId) ?? new(target.ItemId);
        return value with
        {
            Position = change.Before.Position != change.After.Position ? target.Position : value.Position,
            Hidden = change.Before.Hidden != change.After.Hidden ? target.Hidden : value.Hidden,
            CategoryId = change.Before.CategoryId != change.After.CategoryId ? target.CategoryId : value.CategoryId
        };
    }).ToArray();
}

public sealed class LayoutHistory(int capacity = 100)
{
    private readonly List<LayoutHistoryEntry> _undo = [], _redo = [];
    public LayoutHistoryEntry? Undo => _undo.LastOrDefault();
    public LayoutHistoryEntry? Redo => _redo.LastOrDefault();
    public void Record(string description, IReadOnlyDictionary<string, UserCustomization> current, IReadOnlyList<UserCustomization> changes)
    {
        var pairs = changes.Select(after => (Before: current.GetValueOrDefault(after.ItemId) ?? new UserCustomization(after.ItemId), After: after))
            .Where(p => p.Before.Position != p.After.Position || p.Before.Hidden != p.After.Hidden || p.Before.CategoryId != p.After.CategoryId).ToArray();
        if (pairs.Length == 0) return;
        _undo.Add(new(description, pairs)); _redo.Clear();
        if (_undo.Count > Math.Max(1, capacity)) _undo.RemoveAt(0);
    }
    public void Commit(bool undo)
    {
        var source = undo ? _undo : _redo; var destination = undo ? _redo : _undo;
        if (source.Count == 0) return;
        destination.Add(source[^1]); source.RemoveAt(source.Count - 1);
    }
    public void Clear() { _undo.Clear(); _redo.Clear(); }
}
