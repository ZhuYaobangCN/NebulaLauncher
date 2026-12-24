using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class RegisteredApplicationLaunchTests
{
    private const string AppId = "Example.Chat_abc123!Chat";

    [Theory]
    [InlineData(null, "--original")]
    [InlineData("--replacement", "--replacement")]
    [InlineData("", "")]
    public async Task PreparationKeepsSystemIdentityAndArgumentsWithoutResolvingExplorer(string? arguments, string expected)
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);
        var original = Item() with { Target = RegisteredApplicationIdentity.CreateTarget(AppId) with { Arguments = "--original" } };

        var prepared = await runtime.PrepareAsync(original, new() { Arguments = arguments }, default);

        Assert.Null(prepared.ExecutablePath);
        Assert.Equal(original.Id, prepared.Item.Id);
        Assert.Equal(original.Target.Value, prepared.Item.Target.Value);
        Assert.Equal(LaunchTargetKind.ShellItem, prepared.Item.Target.Kind);
        Assert.Equal(expected, prepared.Item.Target.Arguments);
        Assert.Equal("--original", original.Target.Arguments);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, @"X:\Fixture")]
    [InlineData(false, "")]
    public async Task UnsupportedAdministratorAndWorkingDirectoryOverridesFailBeforeActivation(bool administrator, string? directory)
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.PrepareAsync(Item(),
            new() { RunAsAdministrator = administrator, WorkingDirectory = directory }, default));
    }

    [Fact]
    public async Task PresenceDoesNotMistakeExplorerForTheRegisteredApplication()
    {
        using var worker = new ShellStaWorker();
        var explorer = @"X:\Fixture\explorer.exe";
        using var runtime = new WindowsApplicationRuntime(worker, Root(),
            () => [new("fixture-window", "文件资源管理器", explorer, 123)],
            () => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { explorer });
        var item = Item();

        var presence = (await runtime.InspectItemsAsync([item], default))[item.Id];

        Assert.Null(presence.ExecutablePath);
        Assert.False(presence.HasWindows);
        Assert.False(presence.ProcessRunning);
        Assert.False(presence.IsRunning);
        Assert.Empty(await runtime.MissingShortcutsAsync([item], default));
    }

    [Fact]
    public async Task UnrestrictedRegisteredActivationUsesOriginalEntranceAndRecordsRecentOnlyAfterSuccess()
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);
        var launcher = new LauncherFixture();
        var environment = new NetworkFixture();
        var model = Model(runtime, launcher, environment);
        var saves = new List<IReadOnlyList<string>>();
        model.SaveRecentApplications = ids => { saves.Add(ids.ToArray()); return Task.CompletedTask; };
        model.Open();
        model.SearchInitial('c');

        await model.ActivateKeyboardSelectionAsync();
        await model.FlushRecentApplicationsAsync();

        var launched = Assert.Single(launcher.Items);
        Assert.Equal(Item(), launched);
        Assert.Equal(RegisteredApplicationIdentity.ItemId(AppId), Assert.Single(model.Settings.RecentApplicationIds));
        Assert.Equal(model.Settings.RecentApplicationIds, Assert.Single(saves));
        Assert.Equal(0, environment.Reads);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        Assert.False(model.IsActivationPanelOpen);
    }

    [Fact]
    public async Task RegisteredActivationWaitsForTheSameNetworkGuardAndRecheckThenRecordsOnce()
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);
        var launcher = new LauncherFixture();
        var environment = new NetworkFixture();
        var model = Model(runtime, launcher, environment, new(NetworkConditionKind.ProxyOff));
        model.Open();
        model.SearchInitial('c');

        await model.ActivateKeyboardSelectionAsync();

        Assert.True(model.IsLaunchPromptOpen);
        Assert.Empty(launcher.Items);
        Assert.Empty(model.Settings.RecentApplicationIds);
        Assert.Equal(1, environment.Reads);
        environment.State = environment.State with { SystemProxyEnabled = false };
        await model.RecheckNetworkAsync();

        Assert.Equal(Item(), Assert.Single(launcher.Items));
        Assert.Single(model.Settings.RecentApplicationIds);
        Assert.Equal(2, environment.Reads);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrHideDiscardsLateSatisfiedNetworkResponseWithoutLaunchOrRecentEntry(bool hide)
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);
        var launcher = new LauncherFixture();
        var pending = new TaskCompletionSource<NetworkEnvironmentState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var environment = new NetworkFixture { Pending = pending };
        var model = Model(runtime, launcher, environment, new(NetworkConditionKind.ProxyOff));
        model.Open();
        model.SearchInitial('c');
        var activation = model.ActivateKeyboardSelectionAsync();
        await environment.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(model.IsCheckingNetwork);

        if (hide) model.Hide(); else model.CancelPendingLaunch();
        pending.SetResult(new(false, false, "rule", []));
        await activation;

        Assert.Empty(launcher.Items);
        Assert.Empty(model.Settings.RecentApplicationIds);
        Assert.False(model.IsLaunchPromptOpen);
        Assert.False(model.IsCheckingNetwork);
        Assert.Equal(hide ? LauncherStage.Hidden : LauncherStage.Search, model.Session.Stage);
    }

    [Fact]
    public async Task FailedSystemActivationDoesNotRecordRecentHistoryOrHideTheScene()
    {
        using var worker = new ShellStaWorker();
        using var runtime = Runtime(worker);
        var launcher = new LauncherFixture { Failure = new IOException("fixture activation failed") };
        var model = Model(runtime, launcher, new());
        model.Open();
        model.SearchInitial('c');

        await model.ActivateKeyboardSelectionAsync();

        Assert.Empty(launcher.Items);
        Assert.Empty(model.Settings.RecentApplicationIds);
        Assert.Contains("fixture activation failed", model.Status);
        Assert.Equal(LauncherStage.Search, model.Session.Stage);
    }

    private static LauncherItem Item() => new(RegisteredApplicationIdentity.ItemId(AppId), "Chat fixture", "fixture-category",
        RegisteredApplicationIdentity.SourceId, RegisteredApplicationIdentity.CreateTarget(AppId));

    private static WindowsApplicationRuntime Runtime(ShellStaWorker worker) => new(worker, Root(),
        () => throw new InvalidOperationException("Registered activation must not enumerate windows or associate Explorer."),
        () => throw new InvalidOperationException("Registered activation must not enumerate real processes."));

    private static MainViewModel Model(IApplicationRuntime runtime, LauncherFixture launcher, NetworkFixture environment, AppNetworkRule? rule = null) =>
        new(new([new("fixture-category", "测试分类", "#87CBB7")], [Item()]), new(), new HoneycombLayoutEngine(), launcher, true,
            [new(Item().Id, NetworkRule: rule)], environment, runtime: runtime);

    private static string Root()
    {
        var directory = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data",
            "registered-launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.GetFullPath(directory);
    }

    private sealed class LauncherFixture : IApplicationLauncher
    {
        public List<LauncherItem> Items { get; } = [];
        public IOException? Failure { get; init; }
        public void Launch(LauncherItem item)
        {
            if (Failure is not null) throw Failure;
            Items.Add(item);
        }
    }

    private sealed class NetworkFixture : INetworkEnvironment
    {
        public int Reads { get; private set; }
        public NetworkEnvironmentState State { get; set; } = new(true, false, "rule", []);
        public TaskCompletionSource<NetworkEnvironmentState>? Pending { get; init; }
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Reads++;
            ReadStarted.TrySetResult();
            // Deliberately ignore cancellation so the final launch guard is exercised.
            return Pending?.Task ?? Task.FromResult(State);
        }

        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("These fixtures must not switch any proxy selection.");
    }
}
