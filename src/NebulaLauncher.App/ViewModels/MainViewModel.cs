using CommunityToolkit.Mvvm.ComponentModel;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed record SceneTile(string Id, string Name, string Detail, string Accent, TilePlacement Placement,
    bool IsCategory, bool IsSelected, LauncherItem? Item = null);

public sealed record TileMove(LayoutPoint Center, IReadOnlyList<UserCustomization> Changes);
public sealed record CategoryEntry(string Id, string Name, string Accent, string Detail);
public sealed record HiddenEntry(string Key, string Name, bool IsCategory)
{
    public string Label => (IsCategory ? "分类 · " : "应用 · ") + Name;
}

public sealed partial class MainViewModel : ObservableObject
{
    private const double MinimumExpandableCategoryRadius = 24;
    private readonly ILayoutEngine _layout;
    private readonly IApplicationLauncher _launcher;
    private CatalogSnapshot _catalog;
    private CatalogSnapshot _sourceCatalog;
    private Viewport _viewport = new(1280, 552);
    private string _status = "";
    private string _hotkeyStatus = "";
    private LayoutPoint? _anchor;
    private double _selectedCategoryRadius;
    private readonly Dictionary<string, UserCustomization> _positions;
    private bool _isEditing;
    private bool _isSavingLayout;
    private bool _isSettingsOpen;
    private string _screenFlipStatus = "首次翻转鼠标所在屏幕，再次恢复同一屏幕。";
    private string _screenLockStatus = "临时锁定所有屏幕，再次按快捷键解锁。";
    private string _buildStatus = "验证宿主";
    private string _diagnosticsPath = "";
    private double _transparencyPercent;
    private readonly SemaphoreSlim _appearanceSaveGate = new(1, 1);

    public MainViewModel(CatalogSnapshot catalog, LauncherSettings settings, ILayoutEngine layout,
        IApplicationLauncher launcher, bool isDemo, IReadOnlyList<UserCustomization>? customizations = null,
        INetworkEnvironment? networkEnvironment = null, ISecretProtector? secretProtector = null,
        IInputMethodController? inputMethods = null, IApplicationInputResolver? inputResolver = null, IApplicationRuntime? runtime = null)
    {
        _sourceCatalog = catalog;
        _catalog = CatalogProjector.Apply(catalog, customizations ?? []);
        settings.Validate();
        Settings = settings;
        InitializeApplicationSizing();
        InitializeAuxiliaryFeatures();
        InitializeComponents();
        InitializeSkin();
        _transparencyPercent = settings.TransparencyPercent;
        _layout = layout;
        _launcher = launcher;
        IsDemo = isDemo;
        _inputMethods = inputMethods; _inputResolver = inputResolver;
        _runtime = runtime;
        _positions = (customizations ?? []).ToDictionary(x => x.ItemId, StringComparer.Ordinal);
        Network = new NetworkSettingsViewModel(settings.ProxyConnection, networkEnvironment ?? new UnavailableNetworkEnvironment(),
            secretProtector, SaveProxyConnectionAsync, SaveNetworkRuleAsync);
        RefreshNetworkApplications();
        RefreshRecentApplications();
    }

    public LauncherSettings Settings { get; private set; }
    public double TransparencyPercent => _transparencyPercent;
    public double SceneOpacity => 1 - TransparencyPercent / 100;
    public Func<double, Task>? SaveTransparencyAsync { get; set; }
    public IReadOnlyList<HiddenEntry> HiddenEntries => _sourceCatalog.Categories
        .Where(c => _positions.GetValueOrDefault(VisibilityCustomizations.CategoryKey(c.Id))?.Hidden == true)
        .Select(c => new HiddenEntry(VisibilityCustomizations.CategoryKey(c.Id), c.Name, true))
        .Concat(_sourceCatalog.Items.Where(i => _positions.GetValueOrDefault(i.Id)?.Hidden == true)
            .Select(i => new HiddenEntry(i.Id, _positions.GetValueOrDefault(i.Id)?.DisplayName ?? i.Name, false))).ToArray();
    public string HiddenButtonLabel => $"已移除（{HiddenEntries.Count}）";
    public string HiddenEmptyText => HiddenEntries.Count == 0 ? "没有已移除的图标" : "选中项目后恢复；若所属分类也被移除，请同时恢复分类。";
    public IReadOnlyList<CategoryEntry> ManagedCategories => _catalog.Categories.Select(c => new CategoryEntry(c.Id, c.Name, c.Accent,
        $"{_catalog.Items.Count(i => i.CategoryId == c.Id)} 个应用 · " + (c.Id.StartsWith("custom:", StringComparison.Ordinal) ? "自定义" :
            FunctionalCategories.IsAutomatic(c) ? "自动分类" : c.Id == "manual" ? "手动导入" : IsDemo ? "示例分类" : "分类"))).ToArray();
    public string CatalogSummary => $"{_catalog.Categories.Count} 个分类  ·  {_catalog.Items.Count} 个应用";
    public string EditingScope => Session.Stage == LauncherStage.Category ? $"整理“{Heading}”中的应用" : "整理分类位置";
    public bool IsCategoryExpanded => Session.Stage == LauncherStage.Category;
    public string LayoutActionLabel => IsEditing ? "继续调整布局" : IsCategoryExpanded ? "调整应用位置" : "调整分类位置";
    public bool IsSettingsOpen => _isSettingsOpen;
    public bool IsSceneInteractive => !_mediaOpening && !IsWidgetLibraryOpen && !IsSettingsOpen && !IsLaunchPromptOpen && !IsApplicationSettingsOpen && !IsActivationPanelOpen;
    public string ScreenFlipStatus { get => _screenFlipStatus; set => SetProperty(ref _screenFlipStatus, value); }
    public string ScreenLockStatus { get => _screenLockStatus; set => SetProperty(ref _screenLockStatus, value); }
    public string BuildStatus { get => _buildStatus; set => SetProperty(ref _buildStatus, value); }
    public string DiagnosticsPath { get => _diagnosticsPath; set => SetProperty(ref _diagnosticsPath, value); }
    public IReadOnlyList<Category> TransferCategories => _sourceCatalog.Categories.Where(c =>
        c.Id != Session.ActiveCategoryId && _positions.GetValueOrDefault(VisibilityCustomizations.CategoryKey(c.Id))?.Hidden != true).ToArray();
    public LauncherSession Session { get; } = new();
    public bool IsDemo { get; }
    public bool IsEditing => _isEditing;
    public bool IsSavingLayout => _isSavingLayout;
    public bool CanEditLayout => !_isSavingLayout && !IsLaunchPromptOpen && !IsActivationPanelOpen;
    public string EditButtonLabel => IsEditing ? "完成调整" : "调整布局";
    public Func<IReadOnlyList<UserCustomization>, Task>? SaveLayoutAsync { get; set; }
    public Func<CatalogSnapshot, Task>? SaveCatalogAsync { get; set; }
    public string ModeLabel => IsDemo ? "交互预览 · 演示数据" : "本地应用";
    public string HotkeyLabel => Settings.Hotkey.ToString();
    public string HotkeyStatus { get => _hotkeyStatus; set => SetProperty(ref _hotkeyStatus, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public string Heading => Session.Stage == LauncherStage.Search ? $"{SearchLabel} · {Tiles.Count} 个应用" : Session.Stage == LauncherStage.Category
        ? _catalog.Categories.First(x => x.Id == Session.ActiveCategoryId).Name : "选择一个分类";
    public string Subheading => IsEditing
        ? Session.Stage == LauncherStage.Category
            ? "左键拖动应用 · 自动吸附蜂窝格，重叠时交换 · 拖动中右键或 Esc 取消"
            : "左键拖动分类 · 可分步调整位置 · 完成后可展开分类、调整应用"
        : Session.Stage == LauncherStage.Search ? $"同检索键下一项 · Shift 反向 · {NavigationKeysLabel} 选择 · {Settings.SceneShortcuts.Activate} 打开 · {Settings.SceneShortcuts.Back} 返回"
        : Session.Stage == LauncherStage.Category
        ? $"{NavigationKeysLabel} 选择 · {Settings.SceneShortcuts.Activate} 或点击打开 · 右键图标配置 · 空白右键返回"
        : $"悬停或 {NavigationKeysLabel} 选择分类 · {Settings.SceneShortcuts.Activate} 展开 · A–Z / ; 检索 · 空白右键隐藏";
    public string NavigationKeysLabel => new[] { SceneShortcutCommand.Left, SceneShortcutCommand.Right, SceneShortcutCommand.Up, SceneShortcutCommand.Down }
        .All(command => ShortcutConfiguration.Same(Settings.SceneShortcuts.Get(command), ShortcutConfiguration.Defaults.Scene.Get(command)))
        ? "方向键" : string.Join(" / ", new[] { Settings.SceneShortcuts.Left, Settings.SceneShortcuts.Right,
            Settings.SceneShortcuts.Up, Settings.SceneShortcuts.Down }.Select(gesture => gesture.ToString()));
    public string KeyboardInstructions => $"A–Z 按首字母检索，; 检索数字/符号开头；重复检索键选下一项，Shift + 同键选上一项；{NavigationKeysLabel} 选择，上下可跨分类；{Settings.SceneShortcuts.Activate} 打开，{Settings.SceneShortcuts.Back} 返回总览；{Settings.SceneShortcuts.PageUp} / {Settings.SceneShortcuts.PageDown} 翻页。";
    public IReadOnlyList<SceneTile> Tiles { get; private set; } = [];
    public Viewport Extent { get; private set; }
    public LayoutPoint? ExpansionAnchor => _anchor;
    public event EventHandler? SceneChanged;
    public event EventHandler? HideRequested;

    public void Open()
    {
        CloseWidgetLibrary();
        _mediaOpeningGeneration++;
        ResetKeyboardSelection();
        CancelPendingLaunch();
        CloseApplicationSettings(true);
        CloseSettings();
        SetEditing(false);
        Session.Open();
        _anchor = null;
        Status = IsDemo ? "演示项目仅用于验证布局，不会启动外部应用。" + (LastActivationStatus.Length > 0 ? " " + LastActivationStatus : "") : LastActivationStatus;
        if (_recentSaveError.Length > 0) Status += " " + _recentSaveError;
        Rebuild();
        _ = RefreshRuntimeStateAsync();
    }

    public void Back() => Open();

    public void SecondaryAction()
    {
        if (Session.Stage is LauncherStage.Category or LauncherStage.Search) Back();
        else if (Session.Stage == LauncherStage.Overview) Hide();
    }

    public void Hide()
    {
        CloseWidgetLibrary();
        _mediaOpeningGeneration++;
        _quickUndoOpening++; _quickUndoShown = false;
        ResetKeyboardSelection();
        CancelPendingLaunch();
        CloseApplicationSettings(true);
        CloseSettings();
        SetEditing(false);
        Session.Hide();
        NotifyHistory();
        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    public void SetViewport(Viewport viewport)
    {
        if (viewport.Width < 200 || viewport.Height < 200 ||
            Math.Abs(viewport.Width - _viewport.Width) < 0.5 && Math.Abs(viewport.Height - _viewport.Height) < 0.5) return;
        _viewport = viewport;
        if (Session.Stage == LauncherStage.Category)
        {
            var placement = ArrangeCategories()
                .Tiles.First(x => x.Id == Session.ActiveCategoryId);
            // A compact resize may shrink the label, but must not close an existing category or its settings.
            // The minimum size check applies only when initially expanding an overview category.
            _anchor = placement.Center;
            _selectedCategoryRadius = placement.Radius;
        }
        Rebuild();
    }

    public void SetCatalog(CatalogSnapshot catalog)
    {
        CancelPendingLaunch();
        CloseApplicationSettings(true);
        ReplaceCatalog(catalog);
        RefreshProjection();
        if (Session.Stage != LauncherStage.Hidden)
        {
            SetEditing(false); Session.Open(); _anchor = null; Rebuild();
        }
    }

    private void ReplaceCatalog(CatalogSnapshot catalog)
    {
        var currentIds = catalog.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        // Keep removed shortcut entrances for the next opening's read-only missing-file check.
        // A restored/replaced ID is represented by the current item, never by its former path.
        MissingShortcutReferences = MissingShortcutReferences
            .Where(item => item.Target.Kind == LaunchTargetKind.Shortcut && !currentIds.Contains(item.Id))
            .Concat(_sourceCatalog.Items.Where(item => item.Target.Kind == LaunchTargetKind.Shortcut && !currentIds.Contains(item.Id)))
            .GroupBy(item => item.Id, StringComparer.Ordinal).Select(group => group.Last()).ToArray();
        _sourceCatalog = catalog;
    }

    private void RefreshProjection()
    {
        _catalog = CatalogProjector.Apply(_sourceCatalog, _positions.Values.ToArray());
        if (Session.Stage == LauncherStage.Category && !_catalog.Categories.Any(c => c.Id == Session.ActiveCategoryId))
        { Session.Open(); _anchor = null; }
        OnPropertyChanged(nameof(HiddenEntries));
        OnPropertyChanged(nameof(HiddenButtonLabel));
        OnPropertyChanged(nameof(HiddenEmptyText));
        OnPropertyChanged(nameof(ManagedCategories));
        OnPropertyChanged(nameof(CatalogSummary));
        RefreshNetworkApplications();
        RefreshRecentApplications();
        InputBindingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool OpenSettings()
    {
        if (IsWidgetLibraryOpen) return false;
        if (_mediaOpening || IsSavingLayout || IsLaunchPromptOpen || IsActivationPanelOpen || IsApplicationSettingsOpen || Session.Stage == LauncherStage.Hidden) return false;
        if (SetProperty(ref _isSettingsOpen, true, nameof(IsSettingsOpen))) _wallpaperEditorGeneration++;
        NotifyWallpaper();
        NotifySkin();
        NotifyHistory();
        NotifyBackup();
        NotifySources();
        NotifyMediaLibrary();
        NotifyShortcuts();
        ReadAutoStart();
        ReadTaskbarPinning();
        OnPropertyChanged(nameof(IsSceneInteractive));
        return true;
    }

    public void CloseSettings()
    {
        if (!SetProperty(ref _isSettingsOpen, false, nameof(IsSettingsOpen))) return;
        _wallpaperEditorGeneration++;
        NotifyWallpaper();
        NotifySkin();
        NotifyHistory();
        CancelBackupPreview(); NotifyBackup();
        NotifyAutoStart();
        NotifyTaskbarPinning();
        NotifySources();
        NotifyMediaLibrary();
        NotifyShortcuts();
        OnPropertyChanged(nameof(IsSceneInteractive));
    }

    public async Task<bool> AddCategoryAsync(string? name)
    {
        if (IsSavingLayout || Session.Stage == LauncherStage.Hidden) return false;
        _isSavingLayout = true;
        NotifySavingLayout();
        try
        {
            var category = CustomCategories.Create(_sourceCatalog, name);
            var updated = _sourceCatalog with { Categories = [.. _sourceCatalog.Categories, category] };
            if (SaveCatalogAsync is not null) await SaveCatalogAsync(updated);
            else if (!IsDemo) throw new InvalidOperationException("分类存储尚未就绪。");
            _sourceCatalog = updated;
            RefreshProjection(); Rebuild();
            Status = $"已新增“{category.Name}”，可在分类内调整布局时把应用拖入。" +
                (IsDemo ? "演示模式只在本次运行保留。" : "");
            return true;
        }
        catch (Exception exception) { Status = $"未新增分类：{exception.Message}"; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }

    public Task<bool> RemoveTileAsync(SceneTile tile)
    {
        if (!IsEditing || IsSettingsOpen || IsSavingLayout || tile.IsSelected || !Tiles.Any(t => ReferenceEquals(t, tile)))
            return Task.FromResult(false);
        var key = tile.IsCategory ? VisibilityCustomizations.CategoryKey(tile.Id) : tile.Id;
        return SetHiddenAsync(key, true);
    }

    public Task<bool> RestoreEntryAsync(HiddenEntry entry) => (!IsEditing && !IsSettingsOpen) || IsSavingLayout ||
        !HiddenEntries.Any(e => e.Key == entry.Key) ? Task.FromResult(false) : SetHiddenAsync(entry.Key, false);

    public async Task<bool> MoveToCategoryAsync(SceneTile tile, string categoryId)
    {
        if (!IsEditing || IsSettingsOpen || IsSavingLayout || tile.IsCategory || tile.Item is null || !Tiles.Any(t => ReferenceEquals(t, tile)) ||
            !TransferCategories.Any(c => c.Id == categoryId)) return false;
        var change = (_positions.GetValueOrDefault(tile.Id) ?? new UserCustomization(tile.Id)) with { CategoryId = categoryId };
        var opening = _quickUndoOpening;
        _isSavingLayout = true;
        NotifySavingLayout();
        try
        {
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException("自定义存储尚未就绪。");
            RecordLayoutChange("移动应用分类", [change], opening);
            _positions[tile.Id] = change;
            RefreshProjection(); Rebuild();
            Status = $"已将“{tile.Name}”移到“{_sourceCatalog.Categories.First(c => c.Id == categoryId).Name}”。";
            return true;
        }
        catch (Exception exception) { Status = $"分类未保存，已保留原归属：{exception.Message}"; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }

    private async Task<bool> SetHiddenAsync(string key, bool hidden)
    {
        var change = (_positions.GetValueOrDefault(key) ?? new UserCustomization(key)) with { Hidden = hidden };
        var opening = _quickUndoOpening;
        _isSavingLayout = true;
        NotifySavingLayout();
        try
        {
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException("自定义存储尚未就绪。");
            RecordLayoutChange(hidden ? "移除图标" : "恢复图标", [change], opening);
            _positions[key] = change;
            RefreshProjection();
            Rebuild();
            Status = hidden ? "已从启动器移除，可在“已移除”中恢复。原文件和程序仍保留。" : "已恢复；若所属分类也被移除，请同时恢复分类。";
            return true;
        }
        catch (Exception exception) { Status = $"操作未保存，已保留原状态：{exception.Message}"; return false; }
        finally
        {
            _isSavingLayout = false;
            NotifySavingLayout();
        }
    }

    public async Task SetTransparencyAsync(double percent)
    {
        if (!double.IsFinite(percent)) return;
        percent = Math.Round(Math.Clamp(percent, 0, 80));
        SetTransparencyPreview(percent);
        await _appearanceSaveGate.WaitAsync();
        try
        {
            // Coalesce queued slider changes; only the latest preview still needs saving.
            if (percent != TransparencyPercent || percent == Settings.TransparencyPercent) return;
            if (SaveTransparencyAsync is not null) await SaveTransparencyAsync(percent);
            else if (!IsDemo) throw new InvalidOperationException("设置存储尚未就绪。");
            Settings = Settings with { TransparencyPercent = percent };
        }
        catch (Exception exception)
        {
            if (percent == TransparencyPercent) SetTransparencyPreview(Settings.TransparencyPercent);
            Status = $"透明度未保存：{exception.Message}";
        }
        finally { _appearanceSaveGate.Release(); }
    }

    private void SetTransparencyPreview(double percent)
    {
        if (!SetProperty(ref _transparencyPercent, percent, nameof(TransparencyPercent))) return;
        OnPropertyChanged(nameof(SceneOpacity));
    }

    public async Task FlushAppearanceAsync()
    {
        await FlushRecentApplicationsAsync();
        await _appearanceSaveGate.WaitAsync();
        _appearanceSaveGate.Release();
    }

    internal bool HasPendingPersistenceFailure => _recentSaveError.Length > 0;

    public void Expand(string categoryId)
    {
        if (IsEditing || !IsSceneInteractive || IsSavingLayout) return;
        var tile = Tiles.FirstOrDefault(x => x.IsCategory && x.Id == categoryId);
        if (tile is null) return;
        if (tile.Placement.Radius < MinimumExpandableCategoryRadius) { Status = "分类过于密集，请调整分类数量或布局参数。"; return; }
        if (!Session.Expand(categoryId)) return;
        _anchor = tile.Placement.Center;
        _selectedCategoryRadius = tile.Placement.Radius;
        Status = "";
        Rebuild();
    }

    public void Activate(SceneTile tile) => _ = ActivateAsync(tile);

    public async Task ActivateAsync(SceneTile tile)
    {
        if (IsEditing || !IsSceneInteractive || IsSavingLayout) return;
        if (Session.Stage == LauncherStage.Hidden || !Tiles.Any(x => ReferenceEquals(x, tile))) return;
        if (tile.IsSelected) return;
        if (tile.IsCategory) Expand(tile.Id);
        else if (tile.Item is not null) await PrepareActivationAsync(tile.Item);
    }

    public void ToggleEditing()
    {
        if (!IsSceneInteractive || IsSavingLayout || Session.Stage is LauncherStage.Hidden or LauncherStage.Search) return;
        SetEditing(!IsEditing);
        Status = IsEditing ? "调整后自动保存。" + (IsDemo ? "演示模式只在本次运行保留。" : "") : "";
        Rebuild();
    }

    private void SetEditing(bool value)
    {
        if (!SetProperty(ref _isEditing, value, nameof(IsEditing))) return;
        NotifyHistory();
        OnPropertyChanged(nameof(EditButtonLabel));
        NotifyMediaLibrary();
        OnPropertyChanged(nameof(Subheading));
        OnPropertyChanged(nameof(LayoutActionLabel));
    }

    private LayoutResult ArrangeCategories()
    {
        var ids = _catalog.Categories.Select(x => x.Id).ToArray();
        var options = SceneLayoutOptions;
        // Reserve the supported recent-row size for automatic overview placement, so resizing
        // application tiles never makes its categories jump or shrink on an ordinary viewport.
        var overviewOptions = options with { TopInset = StableOverviewTopInset };
        var automatic = _layout.ArrangeCategories(ids, _viewport, overviewOptions);
        // On a genuinely compact screen, reclaim unused row space before making a category
        // too small to expand. Keep the actual clip, physical center and persisted coordinates.
        if (options.TopInset < overviewOptions.TopInset && automatic.Tiles.Any(tile => tile.Radius < MinimumExpandableCategoryRadius))
            automatic = _layout.ArrangeCategories(ids, _viewport, options);
        return EditableLayout.ApplyCategories(automatic, LayoutCustomizations.Positions(ids, _positions), options);
    }

    private LayoutOptions ExpandedOptions => SceneLayoutOptions;

    public TileMove? PreviewMove(SceneTile tile, LayoutPoint point)
    {
        if (!IsEditing || IsSettingsOpen || IsSavingLayout || tile.IsSelected || !Tiles.Any(t => ReferenceEquals(t, tile)) ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y)) return null;
        if (tile.IsCategory)
        {
            var checkedMove = CheckCategoryMove(tile, point);
            if (checkedMove.Check.Issue != CategoryPlacementIssue.None) return null;
            point = checkedMove.Point;
            return new(point, [new(LayoutCustomizations.CategoryKey(tile.Id),
                Position: new(point.X / _viewport.Width, point.Y / _viewport.Height))]);
        }
        var options = ExpandedOptions;
        var anchor = _anchor!.Value;
        var cell = EditableLayout.ToCell(point, anchor, options);
        var center = EditableLayout.FromCell(cell, anchor, options);
        if (!EditableLayout.CellFits(cell, anchor, Extent.Width, options) ||
            center.Y > Extent.Height + options.ApplicationRadius * 3) return null;
        var categoryId = Session.ActiveCategoryId!;
        List<UserCustomization> changes = [new(LayoutCustomizations.ApplicationKey(categoryId, tile.Id), Position: cell)];
        var occupied = Tiles.FirstOrDefault(t => !t.IsCategory && t.Id != tile.Id &&
            EditableLayout.ToCell(t.Placement.Center, anchor, options) == cell);
        if (occupied is not null)
            changes.Add(new(LayoutCustomizations.ApplicationKey(categoryId, occupied.Id),
                Position: EditableLayout.ToCell(tile.Placement.Center, anchor, options)));
        return new(center, changes);
    }

    private (LayoutPoint Point, CategoryPlacementCheck Check) CheckCategoryMove(SceneTile tile, LayoutPoint point)
    {
        var marginX = Math.Sqrt(3) * tile.Placement.Radius / 2 + Settings.Layout.Padding;
        var marginY = tile.Placement.Radius + Settings.Layout.Padding;
        var left = SceneLayoutOptions.LeftInset + marginX;
        point = new(Math.Clamp(point.X, left, Math.Max(left, _viewport.Width - marginX)),
            Math.Clamp(point.Y, marginY, Math.Max(marginY, _viewport.Height - marginY)));
        var placements = Tiles.Select(t => ReferenceEquals(t, tile) ? t.Placement with { Center = point } : t.Placement).ToArray();
        return (point, EditableLayout.CheckCategories(placements, _viewport, SceneLayoutOptions));
    }

    public string MoveRejectionReason(SceneTile tile, LayoutPoint point)
    {
        if (!tile.IsCategory) return "该蜂窝格超出范围或属于分类标签，请换一个位置。";
        var check = CheckCategoryMove(tile, point).Check;
        string Name(string? id) => Tiles.FirstOrDefault(t => t.Id == id)?.Name ?? "其他分类";
        return check.Issue switch
        {
            CategoryPlacementIssue.CenterReserved => "请留出中央鼠标起点。",
            CategoryPlacementIssue.Overlap => $"与“{Name(check.CategoryId == tile.Id ? check.OtherId : check.CategoryId)}”距离太近，请稍微移开。",
            CategoryPlacementIssue.OutsideBounds => "图标不能超出场景边界或进入左侧媒体库区域。",
            _ => "当前无法移动，请重新进入调整布局。"
        };
    }

    public async Task<bool> MoveTileAsync(SceneTile tile, LayoutPoint point)
    {
        var move = PreviewMove(tile, point);
        if (move is null) { Status = MoveRejectionReason(tile, point); return false; }
        if (move.Center.DistanceTo(tile.Placement.Center) < 0.01) return false;
        var changes = move.Changes.Select(c => (_positions.GetValueOrDefault(c.ItemId) ?? c) with { Position = c.Position }).ToArray();
        var opening = _quickUndoOpening;
        _isSavingLayout = true;
        NotifySavingLayout();
        Status = "正在保存位置…";
        try
        {
            if (SaveLayoutAsync is not null) await SaveLayoutAsync(changes);
            else if (!IsDemo) throw new InvalidOperationException("布局存储尚未就绪。");
        }
        catch (Exception exception)
        {
            Status = $"位置未保存，已保留原布局：{exception.Message}";
            return false;
        }
        finally
        {
            _isSavingLayout = false;
            NotifySavingLayout();
        }
        RecordLayoutChange(tile.IsCategory ? "移动分类" : changes.Length > 1 ? "交换应用位置" : "移动应用", changes, opening);
        foreach (var change in changes) _positions[change.ItemId] = change;
        Rebuild();
        Status = IsDemo ? "位置已调整；演示模式在退出程序后恢复。" : "位置已保存。";
        return true;
    }

    private void Rebuild()
    {
        RefreshRecentApplications();
        if (Session.Stage == LauncherStage.Hidden) return;
        if (Session.Stage == LauncherStage.Search)
        {
            RebuildSearch();
        }
        else if (Session.Stage == LauncherStage.Overview)
        {
            var result = ArrangeCategories();
            Tiles = result.Tiles.Select(placement =>
            {
                var category = _catalog.Categories.First(x => x.Id == placement.Id);
                return new SceneTile(category.Id, category.Name, $"{_catalog.Items.Count(x => x.CategoryId == category.Id):D2} 个应用",
                    category.Accent, placement, true, false);
            }).ToArray();
            Extent = result.Extent;
        }
        else
        {
            var category = _catalog.Categories.First(x => x.Id == Session.ActiveCategoryId);
            var items = ApplicationUsagePolicy.OrderByFrequency(
                _catalog.Items.Where(x => x.CategoryId == category.Id).ToArray(),
                Settings.ApplicationUsage, Settings.RecentApplicationIds);
            var expandedOptions = ExpandedOptions;
            var ids = items.Select(x => x.Id).ToArray();
            var result = EditableLayout.ArrangeApplications(_layout, ids, _anchor!.Value, _viewport, expandedOptions,
                LayoutCustomizations.Positions(ids, _positions, category.Id));
            var byId = items.ToDictionary(x => x.Id);
            var selected = new SceneTile(category.Id, category.Name, $"{items.Count} 个应用", category.Accent,
                new(category.Id, _anchor.Value, Math.Min(expandedOptions.ApplicationRadius, _selectedCategoryRadius * 0.7)), true, true);
            Tiles = new[] { selected }.Concat(result.Tiles.Select(placement => new SceneTile(
                placement.Id, byId[placement.Id].Name, "", category.Accent, placement, false, false, byId[placement.Id]))).ToArray();
            Extent = result.Extent;
            if (items.Count == 0) Status = "这个分类还是空的；可在其他分类中进入调整布局，把应用拖到本分类。导入入口位于“我的快捷方式”。";
        }
        SynchronizeKeyboardSelection();
        NotifyHistory();
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Subheading));
        OnPropertyChanged(nameof(EditingScope));
        OnPropertyChanged(nameof(IsCategoryExpanded));
        OnPropertyChanged(nameof(LayoutActionLabel));
        NotifyMediaLibrary();
        SceneChanged?.Invoke(this, EventArgs.Empty);
    }
}
