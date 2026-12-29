using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly LayoutHistory _layoutHistory = new();
    private bool _quickUndoShown;
    private long _quickUndoOpening;
    private bool CanChangeHistory => !IsSavingLayout && !IsLaunchPromptOpen && !IsApplicationSettingsOpen && !IsActivationPanelOpen &&
        Session.Stage != LauncherStage.Hidden;
    public bool ShowQuickUndo => _quickUndoShown && Session.Stage != LauncherStage.Hidden;
    public bool CanUndoLayout => CanChangeHistory && (IsEditing || IsSettingsOpen || ShowQuickUndo) && _layoutHistory.Undo is not null;
    public bool CanRedoLayout => CanChangeHistory && (IsEditing || IsSettingsOpen) && _layoutHistory.Redo is not null;
    public string UndoLayoutLabel => _layoutHistory.Undo is { } entry ? "撤销 · " + entry.Description : "撤销";
    public string RedoLayoutLabel => _layoutHistory.Redo is { } entry ? "重做 · " + entry.Description : "重做";
    public string ResetLayoutLabel => IsCategoryExpanded ? "恢复本分类高频自动排布" : "恢复分类默认位置";
    public bool CanResetLayout => CanChangeHistory && (IsEditing || IsSettingsOpen) && Session.Stage != LauncherStage.Search && ResetPositionRows().Length > 0;

    private UserCustomization[] ResetPositionRows() => _positions.Values.Where(p => p.Position is not null &&
        (IsCategoryExpanded ? LayoutCustomizations.IsApplicationPositionKey(p.ItemId, Session.ActiveCategoryId!) :
            _sourceCatalog.Categories.Any(c => LayoutCustomizations.CategoryKey(c.Id) == p.ItemId))).Select(p => p with { Position = null }).ToArray();

    private void RecordLayoutChange(string description, IReadOnlyList<UserCustomization> changes, long opening)
    {
        var previous = _layoutHistory.Undo;
        _layoutHistory.Record(description, _positions, changes);
        if (!ReferenceEquals(previous, _layoutHistory.Undo)) RevealQuickUndo(opening);
        NotifyHistory();
    }

    private void RevealQuickUndo(long opening)
    {
        if (opening == _quickUndoOpening && Session.Stage != LauncherStage.Hidden) _quickUndoShown = true;
    }

    public Task<bool> UndoLayoutAsync() => ApplyHistoryAsync(true);
    public Task<bool> RedoLayoutAsync() => ApplyHistoryAsync(false);
    private async Task<bool> ApplyHistoryAsync(bool undo)
    {
        if (!(undo ? CanUndoLayout : CanRedoLayout)) return false;
        var opening = _quickUndoOpening;
        var entry = (undo ? _layoutHistory.Undo : _layoutHistory.Redo)!;
        var changes = entry.Apply(_positions, undo);
        if (!await SaveHistoryChangesAsync(changes)) return false;
        _layoutHistory.Commit(undo); RevealQuickUndo(opening); NotifyHistory();
        Status = (undo ? "已撤销：" : "已重做：") + entry.Description; return true;
    }

    public async Task<bool> ResetLayoutAsync()
    {
        if (!CanResetLayout) return false;
        var changes = ResetPositionRows();
        var description = IsCategoryExpanded ? "恢复应用默认位置" : "恢复分类默认位置";
        var opening = _quickUndoOpening;
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            if (SaveLayoutAsync is not null) await SaveLayoutAsync(changes);
            else if (!IsDemo) throw new InvalidOperationException("存储尚未就绪。");
            RecordLayoutChange(description, changes, opening);
            foreach (var change in changes) _positions[change.ItemId] = change;
            RefreshProjection(); Rebuild(); Status = "已恢复默认位置，可撤销；分类归属、隐藏状态与应用设置保留。"; return true;
        }
        catch (Exception exception) { Status = "未恢复默认位置：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyHistory(); }
    }

    private async Task<bool> SaveHistoryChangesAsync(IReadOnlyList<UserCustomization> changes)
    {
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            if (SaveLayoutAsync is not null) await SaveLayoutAsync(changes);
            else if (!IsDemo) throw new InvalidOperationException("存储尚未就绪。");
            foreach (var change in changes) _positions[change.ItemId] = change;
            RefreshProjection(); Rebuild(); return true;
        }
        catch (Exception exception) { Status = "操作未保存，原布局与撤销记录保留：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); NotifyHistory(); }
    }

    private void NotifyHistory()
    {
        foreach (var name in new[] { nameof(ShowQuickUndo), nameof(CanUndoLayout), nameof(CanRedoLayout), nameof(UndoLayoutLabel), nameof(RedoLayoutLabel), nameof(CanResetLayout), nameof(ResetLayoutLabel) }) OnPropertyChanged(name);
    }
}
