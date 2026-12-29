using System.ComponentModel;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed record RecentApplicationEntry(int Slot, LauncherItem Item, Category Category)
{
    public string Id => Item.Id;
    public string Name => Item.Name;
    public string NumberLabel => RecentApplicationsPolicy.ShortcutLabel(Slot);
    public SceneTile Tile { get; } = new(Item.Id, Item.Name, "", Category.Accent,
        new(Item.Id, new(0, 0), 24), false, false, Item);
}

public sealed partial class MainViewModel
{
    private IReadOnlyList<RecentApplicationEntry> _recentApplications = [];
    private Task _recentSaveTask = Task.CompletedTask;
    private long _recentSaveRevision;
    private string _recentSaveError = "";
    public Func<IReadOnlyList<string>, Task>? SaveRecentApplications { get; set; }
    public Func<IReadOnlyDictionary<string, ApplicationUsageRecord>, Task>? SaveApplicationUsage { get; set; }
    public Func<IReadOnlyList<string>, IReadOnlyDictionary<string, ApplicationUsageRecord>, Task>? SaveActivationHistory { get; set; }
    public Func<DateTimeOffset>? ClockUtc { get; set; }
    public IReadOnlyList<RecentApplicationEntry> RecentApplications => _recentApplications;
    public bool HasRecentApplications => RecentApplications.Count > 0;
    public bool CanActivateRecentApplications => IsSceneInteractive && !IsEditing && !IsSavingLayout &&
        Session.Stage is LauncherStage.Overview or LauncherStage.Category or LauncherStage.Search;
    public double RecentTileDiameter => ApplicationTileDiameter;
    public double RecentCellWidth => RecentTileDiameter + 8;
    public double RecentRailHeight => RecentRailHeightFor(RecentTileDiameter);
    public double RecentTopInset => RecentRailHeight + 4;
    private static double RecentRailHeightFor(double diameter) => Math.Max(56, diameter + 4);
    private double StableOverviewTopInset => Math.Max(RecentTopInset, RecentRailHeightFor(MaximumApplicationTileDiameter) + 4);
    public string RecentShortcutNotice => Enum.GetValues<SceneShortcutCommand>().Any(command =>
        IsUnmodifiedRecentDigit(Settings.SceneShortcuts.Get(command)))
        ? "部分数字被原快捷键占用，可在快捷键设置中调整。" : "1–9、0 打开对应应用；只记录成功打开或切回的应用。";

    private static bool IsUnmodifiedRecentDigit(HotkeyGesture gesture) => gesture.Modifiers == 0 &&
        gesture.VirtualKey is >= 0x30 and <= 0x39 or >= 0x60 and <= 0x69;

    public Task<bool> ActivateRecentApplicationAsync(int index) => index >= 0 && index < RecentApplications.Count
        ? ActivateRecentApplicationAsync(RecentApplications[index].Id) : Task.FromResult(false);

    public async Task<bool> ActivateRecentApplicationAsync(string itemId)
    {
        if (!CanActivateRecentApplications || !RecentApplications.Any(entry => entry.Id == itemId)) return false;
        var item = _catalog.Items.FirstOrDefault(current => current.Id == itemId);
        if (item is null) return false;
        await PrepareActivationAsync(item);
        return true;
    }

    private void RefreshRecentApplications()
    {
        _recentApplications = RecentApplicationsPolicy.Project(Settings.RecentApplicationIds, _catalog)
            .Select((item, index) => new RecentApplicationEntry(index, item,
                _catalog.Categories.First(category => category.Id == item.CategoryId))).ToArray();
        foreach (var name in new[] { nameof(RecentApplications), nameof(HasRecentApplications), nameof(CanActivateRecentApplications),
            nameof(RecentTileDiameter), nameof(RecentCellWidth), nameof(RecentRailHeight), nameof(RecentTopInset), nameof(RecentShortcutNotice) }) OnPropertyChanged(name);
    }

    private void RecordRecentApplication(LauncherItem item)
    {
        var history = RecentApplicationsPolicy.RecordSuccessfulActivation(Settings.RecentApplicationIds, item.Id);
        var usage = ApplicationUsagePolicy.RecordSuccessfulActivation(
            Settings.ApplicationUsage, item.Id, ClockUtc?.Invoke() ?? DateTimeOffset.UtcNow);
        Settings = Settings with { RecentApplicationIds = history, ApplicationUsage = usage };
        RefreshRecentApplications();
        var revision = ++_recentSaveRevision;
        _recentSaveTask = PersistRecentApplicationsAsync(history, usage, revision, _recentSaveTask);
    }

    private async Task PersistRecentApplicationsAsync(
        IReadOnlyList<string> history,
        IReadOnlyDictionary<string, ApplicationUsageRecord> usage,
        long revision,
        Task previous)
    {
        await previous;
        await _appearanceSaveGate.WaitAsync();
        try
        {
            if (SaveActivationHistory is not null)
            {
                await SaveActivationHistory(history, usage);
            }
            else if (SaveRecentApplications is not null || SaveApplicationUsage is not null)
            {
                if (SaveRecentApplications is not null) await SaveRecentApplications(history);
                if (SaveApplicationUsage is not null) await SaveApplicationUsage(usage);
            }
            else if (!IsDemo) throw new InvalidOperationException("设置存储尚未就绪。");
            if (revision == _recentSaveRevision) _recentSaveError = "";
        }
        catch (Exception)
        {
            if (revision == _recentSaveRevision)
            {
                _recentSaveError = "最近使用记录未能保存；本次运行仍可使用，下次启动可能恢复旧记录。";
                if (Session.Stage != LauncherStage.Hidden) Status = _recentSaveError;
            }
        }
        finally { _appearanceSaveGate.Release(); }
    }

    public async Task FlushRecentApplicationsAsync()
    {
        Task pending;
        do { pending = _recentSaveTask; await pending; }
        while (!ReferenceEquals(pending, _recentSaveTask));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsSceneInteractive) or nameof(IsEditing) or nameof(IsSavingLayout))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanActivateRecentApplications)));
        if (e.PropertyName == nameof(KeyboardInstructions))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(RecentShortcutNotice)));
        if (e.PropertyName is nameof(IsSettingsOpen) or nameof(IsSavingLayout) or nameof(IsSavingShortcuts) or nameof(IsRecordingShortcut))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanAdjustApplicationSize)));
        if (e.PropertyName is nameof(IsSettingsOpen) or nameof(IsWidgetLibraryOpen) or nameof(IsSavingLayout) or nameof(IsSavingShortcuts) or nameof(IsRecordingShortcut))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanChangeAuxiliaryFeatures)));
        if (e.PropertyName is nameof(IsSettingsOpen) or nameof(IsWidgetLibraryOpen) or nameof(IsSavingLayout) or nameof(IsSavingShortcuts))
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanApplyShortcuts)));
    }
}
