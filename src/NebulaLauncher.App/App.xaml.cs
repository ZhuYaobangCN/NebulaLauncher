using System.IO;
using System.Windows;
using System.Windows.Interop;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Features;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;
using NebulaLauncher.Infrastructure.Windows.Network;
using NebulaLauncher.Infrastructure.Windows.Input;
using NebulaLauncher.Infrastructure.Windows.Diagnostics;
using System.Reflection;
using NebulaLauncher.Application.Input;
using NebulaLauncher.Application.Lifecycle;
using NebulaLauncher.Infrastructure.Windows.Maintenance;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Infrastructure.Windows.Widgets;
using NebulaLauncher.Infrastructure.Windows.Plugins;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.App.Plugins;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.App;

public partial class App : System.Windows.Application
{
    private Mutex? _instanceMutex;
    private WindowsInstanceActivation? _instanceActivation;
    private WindowsInstanceShutdown? _instanceShutdown;
    private LauncherExitPreparation? _exitPreparation;
    private bool _startupReady;
    private long _instanceActivationEpoch;
    private IGlobalHotkey? _hotkey;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private MainWindow? _window;
    private DesktopWidgetController? _widgets;
    private LazyDesktopWidgetRuntime? _widgetRuntime;
    private ExternalPluginController? _externalPlugins;
    private LazyExternalPluginRuntime? _externalPluginRuntime;
    private bool _widgetLockPending;
    private ShellStaWorker? _shellWorker;
    private ScreenFlipFeature? _screenFlip;
    private ScreenLockFeature? _screenLock;
    private ISystemSessionMonitor? _systemSession;
    private ScreenLockDiagnosticWriter? _lockDiagnostics;
    private LazyNetworkEnvironment? _networkEnvironment;
    private ForegroundInputModule? _foregroundInput;
    private bool _inputShuttingDown;
    private WindowsApplicationRuntime? _applicationRuntime;
    private SourceSyncFeature? _sourceSync;
    private GlobalShortcutBindingsController? _shortcutBindings;
    internal bool IsVerificationHost { get; init; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Off-screen checks may pump WPF's queued Startup while awaiting fixture responses.
        // They need the real resources without starting user data, native guards or proxy access.
        if (IsVerificationHost) return;
        base.OnStartup(e);
        try
        {
            IReadOnlyList<LauncherItem> previousItems = [];
            var isDemo = e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
            var isBackground = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);
            var dataIndex = Array.IndexOf(e.Args, "--data-dir");
            if (dataIndex >= 0 && (dataIndex + 1 >= e.Args.Length || e.Args[dataIndex + 1].StartsWith("--", StringComparison.Ordinal)))
                throw new ArgumentException("--data-dir 后需要提供目录路径。");
            var dataRoot = dataIndex >= 0 ? Path.GetFullPath(e.Args[dataIndex + 1]) :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NebulaLauncher");
            var actualExecutable = Environment.ProcessPath;
            var isAppHost = string.Equals(Path.GetFileName(actualExecutable), "NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase);
            WindowsMaintenanceGate? startupGate = null;
            if (isAppHost && !WindowsMaintenanceGate.TryEnterRuntime(actualExecutable!, out startupGate, out _))
            {
                // An installer owns this executable's maintenance gate. Exit before
                // creating user data, opening an overlay or centering the cursor.
                Shutdown(); return;
            }
            using var runtimeEntry = startupGate;
            var assembly = typeof(App).Assembly;
            var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Unknown";
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.1.0-beta.1";
            var buildIdentity = $"锁定恢复 v2 · {configuration} · {version}";
            _lockDiagnostics = new ScreenLockDiagnosticWriter(dataRoot, buildIdentity, Environment.ProcessPath ?? assembly.Location);
            var identity = WindowsInstanceActivation.CreateIdentity(dataRoot, isDemo);
            _instanceMutex = new Mutex(true, $"Local\\NebulaLauncher-{identity}", out var firstInstance);
            if (!firstInstance)
            {
                var requested = !isBackground && await WindowsInstanceActivation.RequestActivationAsync(identity);
                _lockDiagnostics.RecordSafely("duplicate_instance_exit", isBackground ? "background_exit" : requested ? "existing_instance_activation_requested" : "existing_instance_activation_unavailable");
                Shutdown();
                return;
            }
            // Listen before discovery so a second launch during initialization is retained.
            _instanceActivation = new WindowsInstanceActivation(identity);
            _instanceActivation.ActivationRequested += OnExistingInstanceActivation;
            _instanceShutdown = new WindowsInstanceShutdown(PrepareMaintenanceExitAsync, CompleteMaintenanceExit);
            // Maintenance can now identify this PID and request a normal exit even
            // for nondefault data roots; initialization itself still rejects exit.
            startupGate?.Dispose();

            ILauncherStore? store = null;
            CatalogSnapshot catalog;
            LauncherSettings settings;
            WindowsApplicationIconProvider? icons = null;
            IShortcutImporter? importer = null;
            var initialStatus = "";
            if (isDemo)
            {
                catalog = DemoCatalog.Create();
                settings = new();
            }
            else
            {
                _shellWorker = new ShellStaWorker();
                icons = new WindowsApplicationIconProvider(_shellWorker, Path.Combine(dataRoot, "icons"));
                importer = new ManagedShortcutImporter(_shellWorker, icons, Path.Combine(dataRoot, "shortcuts"));
                store = new SqliteLauncherStore(Path.Combine(dataRoot, "launcher.db"));
                await store.InitializeAsync();
                if (isAppHost)
                {
                    var ownership = InstallationOwnershipStore.RecordCurrentUserUsage(actualExecutable!, dataRoot);
                    _lockDiagnostics.RecordSafely("installation_ownership", ownership.Success ? "registered" : "not_registered", success: ownership.Success);
                }
                settings = await store.LoadSettingsAsync() ?? WindowsDefaults.CreateSettings();
                settings.Validate();
                await store.SaveSettingsAsync(settings);
                catalog = await store.LoadCatalogAsync();
                previousItems = catalog.Items;
                if (catalog.Categories.Count == 0)
                    catalog = WindowsDefaults.CreateCatalog();
                var initial = await new LauncherCatalogService(store, new WindowsApplicationDiscovery(
                    new FolderApplicationDiscovery(_shellWorker, icons, dataRoot), _shellWorker, previousItems: () => catalog.Items,
                    customizationStore: store)).RefreshAsync(catalog, settings);
                catalog = initial.Catalog;
                initialStatus = ScanStatus(catalog.Items.Count, initial.Exclusions.Count, initial.Warnings);
                var migration = await ManagedImportMigration.ApplyAsync(catalog, importer);
                if (!migration.Catalog.Items.SequenceEqual(catalog.Items)) await store.SaveCatalogAsync(migration.Catalog);
                catalog = migration.Catalog;
                if (migration.Warnings.Count > 0) initialStatus += $" {migration.Warnings.Count} 个旧导入入口暂未迁移，已保留原引用。";
            }

            if (!settings.MediaLibraryInitialized)
            {
                settings = settings with { MediaLibrary = settings.MediaLibrary is { Count: > 0 } existingMediaFolders ? existingMediaFolders : isDemo
                    ? [new("media:documents", "文档", @"C:\NebulaDemo\Documents"), new("media:downloads", "下载", @"C:\NebulaDemo\Downloads"),
                       new("media:pictures", "图片", @"C:\NebulaDemo\Pictures"), new("media:videos", "视频", @"C:\NebulaDemo\Videos"), new("media:music", "音乐", @"C:\NebulaDemo\Music")]
                    : await Task.Run(WindowsMediaFolderOpener.GetDefaultFolders), MediaLibraryInitialized = true };
                if (store is not null) await store.SaveSettingsAsync(settings);
            }
            var savedSettings = settings;
            var settingsSaveGate = new SemaphoreSlim(1, 1);
            async Task SaveSettingsPatchAsync(Func<LauncherSettings, LauncherSettings> patch)
            {
                if (store is null) return;
                await settingsSaveGate.WaitAsync();
                try
                {
                    var updated = patch(savedSettings);
                    await store.SaveSettingsAsync(updated);
                    savedSettings = updated;
                    settings = updated with { CenterCursorOnOpen = settings.CenterCursorOnOpen };
                }
                finally { settingsSaveGate.Release(); }
            }
            if (e.Args.Contains("--no-center-cursor", StringComparer.OrdinalIgnoreCase))
                settings = settings with { CenterCursorOnOpen = false };
            IReadOnlyList<UserCustomization> customizations = store is null ? [] : await store.LoadCustomizationsAsync();
            var secretProtector = new WindowsSecretProtector();
            var initialComponents = settings.Components ?? new LauncherComponentSettings();
            INetworkEnvironment networkEnvironment = isDemo ? new UnavailableNetworkEnvironment() :
                _networkEnvironment = new LazyNetworkEnvironment(() => new MihomoNetworkEnvironment(secretProtector), initialComponents.NetworkRulesEnabled);
            var inputMethods = new WindowsInputMethods();
            if (_shellWorker is not null) _applicationRuntime = new WindowsApplicationRuntime(_shellWorker, Path.Combine(dataRoot, "launches"));
            var viewModel = new MainViewModel(catalog, settings, new HoneycombLayoutEngine(), new ShellApplicationLauncher(), isDemo,
                customizations, networkEnvironment, secretProtector, inputMethods,
                _shellWorker is null ? null : new WindowsApplicationInputResolver(_shellWorker), _applicationRuntime);
            viewModel.BuildStatus = buildIdentity;
            viewModel.DiagnosticsPath = _lockDiagnostics.LogDirectory;
            viewModel.MediaFolderOpener = new WindowsMediaFolderOpener();
            viewModel.IconStore = isDemo ? null : new WindowsCustomIconStore(dataRoot);
            viewModel.WallpaperStore = isDemo ? null : new WindowsWallpaperStore(dataRoot);
            await viewModel.InitializeWallpaperAsync();
            viewModel.MissingShortcutReferences = previousItems;
            if (!isDemo)
            {
                try
                {
                    var executable = Environment.ProcessPath;
                    if (!string.Equals(Path.GetFileName(executable), "NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
                        executable = Path.ChangeExtension(typeof(App).Assembly.Location, ".exe");
                    if (executable is not null && File.Exists(executable))
                    {
                        viewModel.AutoStartController = new WindowsAutoStartController(executable, dataRoot);
                        try
                        {
                            WindowsTaskbarIdentity.ApplyProcessIdentity(executable, dataRoot);
                            viewModel.TaskbarPinning = new WindowsTaskbarPinning(executable, dataRoot, _shellWorker!);
                        }
                        catch (Exception exception) { viewModel.SetTaskbarUnavailable("任务栏入口暂不可用：" + exception.Message); }
                    }
                    else viewModel.SetAutoStartUnavailable("找不到可登记的程序，请从构建生成的 NebulaLauncher.App.exe 启动。");
                }
                catch (ArgumentException exception) { viewModel.SetAutoStartUnavailable(exception.Message); }
            }
            _window = new MainWindow(viewModel, new WindowsPointerController(), icons: icons, inputMethods: inputMethods);
            var widgetScripts = new LazyWidgetScriptEngine();
            _widgets = new DesktopWidgetController(settings.Widgets ?? [],
                entries => SaveSettingsPatchAsync(current => current with { Widgets = entries }), widgetScripts);
            IExternalPluginStore externalPluginStore = isDemo
                ? new InMemoryExternalPluginStore()
                : new WindowsExternalPluginStore(dataRoot);
            _externalPlugins = new ExternalPluginController(externalPluginStore, settings.ExternalPlugins ?? [],
                entries => SaveSettingsPatchAsync(current => current with { ExternalPlugins = entries }));
            _window.ConfigureWidgets(_widgets, (kind, enabled) => SetDesktopWidgetEnabledAsync(viewModel, kind, enabled), _externalPlugins);
            _widgetRuntime = new LazyDesktopWidgetRuntime(
                _widgets,
                () =>
                {
                    var aiUsage = isDemo ? (IAiUsageSource)new UnavailableAiUsageSource() : new WindowsAiUsageSource(secretProtector);
                    var host = new WidgetDesktopHost(_widgets, new WindowsSystemStatusSource(), widgetScripts,
                        () => new WindowsAudioSpectrumSource(), widgetScripts,
                        aiUsage, widgetScripts, isDemo ? null : secretProtector);
                    return (host, aiUsage as IDisposable);
                },
                message =>
                {
                    viewModel.Status = message;
                    _tray?.ShowBalloonTip(4000, "桌面小组件", message, Forms.ToolTipIcon.Warning);
                });
            _widgetRuntime.SetSuppressed(true);
            _externalPluginRuntime = new LazyExternalPluginRuntime(
                _externalPlugins,
                () =>
                {
                    IExternalPluginRuntime runtime = isDemo
                        ? new UnavailableExternalPluginRuntime()
                        : new LuaExternalPluginRuntime(secretProtector);
                    var host = new ExternalPluginDesktopHost(_externalPlugins, runtime, isDemo ? null : secretProtector);
                    return (host, runtime);
                },
                message =>
                {
                    viewModel.Status = message;
                    _tray?.ShowBalloonTip(4000, "外部插件", message, Forms.ToolTipIcon.Warning);
                });
            _externalPluginRuntime.SetSuppressed(true);
            _externalPlugins.Changed += (_, _) => SynchronizeExternalPluginRuntime();
            _window.IsVisibleChanged += (_, _) => RefreshWidgetVisibility();
            _window.OpenClashAction = ClashVergeClientOpener.Open;
            _window.SelectTaskbarEntryAction = path => WindowsTaskbarEntrySelector.Select(path);
            MainWindow = _window;
            if (store is not null)
            {
                var repository = store;
                viewModel.BackupService = new ZipLauncherBackup(_shellWorker!, icons!, dataRoot, repository);
                viewModel.ReplaceTargetAction = async (id, path) =>
                {
                    var imported = await importer!.ImportAsync(path);
                    var updated = catalog with { Items = catalog.Items.Select(i => i.Id == id ? i with { Target = imported.Item.Target, SourceId = "manual" } : i).ToArray() };
                    await repository.SaveCatalogAsync(updated); catalog = updated; return updated;
                };
                viewModel.CatalogDataChanged += updated => catalog = updated;
                viewModel.SaveCatalogAsync = async updated =>
                {
                    await repository.SaveCatalogAsync(updated);
                    catalog = updated;
                };
                viewModel.SaveLayoutAsync = changes => repository.SaveCustomizationsAsync(changes);
                viewModel.SaveTransparencyAsync = async percent =>
                {
                    await SaveSettingsPatchAsync(current => current with { TransparencyPercent = percent });
                };
                viewModel.SaveWallpaperAsync = path => SaveSettingsPatchAsync(current => current with { CustomWallpaperPath = path });
                viewModel.SaveSkinAsync = skinId => SaveSettingsPatchAsync(current => current with { SkinId = skinId });
                viewModel.SaveApplicationSizingAsync = (diameter, iconScale) => SaveSettingsPatchAsync(current => current with
                {
                    Layout = current.Layout with { ApplicationRadius = diameter / 2, ApplicationIconScalePercent = iconScale }
                });
                viewModel.SaveProxyConnection = async connection =>
                {
                    await SaveSettingsPatchAsync(current => current with { ProxyConnection = connection });
                };
                viewModel.SaveMediaLibrary = entries => SaveSettingsPatchAsync(current => current with { MediaLibrary = entries, MediaLibraryInitialized = true });
                viewModel.SaveRecentApplications = entries => SaveSettingsPatchAsync(current => current with { RecentApplicationIds = entries });
                viewModel.SaveActivationHistory = (entries, usage) => SaveSettingsPatchAsync(current => current with
                {
                    RecentApplicationIds = entries,
                    ApplicationUsage = usage
                });
                viewModel.SaveOptionalComponent = (component, enabled) => SaveSettingsPatchAsync(current => current with
                {
                    Components = (current.Components ?? new LauncherComponentSettings()).WithEnabled(component, enabled)
                });
                viewModel.SaveAuxiliaryFeature = (feature, enabled) => SaveSettingsPatchAsync(current => feature switch
                {
                    AuxiliaryFeature.ScreenFlip => current with { ScreenFlipEnabled = enabled },
                    AuxiliaryFeature.ScreenLock => current with { ScreenLockEnabled = enabled },
                    _ => throw new ArgumentOutOfRangeException(nameof(feature))
                });
                viewModel.SaveShortcutSettings = configuration => SaveSettingsPatchAsync(configuration.Patch);
                var service = new LauncherCatalogService(repository, new WindowsApplicationDiscovery(
                    new FolderApplicationDiscovery(_shellWorker, icons, dataRoot), _shellWorker!, previousItems: () => catalog.Items,
                    customizationStore: repository));
                _window.RefreshAction = async () =>
                {
                    viewModel.Status = "正在读取应用来源…";
                    var result = await service.RefreshAsync(catalog, settings);
                    catalog = result.Catalog;
                    viewModel.SetCatalog(catalog);
                    viewModel.Status = ScanStatus(catalog.Items.Count, result.Exclusions.Count, result.Warnings);
                    await viewModel.RefreshRuntimeStateAsync();
                };
                viewModel.NormalizeSourceDirectory = path => WindowsSourcePaths.Normalize(path, dataRoot);
                _sourceSync = new SourceSyncFeature(new WindowsApplicationSourceMonitor(dataRoot), Dispatcher,
                    () => _window.TryAutomaticRefreshAsync(_window.RefreshAction), message => viewModel.SourceSyncStatus = message);
                viewModel.SaveSourceSettings = async (sources, automatic) =>
                {
                    await SaveSettingsPatchAsync(current => current with { Sources = sources, AutoSyncSources = automatic });
                    _sourceSync.Configure(sources, automatic);
                };
                _sourceSync.Configure(settings.Sources, settings.AutoSyncSources);
                _window.ImportAction = async paths =>
                {
                    var imported = new List<LauncherItem>();
                    var warnings = new List<string>();
                    foreach (var path in paths)
                    {
                        try
                        {
                            var owned = catalog.Items.FirstOrDefault(i => i.SourceId == "manual" &&
                                string.Equals(i.Target.Value, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
                            imported.Add(owned is not null && importer!.IsManaged(owned.Target) ? owned : (await importer!.ImportAsync(path)).Item);
                        }
                        catch (Exception exception) { warnings.Add($"{Path.GetFileName(path)}：{exception.Message}"); }
                    }
                    var merged = catalog.Items.Concat(imported).GroupBy(x => x.Id).Select(x => x.Last()).ToArray();
                    var updated = catalog with { Items = merged };
                    await repository.SaveCatalogAsync(updated);
                    catalog = updated;
                    viewModel.SetCatalog(catalog);
                    viewModel.Status = $"已保存 {imported.Count} 个入口到软件快捷方式目录。" +
                        (warnings.Count == 0 ? "" : $" {warnings.Count} 个未导入：" + string.Join("；", warnings));
                };
            }

            _hotkey = new WindowsGlobalHotkey();
            var handle = new WindowInteropHelper(_window).EnsureHandle();
            if (!_hotkey.TryRegister(handle, settings.Hotkey, out var error)) viewModel.HotkeyStatus = error!;
            _hotkey.Pressed += (_, _) => { if (!_inputShuttingDown && _shortcutBindings?.IsUpdating != true && !viewModel.IsRecordingShortcut) _window.ToggleOverlay(); };
            _screenFlip = new ScreenFlipFeature(new WindowsGlobalHotkey(), new ScreenFlipService(new WindowsDisplayOrientationController()), settings.ScreenFlipHotkey,
                enabled: settings.ScreenFlipEnabled, hotkeyEnabled: settings.ScreenFlipHotkeyEnabled);
            _systemSession = new WindowsSystemSessionMonitor(_lockDiagnostics);
            _screenLock = new ScreenLockFeature(new WindowsGlobalHotkey(), new ScreenLockService(
                new WindowsScreenInputGuard(_systemSession, _lockDiagnostics), new ScreenLockPresentation(), new ShortcutUnlockVerifier(), _lockDiagnostics),
                _systemSession, _lockDiagnostics, settings.ScreenLockHotkey, enabled: settings.ScreenLockEnabled, hotkeyEnabled: settings.ScreenLockHotkeyEnabled);
            _shortcutBindings = new GlobalShortcutBindingsController(_hotkey, handle, _screenFlip, _screenLock, ShortcutConfiguration.From(settings),
                initialBindingsRegistered: string.IsNullOrEmpty(viewModel.HotkeyStatus),
                timerWidget: new WindowsGlobalHotkey(), dateWidget: new WindowsGlobalHotkey(),
                timerEnabled: _widgets.ModuleItem(DesktopWidgetKind.Timer)?.IsVisible == true,
                dateEnabled: _widgets.ModuleItem(DesktopWidgetKind.Date)?.IsVisible == true,
                systemStatusWidget: new WindowsGlobalHotkey(),
                systemStatusEnabled: _widgets.ModuleItem(DesktopWidgetKind.SystemStatus)?.IsVisible == true,
                audioSpectrumWidget: new WindowsGlobalHotkey(),
                audioSpectrumEnabled: _widgets.ModuleItem(DesktopWidgetKind.AudioSpectrum)?.IsVisible == true,
                aiUsageWidget: new WindowsGlobalHotkey(),
                aiUsageEnabled: _widgets.ModuleItem(DesktopWidgetKind.AiUsage)?.IsVisible == true);
            _shortcutBindings.CanHandleWidgetShortcut = () => CanInvokeDesktopWidgetShortcut(viewModel);
            _shortcutBindings.TimerWidgetPressed += () => RevealDesktopWidget(viewModel, DesktopWidgetKind.Timer);
            _shortcutBindings.DateWidgetPressed += () => RevealDesktopWidget(viewModel, DesktopWidgetKind.Date);
            _shortcutBindings.SystemStatusWidgetPressed += () => RevealDesktopWidget(viewModel, DesktopWidgetKind.SystemStatus);
            _shortcutBindings.AudioSpectrumWidgetPressed += () => RevealDesktopWidget(viewModel, DesktopWidgetKind.AudioSpectrum);
            _shortcutBindings.AiUsageWidgetPressed += () => RevealDesktopWidget(viewModel, DesktopWidgetKind.AiUsage);
            _widgets.Changed += (_, _) =>
            {
                SynchronizeDesktopWidgetHotkeys(viewModel);
                SynchronizeDesktopWidgetRuntime();
            };
            viewModel.ApplyShortcutBindings = _shortcutBindings.TryApply;
            viewModel.OpenShortcutUpdateScope = _shortcutBindings.BeginUpdate;
            viewModel.ApplyAuxiliaryFeature = (feature, enabled) =>
            {
                string? switchError;
                var changed = feature == AuxiliaryFeature.ScreenFlip
                    ? _shortcutBindings.TrySetScreenFlipEnabled(enabled, out switchError)
                    : _shortcutBindings.TrySetScreenLockEnabled(enabled, out switchError);
                return new(changed, feature == AuxiliaryFeature.ScreenFlip ? _screenFlip.IsEnabled : _screenLock.IsEnabled, switchError);
            };
            viewModel.ApplyOptionalComponent = (component, enabled) =>
            {
                if (isDemo) return new(true, enabled);
                if (component == OptionalLauncherComponent.NetworkRules)
                {
                    _networkEnvironment?.SetEnabled(enabled);
                    return new(true, _networkEnvironment?.IsEnabled == true);
                }
                if (component == OptionalLauncherComponent.InputMethodRules)
                {
                    if (_foregroundInput is null) return new(false, false, "前台输入法模块尚未就绪。");
                    var ok = _foregroundInput.TrySetEnabled(enabled, out var inputError);
                    return new(ok, _foregroundInput.IsEnabled, inputError);
                }
                return new(false, false, "不支持的可选组件。");
            };
            _screenLock.Locking += () =>
            {
                _widgetLockPending = true;
                _widgetRuntime?.SetSuppressed(true);
                _externalPluginRuntime?.SetSuppressed(true);
                Dispatcher.BeginInvoke(new Action(() => { _widgetLockPending = false; RefreshWidgetVisibility(); }));
                Interlocked.Increment(ref _instanceActivationEpoch);
                _instanceActivation.TryConsumePendingActivation();
                viewModel.Hide();
            };
            _screenFlip.CanHandleShortcut = _screenLock.CanHandleShortcut = () => !_inputShuttingDown && !viewModel.IsRecordingShortcut && !_widgets.IsSaving;
            _screenFlip.CanExecute = () => !_inputShuttingDown && !_screenLock.IsBlocking;
            _window.ScreenLocked = () => _inputShuttingDown || _screenLock.IsBlocking;
            if (!isDemo)
            {
                _foregroundInput = new ForegroundInputModule(
                    inputMethods,
                    Dispatcher,
                    () => !_inputShuttingDown && !_screenLock.IsBlocking && viewModel.Session.Stage == Core.Interaction.LauncherStage.Hidden,
                    message =>
                    {
                        viewModel.Status = message;
                        _tray?.ShowBalloonTip(3000, "应用输入法", message, Forms.ToolTipIcon.Warning);
                    });
                _foregroundInput.SetBindings(viewModel.InputBindings);
                _foregroundInput.Suspend(_screenLock.IsBlocking);
                viewModel.InputBindingsChanged += (_, _) => _foregroundInput.SetBindings(viewModel.InputBindings);
                viewModel.HideRequested += (_, _) => _foregroundInput.LeavingLauncher();
                _screenLock.Completed += _ => _foregroundInput.Suspend(_screenLock.IsBlocking);
                if (initialComponents.InputMethodRulesEnabled && !_foregroundInput.TrySetEnabled(true, out var inputStartError))
                    viewModel.Status = inputStartError ?? "无法监听前台应用，固定输入法暂不可用。";
            }
            var menu = new Forms.ContextMenuStrip();
            var openItem = menu.Items.Add("打开星云启动器", null, (_, _) => _window.OpenOverlay());
            var flipItem = menu.Items.Add("翻转鼠标所在屏幕    " + settings.ScreenFlipHotkey, null, (_, _) => _screenFlip.Toggle());
            var restoreItem = menu.Items.Add("恢复屏幕方向", null, (_, _) => _screenFlip.Restore());
            var lockItem = menu.Items.Add("临时锁定屏幕    " + settings.ScreenLockHotkey, null, async (_, _) => await _screenLock.ToggleAsync());
            void RefreshAuxiliaryMenu()
            {
                var paused = _inputShuttingDown || _shortcutBindings.IsUpdating || viewModel.IsRecordingShortcut ||
                    viewModel.IsSavingShortcuts || viewModel.IsSavingAuxiliaryFeatures || _widgets.IsSaving;
                openItem.Enabled = !paused && !_screenLock.IsBlocking;
                flipItem.Enabled = !paused && _screenFlip.IsEnabled && !_screenLock.IsBlocking;
                restoreItem.Enabled = flipItem.Enabled && _screenFlip.HasPendingRestore;
                lockItem.Enabled = !paused && _screenLock.IsEnabled && _screenLock.HotkeyError is null && !_screenLock.IsSessionUnavailable;
                flipItem.Text = !_screenFlip.IsEnabled ? "屏幕翻转 · 已关闭" :
                    (_screenFlip.HasPendingRestore ? "恢复刚才的屏幕" : "翻转鼠标所在屏幕") + (_screenFlip.IsHotkeyEnabled ? "    " + _screenFlip.Gesture : "");
                lockItem.Text = !_screenLock.IsEnabled ? "临时锁屏 · 已关闭" :
                    (_screenLock.IsLocked ? "解除临时锁定    " + _screenLock.Gesture : "临时锁定屏幕" + (_screenLock.IsHotkeyEnabled ? "    " + _screenLock.Gesture : ""));
            }
            void RefreshAuxiliaryStatus()
            {
                viewModel.ScreenFlipStatus = !_screenFlip.IsEnabled ? "已关闭。" : _screenFlip.HotkeyError is { } flipBindingError
                    ? flipBindingError + " 可从托盘操作。" : _screenFlip.HasPendingRestore ? "屏幕已翻转，再次操作即可恢复。" : _screenFlip.IsHotkeyEnabled ? "可通过快捷键或托盘使用。" : "可从托盘使用。";
                viewModel.ScreenLockStatus = !_screenLock.IsEnabled ? "已关闭。" : _screenLock.HotkeyError is { } bindingError
                    ? bindingError + " 临时锁屏暂不可用。" : _screenLock.IsSessionUnavailable ? _systemSession.State.Message : _screenLock.IsHotkeyEnabled ? "可通过快捷键或托盘使用。" : $"从托盘启动，按 {_screenLock.Gesture} 解锁。";
            }
            RefreshAuxiliaryMenu(); RefreshAuxiliaryStatus();
            _widgets.Changed += (_, _) =>
            {
                if (Dispatcher.CheckAccess()) RefreshAuxiliaryMenu();
                else Dispatcher.BeginInvoke(new Action(RefreshAuxiliaryMenu));
            };
            _exitPreparation = new LauncherExitPreparation(
                () => _startupReady && _window.CanPrepareExit && _shortcutBindings.IsUpdating != true,
                () =>
                {
                    _inputShuttingDown = true;
                    RefreshWidgetVisibility();
                    Interlocked.Increment(ref _instanceActivationEpoch);
                    _instanceActivation.TryConsumePendingActivation();
                    menu.Enabled = false;
                    _sourceSync?.SuspendForExit(true);
                    viewModel.Hide();
                },
                () => _screenLock.ReleaseForExit(),
                async cancellation =>
                {
                    await _widgets.FlushAsync().WaitAsync(cancellation);
                    if (_externalPlugins is not null) await _externalPlugins.FlushAsync().WaitAsync(cancellation);
                    await viewModel.FlushAppearanceAsync().WaitAsync(cancellation);
                    await settingsSaveGate.WaitAsync(cancellation);
                    settingsSaveGate.Release();
                    if (viewModel.HasPendingPersistenceFailure)
                        throw new InvalidOperationException("最近使用记录尚未保存，请检查数据目录后重试。");
                    if (_shellWorker is not null) await _shellWorker.RunAsync(() => true, cancellation).WaitAsync(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                },
                _screenFlip.RestoreForExit,
                () =>
                {
                    _inputShuttingDown = false;
                    RefreshWidgetVisibility();
                    menu.Enabled = true;
                    _sourceSync?.SuspendForExit(false);
                    RefreshAuxiliaryMenu();
                },
                message =>
                {
                    viewModel.Status = message;
                    _lockDiagnostics.RecordSafely("normal_exit_prepare_failed", message, success: false);
                });
            menu.Items.Add("退出", null, async (_, _) =>
            {
                if (_inputShuttingDown) return;
                using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                if (await _exitPreparation.PrepareAsync(exitDeadline.Token)) FinishPreparedExit();
            });
            using (var stream = GetResourceStream(new Uri("pack://application:,,,/NebulaLauncher.App;component/Assets/nebula.ico")).Stream)
                _trayIcon = new System.Drawing.Icon(stream, 32, 32);
            _tray = new Forms.NotifyIcon
            {
                Text = isDemo ? "Nebula Launcher · 交互预览" : "Nebula Launcher",
                Icon = _trayIcon,
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (_, _) => _window.OpenOverlay();
            _screenFlip.Completed += result =>
            {
                viewModel.ScreenFlipStatus = result.Message;
                RefreshAuxiliaryMenu();
                _tray.ShowBalloonTip(3000, "屏幕翻转", result.Message, result.Success ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
            };
            _screenLock.Completed += result =>
            {
                if (!_screenLock.IsBlocking) SynchronizeDesktopWidgetHotkeys(viewModel);
                RefreshWidgetVisibility();
                viewModel.ScreenLockStatus = _screenLock.IsEnabled ? result.Message : "已关闭。";
                RefreshAuxiliaryMenu();
                // Successful locking is indicated only by Screen Lock, without a balloon or banner.
                if (!result.Success) _tray.ShowBalloonTip(4000, "屏幕锁定", result.Message, Forms.ToolTipIcon.Warning);
            };
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is not (nameof(MainViewModel.IsSavingShortcuts) or nameof(MainViewModel.IsRecordingShortcut) or
                    nameof(MainViewModel.ScreenFlipHotkeyLabel) or nameof(MainViewModel.ScreenLockHotkeyLabel) or
                    nameof(MainViewModel.ScreenFlipEnabled) or nameof(MainViewModel.ScreenLockEnabled) or nameof(MainViewModel.IsSavingAuxiliaryFeatures))) return;
                RefreshAuxiliaryMenu();
                if (!viewModel.IsSavingAuxiliaryFeatures && !viewModel.IsSavingShortcuts) RefreshAuxiliaryStatus();
            };
            _startupReady = true;
            var activationPending = _instanceActivation.TryConsumePendingActivation();
            if (!isBackground || activationPending) _window.OpenOverlay();
            _widgetRuntime.Start();
            _externalPluginRuntime.Start();
            RefreshWidgetVisibility();
            if (!isDemo) viewModel.Status = initialStatus;
            if (_shortcutBindings.WidgetHotkeyError is { } widgetHotkeyError)
            {
                viewModel.Status = widgetHotkeyError;
                _tray.ShowBalloonTip(4000, "小组件快捷键", widgetHotkeyError, Forms.ToolTipIcon.Warning);
            }
            if (_screenFlip.HotkeyError is { } flipError)
            {
                viewModel.ScreenFlipStatus = flipError + " 仍可通过托盘操作。";
                _tray.ShowBalloonTip(5000, "屏幕翻转快捷键不可用", flipError, Forms.ToolTipIcon.Warning);
            }
            if (_screenLock.HotkeyError is { } lockError) viewModel.ScreenLockStatus = lockError + " 为保证能够解锁，锁定功能未启用。";
            else if (_screenLock.IsEnabled && _screenLock.IsSessionUnavailable) viewModel.ScreenLockStatus = _systemSession.State.Message;
        }
        catch (Exception exception)
        {
            MessageBox.Show($"启动失败：{exception.Message}", "Nebula Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _inputShuttingDown = true;
        _externalPluginRuntime?.Dispose();
        _widgetRuntime?.Dispose();
        _shortcutBindings?.Dispose();
        _instanceShutdown?.Dispose();
        _instanceActivation?.Dispose();
        _sourceSync?.Dispose();
        _screenLock?.Dispose();
        _systemSession?.Dispose();
        _foregroundInput?.Dispose();
        _networkEnvironment?.Dispose();
        _screenFlip?.Dispose();
        _hotkey?.Dispose();
        _tray?.ContextMenuStrip?.Dispose();
        _tray?.Dispose();
        _trayIcon?.Dispose();
        _instanceMutex?.Dispose();
        _lockDiagnostics?.Dispose();
        _shellWorker?.Dispose();
        _applicationRuntime?.Dispose();
        base.OnExit(e);
    }

    private void SynchronizeDesktopWidgetRuntime()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(SynchronizeDesktopWidgetRuntime));
            return;
        }
        if (_widgets?.IsSaving != false || !_startupReady || _inputShuttingDown) return;
        _widgetRuntime?.Synchronize();
        RefreshWidgetVisibility();
    }

    private void SynchronizeExternalPluginRuntime()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(SynchronizeExternalPluginRuntime));
            return;
        }
        if (_externalPlugins?.IsSaving != false || !_startupReady || _inputShuttingDown) return;
        _externalPluginRuntime?.Synchronize();
        RefreshWidgetVisibility();
    }

    private void RefreshWidgetVisibility()
    {
        var suppressed = !_startupReady || _inputShuttingDown || _widgetLockPending || _window?.IsVisible == true || _screenLock?.IsBlocking == true;
        _widgetRuntime?.SetSuppressed(suppressed);
        _externalPluginRuntime?.SetSuppressed(suppressed);
    }

    private bool CanInvokeDesktopWidgetShortcut(MainViewModel model) =>
        _startupReady && !_inputShuttingDown && !_widgetLockPending && _screenLock?.IsBlocking != true &&
        _shortcutBindings?.IsUpdating != true && !model.IsRecordingShortcut && !model.IsSavingShortcuts &&
        !model.IsSavingAuxiliaryFeatures && !model.IsSavingComponents && !model.IsSavingLayout && _widgets?.IsSaving != true;

    private void RevealDesktopWidget(MainViewModel model, DesktopWidgetKind kind)
    {
        if (!CanInvokeDesktopWidgetShortcut(model) || _widgets?.ModuleItem(kind)?.IsVisible != true) return;
        model.Hide();
        _widgetRuntime?.Reveal(kind);
    }

    private async Task<bool> SetDesktopWidgetEnabledAsync(MainViewModel model, DesktopWidgetKind kind, bool enabled)
    {
        if (_widgets is null || _shortcutBindings is null || !CanInvokeDesktopWidgetShortcut(model)) return false;
        var previous = _widgets.ModuleItem(kind)?.IsVisible == true;
        using var scope = _shortcutBindings.BeginUpdate();
        if (!_shortcutBindings.TrySetWidgetEnabled(kind, enabled, out var error))
            throw new InvalidOperationException(error ?? "小组件快捷键无法启用。");
        if (await _widgets.SetKindEnabledAsync(kind, enabled))
        {
            SynchronizeDesktopWidgetRuntime();
            return true;
        }
        if (!_shortcutBindings.TrySetWidgetEnabled(kind, previous, out var rollbackError))
            throw new InvalidOperationException((_widgets.Error ?? "小组件未保存。") + " 快捷键恢复失败：" + rollbackError);
        return false;
    }

    private void SynchronizeDesktopWidgetHotkeys(MainViewModel model)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SynchronizeDesktopWidgetHotkeys(model)));
            return;
        }
        if (_widgets?.IsSaving != false || _shortcutBindings is null || !_startupReady ||
            _shortcutBindings.IsUpdating || _inputShuttingDown || _screenLock?.CanReconfigureShortcut != true) return;
        try
        {
            using var scope = _shortcutBindings.BeginUpdate();
            foreach (var kind in Enum.GetValues<DesktopWidgetKind>())
                if (!_shortcutBindings.TrySetWidgetEnabled(kind, _widgets.ModuleItem(kind)?.IsVisible == true, out var error))
                    model.Status = error ?? "小组件快捷键未更新。";
        }
        catch (InvalidOperationException exception) { model.Status = exception.Message; }
    }

    private Task<bool> PrepareMaintenanceExitAsync(CancellationToken cancellationToken)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return Task.FromResult(false);
        return Dispatcher.InvokeAsync(async () =>
            _exitPreparation is not null && await _exitPreparation.PrepareAsync(cancellationToken)).Task.Unwrap();
    }

    private void CompleteMaintenanceExit()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(FinishPreparedExit));
    }

    private void FinishPreparedExit()
    {
        if (_exitPreparation?.IsPrepared != true) return;
        _window?.PrepareQuit();
        _window?.Quit();
        Shutdown();
    }

    private void OnExistingInstanceActivation()
    {
        if (_inputShuttingDown || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        var epoch = Interlocked.Read(ref _instanceActivationEpoch);
        if (_screenLock?.IsBlocking == true)
        { _instanceActivation?.TryConsumePendingActivation(); return; }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_startupReady || _inputShuttingDown || epoch != Interlocked.Read(ref _instanceActivationEpoch)) return;
            if (_instanceActivation?.TryConsumePendingActivation() == true) _window?.ActivateExistingOverlay();
        }));
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _screenLock?.Dispose();
        base.OnSessionEnding(e);
    }

    private static string ScanStatus(int count, int excludedCount, IReadOnlyList<string> warnings) =>
        $"已收录 {count} 个应用，扫描忽略 {excludedCount} 个辅助入口；需要时可手动导入。" +
        (warnings.Count == 0 ? "" : " " + string.Join("；", warnings));
}
