using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class RecentApplicationsViewModelTests
{
    [Fact]
    public async Task OnlySuccessfulLaunchesPromoteIdentityAndKeepOtherSettings()
    {
        var launcher = new Launcher(); var model = Model(launcher);
        var snapshots = new List<IReadOnlyList<string>>();
        model.SaveRecentApplications = ids => { snapshots.Add(ids.ToArray()); return Task.CompletedTask; };
        model.Open(); model.Expand("g");
        await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app1"));
        Assert.Equal(new[] { "app1" }, model.Settings.RecentApplicationIds);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open(); model.Expand("g");
        await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app2"));
        model.Open(); Assert.True(await model.ActivateRecentApplicationAsync("app1"));
        await model.FlushRecentApplicationsAsync();
        Assert.Equal(new[] { "app1", "app2" }, model.Settings.RecentApplicationIds);
        Assert.Equal(3, launcher.Items.Count); Assert.Equal(3, snapshots.Count);
        Assert.Equal("keep", model.Settings.AdditionalData!["future"].GetString());
        Assert.Equal(35, model.Settings.TransparencyPercent);
    }

    [Fact]
    public async Task RecentActivationKeepsNetworkGuardAndPromotesOnlyAfterRecheckSucceeds()
    {
        var launcher = new Launcher(); var network = new Network();
        var model = Model(launcher, ["app2", "app1"], [new("app1", NetworkRule: new(NetworkConditionKind.ProxyOff))], network);
        model.Open(); Assert.True(await model.ActivateRecentApplicationAsync(1));
        Assert.True(model.IsLaunchPromptOpen); Assert.Empty(launcher.Items);
        Assert.Equal(new[] { "app2", "app1" }, model.Settings.RecentApplicationIds);
        Assert.False(await model.ActivateRecentApplicationAsync(0));
        network.State = network.State with { SystemProxyEnabled = false };
        await model.RecheckNetworkAsync();
        Assert.Equal("app1", Assert.Single(launcher.Items).Id);
        Assert.Equal(new[] { "app1", "app2" }, model.Settings.RecentApplicationIds);
    }

    [Fact]
    public async Task HidingRejectsLateNetworkSuccessWithoutRecordingOrLaunching()
    {
        var launcher = new Launcher(); var network = new Network { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var model = Model(launcher, ["app2", "app1"], [new("app1", NetworkRule: new(NetworkConditionKind.ProxyOff))], network);
        model.Open(); var activation = model.ActivateRecentApplicationAsync("app1");
        Assert.True(model.IsCheckingNetwork); model.Hide();
        network.Pending.SetResult(network.State with { SystemProxyEnabled = false }); await activation;
        Assert.Empty(launcher.Items); Assert.Equal(new[] { "app2", "app1" }, model.Settings.RecentApplicationIds);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingWindowUsesSameGuardAndFailedSwitchIsNotRecent(bool succeed)
    {
        var launcher = new Launcher(); var runtime = new Runtime { ActivateSucceeds = succeed };
        var model = Model(launcher, ["app2", "app1"], runtime: runtime);
        model.Open(); await model.ActivateRecentApplicationAsync("app1");
        Assert.Empty(launcher.Items); Assert.Equal(1, runtime.Activations);
        Assert.Equal(succeed ? "app1" : "app2", model.Settings.RecentApplicationIds[0]);
        Assert.Equal(succeed ? LauncherStage.Hidden : LauncherStage.Overview, model.Session.Stage);
    }

    [Fact]
    public async Task WindowChoiceAndCancellationDoNotRecordUntilSuccessfulActivation()
    {
        var runtime = new Runtime { Windows = 2 }; var model = Model(new(), ["app2", "app1"], runtime: runtime);
        model.Open(); await model.ActivateRecentApplicationAsync("app1");
        Assert.True(model.IsActivationPanelOpen); Assert.Equal("app2", model.Settings.RecentApplicationIds[0]);
        model.CancelPendingLaunch(); Assert.Equal(0, runtime.Activations);
        await model.ActivateRecentApplicationAsync("app1"); await model.ChooseWindowAsync();
        Assert.Equal(1, runtime.Activations); Assert.Equal("app1", model.Settings.RecentApplicationIds[0]);
    }

    [Fact]
    public async Task FailedLaunchDoesNotChangeHistoryOrWriteSettings()
    {
        var launcher = new Launcher { Failure = new IOException("missing target") }; var model = Model(launcher, ["app2", "app1"]);
        var writes = 0; model.SaveRecentApplications = _ => { writes++; return Task.CompletedTask; };
        model.Open(); await model.ActivateRecentApplicationAsync("app1");
        Assert.Equal(0, writes); Assert.Equal(new[] { "app2", "app1" }, model.Settings.RecentApplicationIds);
        Assert.Contains("missing target", model.Status); Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    [Fact]
    public async Task InvisibleAndStaleEntriesCannotLaunchAndRecentRightClickPreservesSearch()
    {
        var launcher = new Launcher(); var model = Model(launcher, ["app1", "app2"], [new("app1", Hidden: true)]);
        Assert.Equal("app2", Assert.Single(model.RecentApplications).Id);
        model.Open(); model.SearchInitial('a');
        var entry = Assert.Single(model.RecentApplications);
        Assert.True(await model.OpenApplicationSettingsAsync(entry.Tile));
        Assert.False(await model.ActivateRecentApplicationAsync(0));
        model.CloseApplicationSettings(); Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.False(await model.ActivateRecentApplicationAsync("app1"));
        Assert.False(await model.ActivateRecentApplicationAsync(-1)); Assert.False(await model.ActivateRecentApplicationAsync(10));
        model.SetCatalog(Catalog with { Items = Catalog.Items.Where(item => item.Id != entry.Id).ToArray() });
        Assert.False(await model.OpenApplicationSettingsAsync(entry.Tile)); Assert.False(await model.ActivateRecentApplicationAsync(entry.Id));
        Assert.Empty(launcher.Items); Assert.Equal(new[] { "app1", "app2" }, model.Settings.RecentApplicationIds);
    }

    [Fact]
    public async Task SaveQueueCannotOverwriteNewerHistoryAndFlushWaitsForAllWrites()
    {
        var model = Model(new()); var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshots = new List<IReadOnlyList<string>>();
        model.SaveRecentApplications = ids =>
        {
            snapshots.Add(ids.ToArray());
            if (snapshots.Count == 1) return pending.Task;
            secondStarted.SetResult(); return secondPending.Task;
        };
        model.Open(); model.Expand("g"); await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app1"));
        var flush = model.FlushAppearanceAsync(); var recentFlush = model.FlushRecentApplicationsAsync();
        model.Open(); model.Expand("g"); await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app2"));
        Assert.Single(snapshots); Assert.False(flush.IsCompleted);
        pending.SetResult(); await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(recentFlush.IsCompleted); Assert.False(flush.IsCompleted);
        secondPending.SetResult(); await Task.WhenAll(flush, recentFlush).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, snapshots.Count); Assert.Equal(new[] { "app2", "app1" }, snapshots[1]);
        Assert.Equal(new[] { "app2", "app1" }, model.Settings.RecentApplicationIds);
    }

    [Fact]
    public async Task PersistenceFailureKeepsSuccessfulLaunchAndInMemoryHistoryThenReportsOnOpening()
    {
        var launcher = new Launcher(); var model = Model(launcher);
        model.SaveRecentApplications = _ => throw new IOException("save fixture");
        model.Open(); model.Expand("g"); await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app1"));
        await model.FlushRecentApplicationsAsync(); Assert.Single(launcher.Items);
        Assert.Equal("app1", Assert.Single(model.RecentApplications).Id); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        model.Open(); Assert.Contains("最近使用记录未能保存", model.Status);
        model.SaveRecentApplications = _ => Task.CompletedTask; await model.ActivateRecentApplicationAsync(0);
        model.Open(); Assert.DoesNotContain("最近使用记录未能保存", model.Status);
    }

    [Fact]
    public async Task PanelsEditingAndHiddenStageSuspendRecentActionsWithoutChangingLayout()
    {
        var launcher = new Launcher(); var model = Model(launcher, ["app1"]);
        Assert.False(await model.ActivateRecentApplicationAsync(0)); model.Open(); var placements = model.Tiles.Select(tile => tile.Placement).ToArray();
        model.OpenSettings(); Assert.False(model.CanActivateRecentApplications); Assert.False(await model.ActivateRecentApplicationAsync(0));
        model.CloseSettings(); model.ToggleEditing(); Assert.False(await model.ActivateRecentApplicationAsync(0));
        model.ToggleEditing(); Assert.Equal(placements, model.Tiles.Select(tile => tile.Placement));
        Assert.Equal(104, model.RecentTopInset); model.SetViewport(new(640, 384)); Assert.Equal(104, model.RecentTopInset);
        Assert.Empty(launcher.Items);
    }

    [Theory]
    [InlineData(16, 32, 56, 60)]
    [InlineData(40, 80, 84, 88)]
    [InlineData(52, 104, 108, 112)]
    [InlineData(72, 144, 148, 152)]
    public async Task RecentSizingUsesApplicationRadiusAndDoesNotChangeWithHistoryOrViewport(
        double radius, double diameter, double railHeight, double topInset)
    {
        var launcher = new Launcher();
        var model = new MainViewModel(Catalog, new() { Layout = new() { ApplicationRadius = radius, CategoryRadius = Math.Max(76, radius / 0.7 + 1) } },
            new HoneycombLayoutEngine(), launcher, true);
        AssertSizing(); model.Open();
        model.SetViewport(new(1440, 900)); AssertSizing();
        model.Expand("g");
        Assert.All(model.Tiles.Where(tile => !tile.IsCategory), tile => Assert.Equal(diameter, tile.Placement.Radius * 2));
        await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app1"));
        Assert.Single(model.RecentApplications); AssertSizing();
        model.Open(); model.SetViewport(new(640, 384)); AssertSizing();

        void AssertSizing()
        {
            Assert.Equal(diameter, model.RecentTileDiameter);
            Assert.Equal(diameter + 8, model.RecentCellWidth);
            Assert.Equal(railHeight, model.RecentRailHeight);
            Assert.Equal(topInset, model.RecentTopInset);
        }
    }

    [Fact]
    public async Task RecentHistoryAndCompactResizePreserveSavedCategoryAndApplicationCoordinates()
    {
        var categoryPosition = new LayoutPoint(0.22, 0.40);
        var appPosition = new LayoutPoint(2, 1);
        var customizations = new[]
        {
            new UserCustomization(LayoutCustomizations.CategoryKey("g"), Position: categoryPosition),
            new UserCustomization(LayoutCustomizations.ApplicationKey("g", "app1"), Position: appPosition)
        };
        var saves = new List<IReadOnlyList<UserCustomization>>();
        var launcher = new Launcher(); var model = Model(launcher, customizations: customizations);
        model.SaveLayoutAsync = changes => { saves.Add(changes); return Task.CompletedTask; };
        model.Open(); model.SetViewport(new(1440, 732));
        var originalCategory = model.Tiles.Single().Placement;
        model.Expand("g"); var originalApp = model.Tiles.Single(tile => tile.Id == "app1").Placement;
        await model.ActivateAsync(model.Tiles.Single(tile => tile.Id == "app2"));
        model.Open(); model.SetViewport(new(640, 384)); model.SetViewport(new(1440, 732));
        Assert.Equal(originalCategory, model.Tiles.Single().Placement);
        model.Expand("g"); Assert.Equal(originalApp, model.Tiles.Single(tile => tile.Id == "app1").Placement);
        Assert.Empty(saves);
        Assert.Equal(categoryPosition, customizations[0].Position); Assert.Equal(appPosition, customizations[1].Position);
        Assert.Equal("app2", Assert.Single(model.RecentApplications).Id);
    }

    private static readonly CatalogSnapshot Catalog = new([new("g", "应用", "#39B9CD")],
        Enumerable.Range(1, 12).Select(i => new LauncherItem("app" + i, "App " + i, "g", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\app" + i + ".exe"))).ToArray());
    private static MainViewModel Model(Launcher launcher, IReadOnlyList<string>? history = null,
        IReadOnlyList<UserCustomization>? customizations = null, INetworkEnvironment? network = null, IApplicationRuntime? runtime = null) =>
        new(Catalog, new() { RecentApplicationIds = history ?? [], TransparencyPercent = 35,
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement("keep") } },
            new HoneycombLayoutEngine(), launcher, true, customizations, network, runtime: runtime);
    private sealed class Launcher : IApplicationLauncher
    {
        public List<LauncherItem> Items = []; public Exception? Failure;
        public void Launch(LauncherItem item) { if (Failure is not null) throw Failure; Items.Add(item); }
    }
    private sealed class Network : INetworkEnvironment
    {
        public NetworkEnvironmentState State = new(true, false, "rule", []);
        public TaskCompletionSource<NetworkEnvironmentState>? Pending;
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default) => Pending?.Task ?? Task.FromResult(State);
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Not used by recent fixture.");
    }
    private sealed class Runtime : IApplicationRuntime
    {
        public int Windows = 1, Activations; public bool ActivateSucceeds = true;
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) => Task.FromResult(new PreparedApplication(item, item.Target.Value));
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) => Task.FromResult<IReadOnlyList<ApplicationWindow>>(Enumerable.Range(1, Windows).Select(i => new ApplicationWindow(i.ToString(), "Fixture", path, 1)).ToArray());
        public bool TryActivate(ApplicationWindow window) { Activations++; return ActivateSucceeds; }
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
    }
}
