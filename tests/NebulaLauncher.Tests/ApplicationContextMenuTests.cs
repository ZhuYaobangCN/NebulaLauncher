using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using Xunit;

namespace NebulaLauncher.Tests;

public sealed class ApplicationContextMenuTests
{
    [Fact]
    public void PlacementExpandsDownRightWhenSpaceIsAvailable()
    {
        var bounds = ContextMenuPlacement.Place(new LayoutPoint(240, 180), 264, 300, new Viewport(1280, 800));
        Assert.Equal(240, bounds.Left);
        Assert.Equal(180, bounds.Top);
        Assert.False(bounds.OpensLeft);
        Assert.False(bounds.OpensUp);
    }

    [Fact]
    public void PlacementFlipsLeftNearRightEdgeAndUpNearBottomEdge()
    {
        var nearRight = ContextMenuPlacement.Place(new LayoutPoint(1220, 180), 264, 300, new Viewport(1280, 800));
        Assert.True(nearRight.OpensLeft);
        Assert.False(nearRight.OpensUp);
        Assert.Equal(1220 - 264, nearRight.Left);
        Assert.Equal(180, nearRight.Top);

        var nearBottom = ContextMenuPlacement.Place(new LayoutPoint(240, 740), 264, 300, new Viewport(1280, 800));
        Assert.False(nearBottom.OpensLeft);
        Assert.True(nearBottom.OpensUp);
        Assert.Equal(240, nearBottom.Left);
        Assert.Equal(740 - 300, nearBottom.Top);

        var corner = ContextMenuPlacement.Place(new LayoutPoint(1250, 770), 264, 300, new Viewport(1280, 800));
        Assert.True(corner.OpensLeft);
        Assert.True(corner.OpensUp);
        Assert.InRange(corner.Left, ContextMenuPlacement.DefaultMargin, 1280 - ContextMenuPlacement.DefaultMargin - 264);
        Assert.InRange(corner.Top, ContextMenuPlacement.DefaultMargin, 800 - ContextMenuPlacement.DefaultMargin - 300);
    }

    [Fact]
    public void PlacementClampsInsideCompactViewportAndHandlesInvalidInputs()
    {
        var topLeft = ContextMenuPlacement.Place(new LayoutPoint(2, 3), 264, 300, new Viewport(640, 480));
        Assert.Equal(ContextMenuPlacement.DefaultMargin, topLeft.Left);
        Assert.Equal(ContextMenuPlacement.DefaultMargin, topLeft.Top);

        var centerCompact = ContextMenuPlacement.Place(new LayoutPoint(500, 380), 264, 300, new Viewport(640, 480));
        Assert.True(centerCompact.Left >= ContextMenuPlacement.DefaultMargin);
        Assert.True(centerCompact.Left + 264 <= 640 - ContextMenuPlacement.DefaultMargin);
        Assert.True(centerCompact.Top >= ContextMenuPlacement.DefaultMargin);
        Assert.True(centerCompact.Top + 300 <= 480 - ContextMenuPlacement.DefaultMargin);

        var oversized = ContextMenuPlacement.Place(new LayoutPoint(100, 100), 400, 500, new Viewport(320, 240));
        Assert.Equal(0, oversized.Left);
        Assert.Equal(0, oversized.Top);

        var nonFinite = ContextMenuPlacement.Place(new LayoutPoint(double.NaN, double.PositiveInfinity), 264, 300, new Viewport(1280, 800));
        Assert.True(double.IsFinite(nonFinite.Left) && double.IsFinite(nonFinite.Top));
        Assert.InRange(nonFinite.Left, ContextMenuPlacement.DefaultMargin, 1280 - ContextMenuPlacement.DefaultMargin - 264);
        Assert.InRange(nonFinite.Top, ContextMenuPlacement.DefaultMargin, 800 - ContextMenuPlacement.DefaultMargin - 300);
    }

    [Fact]
    public async Task ContextMenuOpensCompactFirstThenExpandsSectionsAndReturnsCleanly()
    {
        var fixture = new Fixture();
        fixture.Model.Expand("work");
        var tile = fixture.Model.Tiles.Single(t => t.Id == "word");

        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(tile));
        Assert.True(fixture.Model.IsApplicationSettingsOpen);
        Assert.True(fixture.Model.IsApplicationContextMenuOpen);
        Assert.False(fixture.Model.IsApplicationDetailSettingsOpen);
        Assert.False(fixture.Model.IsSceneInteractive);
        Assert.Equal("默认", fixture.Model.ApplicationLaunchSummary);
        Assert.Equal("默认", fixture.Model.ApplicationIconSummary);
        Assert.Equal("保持当前", fixture.Model.ApplicationInputSummary);
        Assert.Equal("不限制", fixture.Model.ApplicationNetworkSummary);

        Assert.True(fixture.Model.OpenApplicationDetailSettings(ApplicationDetailSection.Network));
        Assert.True(fixture.Model.IsApplicationSettingsOpen);
        Assert.False(fixture.Model.IsApplicationContextMenuOpen);
        Assert.True(fixture.Model.IsApplicationDetailSettingsOpen);
        Assert.True(fixture.Model.IsNetworkDetailSection);
        Assert.False(fixture.Model.IsLaunchDetailSection);

        Assert.True(fixture.Model.SelectApplicationDetailSection(ApplicationDetailSection.Input));
        Assert.True(fixture.Model.IsInputDetailSection);
        Assert.False(fixture.Model.IsNetworkDetailSection);

        Assert.True(fixture.Model.ReturnToApplicationContextMenu());
        Assert.True(fixture.Model.IsApplicationSettingsOpen);
        Assert.True(fixture.Model.IsApplicationContextMenuOpen);
        Assert.False(fixture.Model.IsApplicationDetailSettingsOpen);

        Assert.True(fixture.Model.OpenApplicationDetailSettings(ApplicationDetailSection.Icon));
        fixture.Model.CloseApplicationSettings();
        Assert.False(fixture.Model.IsApplicationSettingsOpen);
        Assert.False(fixture.Model.IsApplicationContextMenuOpen);
        Assert.False(fixture.Model.IsApplicationDetailSettingsOpen);
        Assert.True(fixture.Model.IsSceneInteractive);

        // Reopening always starts back at the compact context menu.
        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(tile));
        Assert.True(fixture.Model.IsApplicationContextMenuOpen);
        Assert.False(fixture.Model.IsApplicationDetailSettingsOpen);
    }

    [Fact]
    public async Task SummariesReflectSavedSettingsAndRuntimeStateImmediately()
    {
        var fixture = new Fixture();
        fixture.Model.Expand("work");
        await fixture.Model.RefreshRuntimeStateAsync();
        var tile = fixture.Model.Tiles.Single(t => t.Id == "word");
        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(tile));

        Assert.Equal("运行中 · 2 个窗口", fixture.Model.ApplicationContextSubtitle);
        Assert.Equal("#5DF2DA", fixture.Model.ApplicationContextStatusDotColor);

        Assert.True(fixture.Model.OpenApplicationDetailSettings(ApplicationDetailSection.Launch));
        fixture.Model.OverrideLaunchArguments = true;
        fixture.Model.LaunchArguments = "--profile work";
        Assert.True(await fixture.Model.SaveLaunchOptionsAsync());
        Assert.Equal("自定义参数", fixture.Model.ApplicationLaunchSummary);

        fixture.Model.LaunchElevated = true;
        Assert.True(await fixture.Model.SaveLaunchOptionsAsync());
        Assert.Equal("已设 2 项", fixture.Model.ApplicationLaunchSummary);

        Assert.True(fixture.Model.SelectApplicationDetailSection(ApplicationDetailSection.Icon));
        Assert.True(await fixture.Model.CaptureApplicationIconAsync("custom.png"));
        Assert.Equal("已自定义", fixture.Model.ApplicationIconSummary);

        Assert.True(fixture.Model.SelectApplicationDetailSection(ApplicationDetailSection.Input));
        fixture.Model.SelectedInputProfile = fixture.Model.InputProfiles.Single(p => p.Id == "en-us");
        fixture.Model.InputExecutablePath = @"C:\Fixture\word.exe";
        Assert.True(await fixture.Model.SaveInputRuleAsync());
        Assert.Equal("English (US)", fixture.Model.ApplicationInputSummary);

        Assert.True(fixture.Model.SelectApplicationDetailSection(ApplicationDetailSection.Network));
        fixture.Model.Network.Condition = NetworkConditionKind.ProxyOff;
        Assert.True(await fixture.Model.Network.SaveRuleAsync());
        Assert.Equal("关闭代理", fixture.Model.ApplicationNetworkSummary);

        fixture.Runtime.Windows = 0;
        fixture.Runtime.Running = true;
        await fixture.Model.RefreshRuntimeStateAsync();
        Assert.Equal("后台运行中", fixture.Model.ApplicationContextSubtitle);
        Assert.Equal("#FFB254", fixture.Model.ApplicationContextStatusDotColor);
    }

    [Fact]
    public async Task OpenApplicationFromMenuRespectsActivationFlowAndGuards()
    {
        var fixture = new Fixture();
        fixture.Runtime.Windows = 0;
        fixture.Runtime.Running = false;
        fixture.Model.Expand("work");
        var tile = fixture.Model.Tiles.Single(t => t.Id == "word");
        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(tile));
        Assert.True(fixture.Model.CanOpenApplicationFromMenu);

        await fixture.Model.OpenApplicationFromMenuAsync();
        Assert.False(fixture.Model.IsApplicationSettingsOpen);
        Assert.Equal(1, fixture.Launcher.Count);
        Assert.Equal("word", fixture.Launcher.LastId);
        Assert.Equal(LauncherStage.Hidden, fixture.Model.Session.Stage);
    }

    [Fact]
    public async Task DetailExpansionAndReturnAreBlockedWhileSavingLayout()
    {
        var saveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture();
        fixture.Model.SaveLayoutAsync = _ => saveGate.Task;
        fixture.Model.Expand("work");
        var tile = fixture.Model.Tiles.Single(t => t.Id == "word");
        Assert.True(await fixture.Model.OpenApplicationSettingsAsync(tile));
        Assert.True(fixture.Model.OpenApplicationDetailSettings(ApplicationDetailSection.Launch));

        var saving = fixture.Model.SaveLaunchOptionsAsync();
        Assert.True(fixture.Model.IsSavingLayout);
        Assert.False(fixture.Model.CanReturnToApplicationMenu);
        Assert.False(fixture.Model.ReturnToApplicationContextMenu());
        Assert.False(fixture.Model.CanOpenApplicationFromMenu);

        saveGate.SetResult();
        Assert.True(await saving);
        Assert.True(fixture.Model.CanReturnToApplicationMenu);
        Assert.True(fixture.Model.ReturnToApplicationContextMenu());
    }

    private sealed class Fixture
    {
        public CountingLauncher Launcher { get; } = new();
        public RuntimeFixture Runtime { get; } = new();
        public MainViewModel Model { get; }

        public Fixture()
        {
            var catalog = new CatalogSnapshot(
                [new("work", "办公学习", "#73A6BB")],
                [new("word", "Word", "work", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\word.exe"))]);
            Model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), Launcher, false,
                inputMethods: new InputFixture(), runtime: Runtime)
            {
                SaveLayoutAsync = _ => Task.CompletedTask,
                IconStore = new IconStoreFixture()
            };
            Model.Open();
        }
    }

    private sealed class CountingLauncher : IApplicationLauncher
    {
        public int Count;
        public string? LastId;
        public void Launch(LauncherItem item) { Count++; LastId = item.Id; }
    }

    private sealed class RuntimeFixture : IApplicationRuntime
    {
        public int Windows = 2;
        public bool Running = true;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) =>
            Task.FromResult(new PreparedApplication(item, @"C:\Fixture\word.exe"));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ApplicationWindow>>(Enumerable.Range(1, Windows).Select(i => new ApplicationWindow(i.ToString(), $"Word {i}", path, 1)).ToArray());
        public bool TryActivate(ApplicationWindow window) => true;
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(Running ? new HashSet<string> { "word" } : new HashSet<string>());
        public Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, ApplicationRuntimePresence>>(new Dictionary<string, ApplicationRuntimePresence>
            {
                ["word"] = new(@"C:\Fixture\word.exe", Windows, Running)
            });
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class InputFixture : IInputMethodController
    {
        public IReadOnlyList<InputMethodProfile> GetProfiles() => [new("en-us", "English (US)")];
        public IDisposable BeginLauncherEnglish() => new Scope();
        public bool Apply(ForegroundApplication foreground, string profileId, out string? error) { error = null; return true; }
        private sealed class Scope : IDisposable { public void Dispose() { } }
    }

    private sealed class IconStoreFixture : IApplicationIconStore
    {
        public Task<string> CaptureAsync(string sourcePath, CancellationToken token = default) => Task.FromResult("shortcuts/icons/custom/fixture.png");
        public Task<byte[]?> ReadAsync(string path, CancellationToken token = default) => Task.FromResult<byte[]?>([1, 2, 3, 4]);
        public Task DeleteAsync(string path, CancellationToken token = default) => Task.CompletedTask;
    }
}
