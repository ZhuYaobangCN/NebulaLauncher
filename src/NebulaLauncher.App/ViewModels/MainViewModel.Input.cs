using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Search;

namespace NebulaLauncher.App.ViewModels;

public sealed record SceneGroup(string Name, string Accent, LayoutPoint Heading, int Count);

public sealed partial class MainViewModel
{
    private readonly IInputMethodController? _inputMethods;
    private readonly IApplicationInputResolver? _inputResolver;
    private string? _applicationSettingsId;
    private int _applicationSettingsGeneration;
    private InputMethodProfile? _selectedInputProfile;
    private string _inputExecutable = "", _inputStatus = "";
    public bool IsApplicationSettingsOpen => _applicationSettingsId is not null;
    internal string? ApplicationSettingsId => _applicationSettingsId;
    public string ApplicationSettingsName => _catalog.Items.FirstOrDefault(i => i.Id == _applicationSettingsId)?.Name ?? "";
    public string ApplicationInputStatus { get => _inputStatus; set => SetProperty(ref _inputStatus, value); }
    public string InputExecutablePath { get => _inputExecutable; set => SetProperty(ref _inputExecutable, value); }
    public IReadOnlyList<InputMethodProfile> InputProfiles { get; private set; } = [new("", "保持当前输入法")];
    public InputMethodProfile? SelectedInputProfile { get => _selectedInputProfile; set => SetProperty(ref _selectedInputProfile, value); }
    public IReadOnlyList<SceneGroup> SearchGroups { get; private set; } = [];
    public bool IsSearchScene => Session.Stage == LauncherStage.Search;
    private string SearchLabel => Session.SearchInitial == InitialMatcher.SymbolInitial ? "数字/符号" : $"首字母 {Session.SearchInitial}";
    public event EventHandler? InputBindingsChanged;
    public IReadOnlyList<ApplicationInputBinding> InputBindings => _sourceCatalog.Items.Select(i => (Item: i, Rule: _positions.GetValueOrDefault(i.Id)?.InputRule))
        .Where(p => p.Rule is { ExecutablePath.Length: > 0 }).Select(p => new ApplicationInputBinding(p.Item.Id, p.Rule!.ExecutablePath!, p.Rule)).ToArray();

    public bool SearchInitial(char initial, bool reverse = false)
    {
        if (!CanNavigateKeyboard || !InitialMatcher.IsSupportedInitial(initial)) return false;
        initial = char.ToUpperInvariant(initial);
        if (Session.Stage == LauncherStage.Search && Session.SearchInitial == initial)
        {
            _keyboardNavigationActive = true;
            _keyboardTileId = KeyboardTileNavigation.Cycle(KeyboardTiles, _keyboardTileId, reverse);
            _keyboardColumn = KeyboardTile?.Placement.Center.X;
            NotifyKeyboardSelection();
            return true;
        }
        if (!Session.Search(initial)) return false;
        _keyboardNavigationActive = true; _keyboardTileId = null; _keyboardColumn = null;
        _anchor = null; Status = ""; Rebuild(); return true;
    }

    private void RebuildSearch()
    {
        var groups = _catalog.Categories.Select(c => new SearchGroup(c.Id,
            ApplicationUsagePolicy.OrderByFrequency(
                _catalog.Items.Where(i => i.CategoryId == c.Id && InitialMatcher.Matches(i.Name, Session.SearchInitial!.Value)).ToArray(),
                Settings.ApplicationUsage, Settings.RecentApplicationIds, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => i.Id).ToArray())).ToArray();
        var layout = InitialSearchLayout.Arrange(groups, _viewport, SceneLayoutOptions);
        var items = _catalog.Items.ToDictionary(i => i.Id);
        SearchGroups = layout.Groups.Select(g => { var category = _catalog.Categories.First(c => c.Id == g.CategoryId);
            return new SceneGroup(category.Name, category.Accent, g.Heading, g.Tiles.Count); }).ToArray();
        Tiles = layout.Groups.SelectMany(g => g.Tiles.Select(p => new SceneTile(p.Id, items[p.Id].Name, "",
            _catalog.Categories.First(c => c.Id == g.CategoryId).Accent, p, false, false, items[p.Id]))).ToArray();
        Extent = layout.Extent;
        if (Tiles.Count == 0) Status = Session.SearchInitial == InitialMatcher.SymbolInitial
            ? "没有数字或符号开头的应用；按 A–Z 可切换字母检索。"
            : $"没有以 {Session.SearchInitial} 或对应拼音首字母开头的应用；按其他字母或分号试试。";
    }

    public async Task<bool> OpenApplicationSettingsAsync(SceneTile tile)
    {
        if (!IsSceneInteractive || IsEditing || IsSavingLayout || tile.Item is null ||
            !Tiles.Any(t => ReferenceEquals(t, tile)) && !RecentApplications.Any(entry => ReferenceEquals(entry.Tile, tile))) return false;
        var generation = ++_applicationSettingsGeneration;
        _applicationSettingsId = tile.Id;
        ResetApplicationContextDetailState();
        NotifyApplicationIconEditor();
        NotifyMediaLibrary();
        LoadLaunchOptions(tile.Id);
        var rule = _positions.GetValueOrDefault(tile.Id)?.InputRule;
        ApplicationInputStatus = "切到此程序前台时切换输入法；同一程序的入口共用前台身份。";
        IReadOnlyList<InputMethodProfile> installed = [];
        try { installed = _inputMethods?.GetProfiles() ?? []; }
        catch (Exception) { ApplicationInputStatus = "无法读取已安装输入法，可稍后重新打开。"; }
        InputProfiles = [new("", "保持当前输入法"), .. installed];
        if (rule is not null && !InputProfiles.Any(p => p.Id == rule.ProfileId))
            InputProfiles = [.. InputProfiles, new(rule.ProfileId, rule.DisplayName + "（未安装或已停用）")];
        SelectedInputProfile = InputProfiles.FirstOrDefault(p => p.Id == rule?.ProfileId) ?? InputProfiles[0];
        InputExecutablePath = rule?.ExecutablePath ?? "";
        Network.SelectedApplication = Network.Applications.First(a => a.Id == tile.Id);
        foreach (var name in new[] { nameof(IsApplicationSettingsOpen), nameof(IsSceneInteractive), nameof(ApplicationSettingsName), nameof(InputProfiles), nameof(CanDeleteApplication) }) OnPropertyChanged(name);
        NotifyApplicationContextState();
        NotifyApplicationContextSummaries();
        NotifyAdministratorLaunch();
        NotifyHistory();
        _ = RefreshRuntimeStateAsync();
        if (_inputResolver is not null && InputExecutablePath.Length == 0)
        {
            try
            {
                var path = await _inputResolver.ResolveExecutableAsync(tile.Item);
                if (generation == _applicationSettingsGeneration && _applicationSettingsId == tile.Id && InputExecutablePath.Length == 0)
                {
                    InputExecutablePath = path ?? "";
                    if (path is null) ApplicationInputStatus = "未识别实际程序，可用“指定实际程序…”选择最终运行的 .exe。";
                }
            }
            catch (Exception) { if (generation == _applicationSettingsGeneration) ApplicationInputStatus = "未识别实际程序，可手动指定程序文件。"; }
        }
        return generation == _applicationSettingsGeneration;
    }

    public void CloseApplicationSettings(bool force = false)
    {
        if (_applicationSettingsId is null || IsSavingLayout && !force) return;
        _applicationSettingsGeneration++; _applicationSettingsId = null;
        ResetApplicationContextDetailState();
        NotifyApplicationIconEditor();
        NotifyMediaLibrary();
        OnPropertyChanged(nameof(IsApplicationSettingsOpen)); OnPropertyChanged(nameof(IsSceneInteractive)); OnPropertyChanged(nameof(CanDeleteApplication));
        NotifyApplicationContextState();
        NotifyApplicationContextSummaries();
        NotifyAdministratorLaunch();
        NotifyHistory();
    }

    public async Task<bool> SaveInputRuleAsync()
    {
        if (!IsApplicationSettingsOpen || IsSavingLayout || SelectedInputProfile is null) return false;
        var id = _applicationSettingsId!;
        var old = _positions.GetValueOrDefault(id) ?? new UserCustomization(id);
        AppInputRule? rule = null;
        if (SelectedInputProfile.Id.Length > 0)
        {
            IReadOnlyList<InputMethodProfile> installed;
            try { installed = _inputMethods?.GetProfiles() ?? []; }
            catch (Exception) { ApplicationInputStatus = "无法读取输入法，未保存。"; return false; }
            if (!installed.Any(p => p.Id == SelectedInputProfile.Id)) { ApplicationInputStatus = "该输入法未安装或已停用，请重新选择。"; return false; }
            string executable;
            try
            {
                var supplied = InputExecutablePath.Trim();
                if (!Path.IsPathFullyQualified(supplied) || supplied.Any(char.IsControl) || !Path.GetExtension(supplied).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException();
                executable = Path.GetFullPath(supplied);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            { ApplicationInputStatus = "请指定实际程序 .exe 的完整路径；协议和文档不能直接识别前台程序。"; return false; }
            rule = (old.InputRule ?? new(SelectedInputProfile.Id, SelectedInputProfile.Name)) with
            { ProfileId = SelectedInputProfile.Id, DisplayName = SelectedInputProfile.Name, ExecutablePath = executable };
        }
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            var change = old with { InputRule = rule };
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException("存储尚未就绪。");
            _positions[id] = change;
            InputBindingsChanged?.Invoke(this, EventArgs.Empty);
            NotifyApplicationContextSummaries();
            ApplicationInputStatus = rule is null ? "已取消此应用的固定输入法。" : "输入法设置已保存，启动或切回此程序时生效。";
            return true;
        }
        catch (Exception) { ApplicationInputStatus = "输入法设置未保存，已保留原配置。"; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }
}
