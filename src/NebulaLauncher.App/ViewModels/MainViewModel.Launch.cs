using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly IApplicationRuntime? _runtime;
    private CancellationTokenSource? _activationCancellation;
    private PreparedApplication? _prepared;
    private ApplicationWindow? _activationWindow;
    private bool _preparingActivation;
    private int _runtimeGeneration;
    private int _runtimeProbeGeneration;
    private bool _readingRuntime;
    private string _runtimeReadError = "";
    private IReadOnlyDictionary<string, ApplicationRuntimePresence> _runtimePresence = new Dictionary<string, ApplicationRuntimePresence>();
    private IReadOnlySet<string> _runningItems = new HashSet<string>();
    private bool _preferExisting = true, _launchElevated, _overrideArguments;
    private string _launchArguments = "", _launchDirectory = "", _launchOptionsStatus = "";
    public IReadOnlyList<LauncherItem> MissingShortcutReferences { get; set; } = [];
    public IReadOnlySet<string> RunningItems => _runningItems;
    public IReadOnlyDictionary<string, ApplicationRuntimePresence> RuntimePresence => _runtimePresence;
    public bool CanRefreshApplicationRuntime => _runtime is not null && !_readingRuntime && Session.Stage != LauncherStage.Hidden;
    public string LastActivationStatus { get; private set; } = "";
    public string ApplicationRuntimeStatus => _applicationSettingsId is { } id
        ? RuntimeDescription(id) + (RuntimePresence.GetValueOrDefault(id)?.ExecutablePath is { } path ? "\n识别程序：" + path : "") : "";

    public string RuntimeDescription(string id)
    {
        if (_runtime is null) return "演示模式不检查真实运行状态。";
        if (_runtimeReadError.Length > 0) return _runtimeReadError;
        if (!RuntimePresence.TryGetValue(id, out var state)) return _readingRuntime ? "正在读取运行状态…" : "尚未读取运行状态；可在应用设置中刷新。";
        var preferExisting = _positions.GetValueOrDefault(id)?.LaunchOptions?.PreferExistingWindow != false;
        if (state.HasWindows) return $"运行中 · {state.WindowCount} 个可切回窗口。" + (preferExisting
            ? state.WindowCount == 1 ? "点击直接切回已有窗口。" : "点击选择已有窗口，也可新开实例。"
            : "已设置通过原入口打开，由软件决定是否新开窗口。");
        if (state.ProcessRunning) return "后台运行 · 没有可切回的主窗口。将通过原入口请求打开或恢复，由软件决定是否新开窗口。";
        if (state.ExecutablePath is null) return "此入口未识别到可执行程序；通过原入口打开，不推测窗口归属。";
        return "未检测到可切回窗口或后台进程；通过原入口打开。";
    }
    public IReadOnlyList<ApplicationWindow> WindowChoices { get; private set; } = [];
    public ApplicationWindow? SelectedWindow { get; set; }
    public bool IsActivationPanelOpen => _preparingActivation || WindowChoices.Count > 0;
    public bool CanChooseWindow => !_preparingActivation && WindowChoices.Count > 0;
    public string ActivationName => _prepared?.Item.Name ?? "应用";
    public string ActivationMessage => _preparingActivation ? "正在检查启动入口与已有窗口…" : "选择要切回的窗口，或新开一个实例。";
    public bool PreferExistingWindow { get => _preferExisting; set => SetProperty(ref _preferExisting, value); }
    public bool LaunchElevated { get => _launchElevated; set => SetProperty(ref _launchElevated, value); }
    public bool OverrideLaunchArguments { get => _overrideArguments; set => SetProperty(ref _overrideArguments, value); }
    public string LaunchArguments { get => _launchArguments; set => SetProperty(ref _launchArguments, value); }
    public string LaunchWorkingDirectory { get => _launchDirectory; set => SetProperty(ref _launchDirectory, value); }
    public string LaunchOptionsStatus { get => _launchOptionsStatus; set => SetProperty(ref _launchOptionsStatus, value); }

    public bool CanRunApplicationAsAdministrator => IsApplicationSettingsOpen && !IsSavingLayout &&
        !IsEditing && !IsSettingsOpen && !IsWidgetLibraryOpen && !IsLaunchPromptOpen && !IsActivationPanelOpen &&
        Session.Stage != LauncherStage.Hidden && _runtime is not null &&
        _catalog.Items.FirstOrDefault(item => item.Id == _applicationSettingsId) is { IsDemo: false } item &&
        !RegisteredApplicationIdentity.TryGetAppId(item.Target, out _);

    public string AdministratorLaunchHint => _catalog.Items.FirstOrDefault(item => item.Id == _applicationSettingsId) is { } item &&
        RegisteredApplicationIdentity.TryGetAppId(item.Target, out _)
        ? "Windows 已注册应用不支持管理员启动。"
        : _runtime is null ? "演示模式不启动真实应用。" : "仅本次请求管理员权限，不更改已保存的启动选项。";

    public async Task RunApplicationAsAdministratorAsync()
    {
        if (!CanRunApplicationAsAdministrator) return;
        var item = _catalog.Items.First(item => item.Id == _applicationSettingsId);
        // Use saved options, not unsaved editor drafts. An elevation request must not switch to an existing window.
        var options = (_positions.GetValueOrDefault(item.Id)?.LaunchOptions ?? new()) with
        { RunAsAdministrator = true, PreferExistingWindow = false };
        CloseApplicationSettings();
        if (!IsSceneInteractive || IsSavingLayout || IsEditing || Session.Stage == LauncherStage.Hidden || !_catalog.Items.Contains(item)) return;
        await PrepareActivationAsync(item, options);
    }

    private void NotifyAdministratorLaunch()
    {
        OnPropertyChanged(nameof(CanOpenApplicationFromMenu));
        OnPropertyChanged(nameof(CanRunApplicationAsAdministrator));
        OnPropertyChanged(nameof(AdministratorLaunchHint));
    }

    private void LoadLaunchOptions(string id)
    {
        var options = _positions.GetValueOrDefault(id)?.LaunchOptions ?? new();
        PreferExistingWindow = options.PreferExistingWindow; LaunchElevated = options.RunAsAdministrator;
        OverrideLaunchArguments = options.Arguments is not null; LaunchArguments = options.Arguments ?? "";
        LaunchWorkingDirectory = options.WorkingDirectory ?? "";
        LaunchOptionsStatus = "按实际程序路径匹配窗口；不同参数或配置的入口可取消优先切换。";
        OnPropertyChanged(nameof(ApplicationRuntimeStatus));
    }

    public async Task<bool> SaveLaunchOptionsAsync()
    {
        if (!IsApplicationSettingsOpen || IsSavingLayout) return false;
        var id = _applicationSettingsId!;
        var old = _positions.GetValueOrDefault(id) ?? new UserCustomization(id);
        var options = (old.LaunchOptions ?? new()) with { PreferExistingWindow = PreferExistingWindow,
            RunAsAdministrator = LaunchElevated, Arguments = OverrideLaunchArguments ? LaunchArguments : null,
            WorkingDirectory = string.IsNullOrWhiteSpace(LaunchWorkingDirectory) ? null : LaunchWorkingDirectory.Trim() };
        try
        {
            options.Validate();
            if (options.WorkingDirectory is { } directory && !Path.IsPathFullyQualified(directory)) throw new ArgumentException("工作目录需要完整路径。");
            _isSavingLayout = true; NotifySavingLayout();
            var change = old with { LaunchOptions = options };
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException("存储尚未就绪。");
            _positions[id] = change;
            NotifyRuntimeState();
            NotifyApplicationContextSummaries();
            LaunchOptionsStatus = "启动选项已保存；目标和工作目录在打开应用时检查。";
            return true;
        }
        catch (Exception exception) { LaunchOptionsStatus = "未保存：" + exception.Message; return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }

    private async Task PrepareActivationAsync(LauncherItem item, AppLaunchOptions? launchOptions = null)
    {
        if (_runtime is null) { await StartPreparedLaunchAsync(item); return; }
        var cancellation = new CancellationTokenSource(); _activationCancellation = cancellation;
        _preparingActivation = true; NotifyActivation();
        try
        {
            var options = launchOptions ?? _positions.GetValueOrDefault(item.Id)?.LaunchOptions ?? new();
            var prepared = await _runtime.PrepareAsync(item, options, cancellation.Token);
            var windows = options.PreferExistingWindow && prepared.ExecutablePath is { } path
                ? await _runtime.FindWindowsAsync(path, cancellation.Token) : [];
            if (!ReferenceEquals(_activationCancellation, cancellation) || cancellation.IsCancellationRequested || Session.Stage == LauncherStage.Hidden) return;
            _prepared = prepared; _preparingActivation = false;
            if (windows.Count > 1) { WindowChoices = windows; SelectedWindow = windows[0]; NotifyActivation(); return; }
            _activationWindow = windows.FirstOrDefault(); NotifyActivation();
            await StartPreparedLaunchAsync(prepared.Item);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (ReferenceEquals(_activationCancellation, cancellation)) { CancelPendingLaunch(); Status = "未打开应用：" + exception.Message; }
        }
        finally { if (!ReferenceEquals(_activationCancellation, cancellation)) cancellation.Dispose(); }
    }

    public async Task ChooseWindowAsync(bool newInstance = false)
    {
        if (!CanChooseWindow || _prepared is not { } prepared || !newInstance && (SelectedWindow is null || !WindowChoices.Contains(SelectedWindow))) return;
        _activationWindow = newInstance ? null : SelectedWindow;
        WindowChoices = []; NotifyActivation();
        await StartPreparedLaunchAsync(prepared.Item);
    }

    private async Task StartPreparedLaunchAsync(LauncherItem item)
    {
        if (Session.Stage == LauncherStage.Hidden) return;
        var rule = NetworkRulesEnabled ? _positions.GetValueOrDefault(item.Id)?.NetworkRule : null;
        if (rule is not null && rule.Kind != NetworkConditionKind.None)
        {
            _pendingLaunch = item; _pendingRule = rule; _launchCancellation = new();
            NotifyLaunchPrompt(); await CheckPendingLaunchAsync();
        }
        else LaunchNow(item);
    }

    private void CancelActivation()
    {
        _runtimeGeneration++;
        var cancellation = _activationCancellation; _activationCancellation = null;
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        if (!_preparingActivation) cancellation?.Dispose();
        _preparingActivation = false; _prepared = null; _activationWindow = null; WindowChoices = []; SelectedWindow = null;
        NotifyActivation();
    }

    private void NotifyActivation()
    {
        NotifyAdministratorLaunch();
        NotifyHistory();
        foreach (var name in new[] { nameof(IsActivationPanelOpen), nameof(CanChooseWindow), nameof(ActivationName), nameof(ActivationMessage), nameof(WindowChoices), nameof(SelectedWindow), nameof(IsSceneInteractive), nameof(CanEditLayout) }) OnPropertyChanged(name);
    }

    private void NotifySavingLayout() { OnPropertyChanged(nameof(IsSavingLayout)); OnPropertyChanged(nameof(CanEditLayout)); OnPropertyChanged(nameof(CanDeleteApplication)); OnPropertyChanged(nameof(CanApplyShortcuts)); NotifyApplicationContextState(); NotifyAdministratorLaunch(); NotifyApplicationIconEditor(); NotifyWallpaper(); NotifySkin(); NotifyComponents(); NotifyMediaLibrary(); NotifyHistory(); NotifyBackup(); NotifyAutoStart(); NotifyTaskbarPinning(); NotifySources(); }

    public async Task RefreshRuntimeStateAsync()
    {
        if (_runtime is null || Session.Stage == LauncherStage.Hidden) return;
        var generation = _runtimeGeneration;
        var probe = ++_runtimeProbeGeneration;
        _readingRuntime = true; OnPropertyChanged(nameof(CanRefreshApplicationRuntime)); OnPropertyChanged(nameof(ApplicationRuntimeStatus)); OnPropertyChanged(nameof(ApplicationContextSubtitle));
        try
        {
            var visible = _catalog.Items;
            var priorVisible = CatalogProjector.Apply(new(_sourceCatalog.Categories, MissingShortcutReferences), _positions.Values.ToArray()).Items;
            var missingReferences = visible.Concat(priorVisible).DistinctBy(i => i.Id).ToArray();
            var missing = await _runtime.MissingShortcutsAsync(missingReferences, CancellationToken.None);
            var presence = await _runtime.InspectItemsAsync(visible, CancellationToken.None);
            if (probe != _runtimeProbeGeneration || generation != _runtimeGeneration || Session.Stage == LauncherStage.Hidden) return;
            _runtimeReadError = ""; _runtimePresence = presence;
            _runningItems = presence.Where(p => p.Value.IsRunning).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            NotifyRuntimeState();
            if (missing.Count > 0 && Session.Stage == LauncherStage.Overview)
                Status = $"{missing.Count} 个快捷方式入口已消失：{string.Join("、", missing.Take(4))}。可重新导入；未删除保存的人工配置。";
        }
        catch (Exception)
        {
            if (probe != _runtimeProbeGeneration || generation != _runtimeGeneration || Session.Stage == LauncherStage.Hidden) return;
            _runtimeReadError = "当前无法读取运行状态，请刷新后重试。启动时仍会重新检查窗口。";
            _runtimePresence = new Dictionary<string, ApplicationRuntimePresence>(); _runningItems = new HashSet<string>(); NotifyRuntimeState();
        }
        finally
        {
            if (probe == _runtimeProbeGeneration) { _readingRuntime = false; OnPropertyChanged(nameof(CanRefreshApplicationRuntime)); OnPropertyChanged(nameof(ApplicationRuntimeStatus)); OnPropertyChanged(nameof(ApplicationContextSubtitle)); }
        }
    }

    private void NotifyRuntimeState()
    {
        foreach (var name in new[] { nameof(RunningItems), nameof(RuntimePresence), nameof(ApplicationRuntimeStatus), nameof(ApplicationContextSubtitle), nameof(ApplicationContextStatusDotColor) }) OnPropertyChanged(name);
    }
}
