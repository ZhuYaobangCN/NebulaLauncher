using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class RuntimePresenceTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task NativeLinkInspectionSeparatesVisibleWindowsFromBackgroundProcesses(int windowCount, bool processRunning)
    {
        var root = Root(); var executable = Path.Combine(root, "fixture.exe");
        await File.WriteAllTextAsync(executable, "metadata fixture; never executed");
        using var worker = new ShellStaWorker();
        var item = await CreateLinkAsync(worker, root, executable);
        var windows = Enumerable.Range(1, windowCount).Select(i => new ApplicationWindow(i.ToString(), "Fixture " + i, executable.ToUpperInvariant(), (uint)i)).ToArray();
        IReadOnlySet<string> processes = processRunning ? new HashSet<string>([executable.ToUpperInvariant()], StringComparer.Ordinal) : new HashSet<string>();
        using var runtime = new WindowsApplicationRuntime(worker, Path.Combine(root, "launches"), () => windows, () => processes);

        var presence = Assert.Single(await runtime.InspectItemsAsync([item], default)).Value;
        Assert.Equal(executable, presence.ExecutablePath);
        Assert.Equal(windowCount, presence.WindowCount);
        Assert.Equal(processRunning, presence.ProcessRunning);
        Assert.Equal(windowCount > 0, presence.HasWindows);
        Assert.Equal(processRunning || windowCount > 0, presence.IsRunning);
        Assert.Equal(presence.IsRunning, (await runtime.RunningItemsAsync([item], default)).Contains(item.Id));
        Assert.Equal("metadata fixture; never executed", await File.ReadAllTextAsync(executable));
    }

    [Fact]
    public async Task SimilarProcessPathsAndUnresolvedProtocolsDoNotClaimAnExistingApplication()
    {
        var root = Root(); var executable = Path.Combine(root, "fixture.exe");
        await File.WriteAllTextAsync(executable, "never executed");
        using var worker = new ShellStaWorker(); var item = await CreateLinkAsync(worker, root, executable);
        var unrelatedPath = Path.Combine(root, "other", "fixture.exe");
        var windows = new[] { new ApplicationWindow("1", "Same display name", unrelatedPath, 7) };
        IReadOnlySet<string> processes = new HashSet<string>([unrelatedPath], StringComparer.OrdinalIgnoreCase);
        using var runtime = new WindowsApplicationRuntime(worker, Path.Combine(root, "launches"), () => windows, () => processes);
        var protocol = new LauncherItem("protocol", "Word", "g", "manual", new(LaunchTargetKind.Uri, "fixture-protocol://application"));

        var states = await runtime.InspectItemsAsync([item, protocol], default);
        Assert.Equal(executable, states[item.Id].ExecutablePath);
        Assert.False(states[item.Id].IsRunning); Assert.False(states[item.Id].HasWindows);
        Assert.Null(states[protocol.Id].ExecutablePath); Assert.False(states[protocol.Id].IsRunning);
        Assert.Empty(await runtime.FindWindowsAsync(executable, default));
    }

    [Fact]
    public async Task DefaultInspectionRemainsCompatibleWithLegacyRuntimeFixtures()
    {
        IApplicationRuntime runtime = new LegacyRuntime();
        var item = Item(); var other = item with { Id = "other" };
        var states = await runtime.InspectItemsAsync([item, other], default);
        Assert.True(states[item.Id].IsRunning);
        Assert.False(states[other.Id].IsRunning);
    }

    [Fact]
    public async Task OldInspectionCannotOverwriteAReopenedSceneOrPublishWhileHidden()
    {
        var waiting = new TaskCompletionSource<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new PresenceRuntime { Inspection = () => waiting.Task };
        var model = Create(runtime, new Counter());
        model.Open(); var firstRefresh = model.RefreshRuntimeStateAsync(); model.Hide();
        waiting.SetResult(States(new("fixture.exe", 3, true))); await firstRefresh;
        Assert.Empty(model.RunningItems); Assert.Empty(model.RuntimePresence);

        waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Inspection = () => waiting.Task; model.Open(); var oldRefresh = model.RefreshRuntimeStateAsync(); model.Hide();
        runtime.Inspection = () => Task.FromResult(States(new("fixture.exe", 0, false)));
        model.Open(); await model.RefreshRuntimeStateAsync();
        waiting.SetResult(States(new("fixture.exe", 3, true))); await oldRefresh;
        Assert.False(model.RuntimePresence["a"].IsRunning); Assert.Empty(model.RunningItems);
    }

    [Fact]
    public async Task OlderInspectionInTheSameOpenSceneCannotReplaceTheLatestSnapshot()
    {
        var waiting = new TaskCompletionSource<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new PresenceRuntime { Inspection = () => waiting.Task }; var model = Create(runtime, new Counter());
        model.Open(); var olderRefresh = model.RefreshRuntimeStateAsync();
        runtime.Inspection = () => Task.FromResult(States(new("fixture.exe", 1, true)));
        await model.RefreshRuntimeStateAsync();
        waiting.SetResult(States(new("fixture.exe", 3, true))); await olderRefresh;
        Assert.Equal(1, model.RuntimePresence["a"].WindowCount);
    }

    [Fact]
    public async Task FailedNativeWindowSnapshotDoesNotFallBackToShellAsIfNoWindowExisted()
    {
        var root = Root(); var executable = Path.Combine(root, "fixture.exe"); await File.WriteAllTextAsync(executable, "never executed");
        using var worker = new ShellStaWorker(); var item = await CreateLinkAsync(worker, root, executable);
        using var runtime = new WindowsApplicationRuntime(worker, Path.Combine(root, "launches"),
            () => throw new IOException("window snapshot fixture failure"), () => new HashSet<string>());
        var launcher = new Counter();
        var model = new MainViewModel(new([new("g", "分类", "#73A6BB")], [item]), new(), new HoneycombLayoutEngine(), launcher, true, runtime: runtime);
        model.Open(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        Assert.Equal(0, launcher.Count); Assert.Empty(model.LastActivationStatus);
        Assert.Contains("window snapshot fixture failure", model.Status); Assert.Equal(LauncherStage.Search, model.Session.Stage);
    }

    [Fact]
    public async Task OpenApplicationSettingsReceivesUpdatedRuntimeExplanationWithoutChangingItsContext()
    {
        var runtime = new PresenceRuntime(); var model = Create(runtime, new Counter());
        model.Open(); model.SearchInitial('w'); Assert.True(await model.OpenApplicationSettingsAsync(model.KeyboardTile!));
        var notifications = new HashSet<string>();
        model.PropertyChanged += (_, e) => { if (e.PropertyName is { } name) notifications.Add(name); };
        runtime.ProcessRunning = true; await model.RefreshRuntimeStateAsync();
        Assert.Contains("后台", model.ApplicationRuntimeStatus);
        Assert.Contains(nameof(MainViewModel.ApplicationRuntimeStatus), notifications);
        Assert.True(model.IsApplicationSettingsOpen); model.CloseApplicationSettings();
        Assert.Equal(LauncherStage.Search, model.Session.Stage); Assert.Equal("a", model.KeyboardTileId);
    }

    [Theory]
    [InlineData(0, "后台")]
    [InlineData(1, "切回")]
    public async Task BackgroundRecoveryAndDirectWindowSwitchRetainNetworkGuardAndReportTheirDifferentActions(int windows, string action)
    {
        var runtime = new PresenceRuntime { Windows = windows, ProcessRunning = true }; var launcher = new Counter(); var network = new NetworkFixture();
        var model = Create(runtime, launcher, new(NetworkConditionKind.ProxyOff), network);
        model.Open(); await model.RefreshRuntimeStateAsync(); model.SearchInitial('w');
        Assert.Contains(windows == 0 ? "后台" : "窗口", model.RuntimeDescription("a"));
        await model.ActivateKeyboardSelectionAsync();
        Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, runtime.Activated); Assert.Equal(0, launcher.Count);
        Assert.Empty(model.LastActivationStatus);

        network.State = new(false, false, "rule", []); await model.RecheckNetworkAsync();
        Assert.Equal(windows == 0 ? 1 : 0, launcher.Count);
        Assert.Equal(windows == 0 ? 0 : 1, runtime.Activated);
        Assert.Contains(action, model.LastActivationStatus); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open(); Assert.Contains(action, model.Status);
    }

    [Fact]
    public async Task ExplicitNewInstanceDoesNotActivateKnownExistingWindow()
    {
        var runtime = new PresenceRuntime { Windows = 1, ProcessRunning = true }; var launcher = new Counter();
        var model = Create(runtime, launcher, preferExisting: false);
        model.Open(); await model.RefreshRuntimeStateAsync(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        Assert.Equal(1, launcher.Count); Assert.Equal(0, runtime.Activated);
        Assert.Contains("已请求打开", model.LastActivationStatus);
    }

    [Fact]
    public async Task AClosedMatchedWindowDoesNotBecomeShellRecoveryOrReportSuccess()
    {
        var runtime = new PresenceRuntime { Windows = 1, ProcessRunning = true, ActivateSuccess = false }; var launcher = new Counter();
        var model = Create(runtime, launcher);
        model.Open(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        Assert.Equal(0, launcher.Count); Assert.Equal(0, runtime.Activated);
        Assert.Empty(model.LastActivationStatus); Assert.Contains("未新开", model.Status);
        Assert.Equal(LauncherStage.Search, model.Session.Stage);
    }

    [Fact]
    public async Task HiddenNetworkRequestCannotRestoreABackgroundProcessAfterLateSuccess()
    {
        var waiting = new TaskCompletionSource<NetworkEnvironmentState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var network = new NetworkFixture { Pending = waiting.Task }; var launcher = new Counter();
        var model = Create(new PresenceRuntime { ProcessRunning = true }, launcher, new(NetworkConditionKind.ProxyOff), network);
        model.Open(); model.SearchInitial('w'); var launch = model.ActivateKeyboardSelectionAsync();
        Assert.True(model.IsLaunchPromptOpen); model.Hide(); waiting.SetResult(new(false, false, "rule", [])); await launch;
        Assert.Equal(0, launcher.Count); Assert.Empty(model.LastActivationStatus);
        Assert.False(model.IsLaunchPromptOpen); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    private static LauncherItem Item() => new("a", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"));
    private static IReadOnlyDictionary<string, ApplicationRuntimePresence> States(ApplicationRuntimePresence presence) => new Dictionary<string, ApplicationRuntimePresence> { ["a"] = presence };
    private static MainViewModel Create(PresenceRuntime runtime, Counter launcher, AppNetworkRule? rule = null, NetworkFixture? network = null, bool preferExisting = true) =>
        new(new([new("g", "分类", "#73A6BB")], [Item()]), new(), new HoneycombLayoutEngine(), launcher, true,
            [new("a", NetworkRule: rule) { LaunchOptions = new() { PreferExistingWindow = preferExisting } }], networkEnvironment: network, runtime: runtime);
    private static string Root()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "presence-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root); return root;
    }
    private static async Task<LauncherItem> CreateLinkAsync(ShellStaWorker worker, string root, string executable)
    {
        var link = Path.Combine(root, "fixture.lnk");
        await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(link, new(executable, WorkingDirectory: root)); return true; });
        return Item() with { Target = new(LaunchTargetKind.Shortcut, link) };
    }
    private sealed class Counter : IApplicationLauncher { public int Count; public void Launch(LauncherItem item) => Count++; }
    private sealed class LegacyRuntime : IApplicationRuntime
    {
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Task.FromResult(new PreparedApplication(item, null));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>([]);
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Legacy probe must not activate windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "a" });
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }
    private sealed class PresenceRuntime : IApplicationRuntime
    {
        public int Windows, Activated; public bool ProcessRunning, ActivateSuccess = true;
        public Func<Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>>>? Inspection;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Task.FromResult(new PreparedApplication(item, "fixture.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>(
            Enumerable.Range(1, Windows).Select(i => new ApplicationWindow(i.ToString(), "Window " + i, path, (uint)i)).ToArray());
        public bool TryActivate(ApplicationWindow window) { if (!ActivateSuccess) return false; Activated++; return true; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(
            ProcessRunning || Windows > 0 ? new HashSet<string> { "a" } : new HashSet<string>());
        public Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Inspection?.Invoke() ?? Task.FromResult(States(new("fixture.exe", Windows, ProcessRunning)));
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }
    private sealed class NetworkFixture : INetworkEnvironment
    {
        public NetworkEnvironmentState State = new(true, false, "rule", []);
        public Task<NetworkEnvironmentState>? Pending;
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken token = default) => Pending ?? Task.FromResult(State);
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken token = default) => throw new InvalidOperationException("Presence tests must not request a proxy change.");
    }
}
