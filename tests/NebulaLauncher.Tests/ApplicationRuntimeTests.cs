using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class ApplicationRuntimeTests
{
    [Theory]
    [InlineData(0, true, 1, 0)]
    [InlineData(1, true, 0, 1)]
    [InlineData(2, true, 0, 1)]
    [InlineData(2, false, 1, 0)]
    public async Task ExistingWindowsAreChosenOrNewInstancesLaunched(int windows, bool prefer, int launches, int switches)
    {
        var runtime = new RuntimeFixture(windows); var launcher = new Counter();
        var model = Create(runtime, launcher, [new("a") { LaunchOptions = new() { PreferExistingWindow = prefer } }]);
        model.Open(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        if (windows == 2 && prefer)
        {
            Assert.True(model.IsActivationPanelOpen); Assert.False(model.SearchInitial('a'));
            model.SelectedWindow = model.WindowChoices[1]; await model.ChooseWindowAsync(); Assert.Equal("2", runtime.LastWindow);
        }
        Assert.Equal(launches, launcher.Count); Assert.Equal(switches, runtime.Activated);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task WindowSelectionStillUsesNetworkGuardAndCancellationDoesNotLaunch()
    {
        var runtime = new RuntimeFixture(2); var launcher = new Counter();
        var model = Create(runtime, launcher, [new("a", NetworkRule: new(NetworkConditionKind.ProxyOff))]);
        model.Open(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        await model.ChooseWindowAsync(); Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, runtime.Activated);
        model.CancelPendingLaunch(); Assert.Equal("a", model.KeyboardTileId); Assert.Equal(0, launcher.Count);
        await model.ActivateKeyboardSelectionAsync(); await model.ChooseWindowAsync(true);
        Assert.True(model.IsLaunchPromptOpen); Assert.Equal(0, launcher.Count); model.Hide();
        Assert.False(model.IsActivationPanelOpen); Assert.False(model.IsLaunchPromptOpen);
    }

    [Fact]
    public async Task LatePreparationAndClosedWindowsNeverFallBackToUnexpectedLaunch()
    {
        var runtime = new RuntimeFixture(1) { Wait = new(TaskCreationOptions.RunContinuationsAsynchronously) }; var launcher = new Counter();
        var model = Create(runtime, launcher); model.Open(); model.SearchInitial('w');
        var pending = model.ActivateKeyboardSelectionAsync(); Assert.True(model.IsActivationPanelOpen); model.Hide();
        runtime.Wait.SetResult(new(new("a", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe")), "fixture.exe"));
        await pending; Assert.Equal(0, runtime.Activated); Assert.Equal(0, launcher.Count);
        runtime.Wait = null; runtime.ActivateSuccess = false; model.Open(); model.SearchInitial('w'); await model.ActivateKeyboardSelectionAsync();
        Assert.Contains("窗口已关闭", model.Status); Assert.Equal(0, launcher.Count); Assert.Equal(LauncherStage.Search, model.Session.Stage);
    }

    [Fact]
    public async Task LaunchOptionsPersistWithoutErasingOtherRulesAndSaveFailureKeepsOldOptions()
    {
        var root = Root(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var old = new UserCustomization("a", CategoryId: "g", Hidden: false, NetworkRule: new(NetworkConditionKind.ProxyOff), InputRule: new("profile", "English"))
        { LaunchOptions = new() { AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(17) } }, AdditionalData = new() { ["custom"] = JsonSerializer.SerializeToElement("keep") } };
        var model = Create(new(0), new(), [old]); model.SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes);
        model.Open(); model.SearchInitial('w'); await model.OpenApplicationSettingsAsync(model.KeyboardTile!);
        model.PreferExistingWindow = false; model.OverrideLaunchArguments = true; model.LaunchArguments = "--profile work"; model.LaunchElevated = true; model.LaunchWorkingDirectory = root;
        Assert.True(await model.SaveLaunchOptionsAsync());
        var saved = Assert.Single(await store.LoadCustomizationsAsync()); Assert.Equal(old.NetworkRule, saved.NetworkRule); Assert.Equal(old.InputRule, saved.InputRule);
        Assert.Equal("keep", saved.AdditionalData!["custom"].GetString()); Assert.Equal(17, saved.LaunchOptions!.AdditionalData!["future"].GetInt32());
        Assert.False(saved.LaunchOptions.PreferExistingWindow); Assert.True(saved.LaunchOptions.RunAsAdministrator); Assert.Equal("--profile work", saved.LaunchOptions.Arguments);
        model.SaveLayoutAsync = _ => throw new IOException("fixture"); model.LaunchArguments = "different"; Assert.False(await model.SaveLaunchOptionsAsync());
        Assert.Equal("--profile work", Assert.Single(await store.LoadCustomizationsAsync()).LaunchOptions!.Arguments);
        model.CloseApplicationSettings(); Assert.False(await model.SaveLaunchOptionsAsync());
    }

    [Fact]
    public async Task NativePreparationKeepsOriginalLinkAndChecksTargetsOnlyWhenRequested()
    {
        var root = Root(); var executable = Path.Combine(root, "fixture.exe"); await File.WriteAllTextAsync(executable, "never executed");
        var source = Path.Combine(root, "fixture.lnk"); using var worker = new ShellStaWorker();
        await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(source, new(executable, "--old", WorkingDirectory: root)); return true; });
        var original = await File.ReadAllBytesAsync(source); using var runtime = new WindowsApplicationRuntime(worker, Path.Combine(root, "launches"));
        var item = new LauncherItem("a", "Word", "g", "manual", new(LaunchTargetKind.Shortcut, source));
        var prepared = await runtime.PrepareAsync(item, new() { Arguments = "--new", WorkingDirectory = root, RunAsAdministrator = true }, default);
        Assert.NotEqual(source, prepared.Item.Target.Value); Assert.True(prepared.Item.Target.RunAsAdministrator); Assert.Equal(executable, prepared.ExecutablePath);
        var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(prepared.Item.Target.Value)); Assert.Equal("--new", metadata.Arguments); Assert.Equal(root, metadata.WorkingDirectory);
        Assert.Equal(original, await File.ReadAllBytesAsync(source)); File.Delete(executable);
        Assert.Empty(await runtime.MissingShortcutsAsync([item], default));
        await Assert.ThrowsAsync<FileNotFoundException>(() => runtime.PrepareAsync(item, new(), default));
        File.Delete(source); Assert.Equal("Word", Assert.Single(await runtime.MissingShortcutsAsync([item], default)));
        runtime.Dispose(); Assert.False(File.Exists(prepared.Item.Target.Value));
    }

    [Fact]
    public async Task RunningAndMissingEntryProbesOnlyAffectPresentation()
    {
        var runtime = new RuntimeFixture(1) { Missing = ["Lost"] }; var launcher = new Counter(); var model = Create(runtime, launcher);
        model.Open(); await model.RefreshRuntimeStateAsync(); Assert.Contains("a", model.RunningItems); Assert.Contains("Lost", model.Status); Assert.Equal(0, launcher.Count);
    }

    private static MainViewModel Create(RuntimeFixture runtime, Counter launcher, IReadOnlyList<UserCustomization>? overrides = null) =>
        new(new([new("g", "分类", "#73A6BB")], [new("a", "Word", "g", "fixture", new(LaunchTargetKind.Executable, "fixture.exe"))]), new(), new HoneycombLayoutEngine(), launcher, true, overrides, runtime: runtime);
    private static string Root() { var path = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "runtime-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return Path.GetFullPath(path); }
    private sealed class Counter : IApplicationLauncher { public int Count; public void Launch(LauncherItem item) => Count++; }
    private sealed class RuntimeFixture(int count) : IApplicationRuntime
    {
        public int Activated; public string? LastWindow; public bool ActivateSuccess = true; public IReadOnlyList<string> Missing = [];
        public TaskCompletionSource<PreparedApplication>? Wait;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Wait?.Task ?? Task.FromResult(new PreparedApplication(item, "fixture.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>(Enumerable.Range(1, count).Select(i => new ApplicationWindow(i.ToString(), "Window " + i, path, (uint)i)).ToArray());
        public bool TryActivate(ApplicationWindow window) { if (!ActivateSuccess) return false; Activated++; LastWindow = window.Token; return true; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(count > 0 ? new HashSet<string> { "a" } : new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult(Missing);
    }
}
