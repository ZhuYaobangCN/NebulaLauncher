using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class NetworkLaunchTests
{
    [Fact]
    public async Task UnrestrictedLaunchDoesNotReadOrChangeProxy()
    {
        var (model, environment, launcher, tile) = Create(null);
        await model.ActivateAsync(tile);
        Assert.Equal(1, launcher.Count); Assert.Equal(0, environment.Reads); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task MismatchBlocksDuplicatesAndSwitchRechecksBeforeOneLaunch()
    {
        var (model, environment, launcher, tile) = Create(new(NetworkConditionKind.SelectedProxy, "工作", "B"));
        await model.ActivateAsync(tile);
        Assert.True(model.IsLaunchPromptOpen); Assert.False(model.IsSceneInteractive); Assert.False(model.OpenSettings());
        Assert.Equal(0, launcher.Count); Assert.True(model.CanSwitchNetwork);
        await model.ActivateAsync(tile); Assert.Equal(1, environment.Reads);
        model.BypassNetworkOnce(); Assert.Equal(0, launcher.Count);
        await model.SwitchNetworkAndLaunchAsync();
        Assert.Equal(1, environment.Switches); Assert.Equal(3, environment.Reads); Assert.Equal(1, launcher.Count);
        Assert.False(model.IsLaunchPromptOpen);
    }

    [Fact]
    public async Task SwitchFailureAndFalseSuccessKeepApplicationBlocked()
    {
        var (model, environment, launcher, tile) = Create(new(NetworkConditionKind.SelectedProxy, "工作", "B"));
        await model.ActivateAsync(tile);
        environment.FailSwitch = true;
        await model.SwitchNetworkAndLaunchAsync();
        Assert.Equal(0, launcher.Count); Assert.True(model.IsLaunchPromptOpen);
        environment.FailSwitch = false; environment.IgnoreSwitch = true;
        await model.RecheckNetworkAsync(); await model.SwitchNetworkAndLaunchAsync();
        Assert.Equal(0, launcher.Count); Assert.True(model.CanSwitchNetwork);
    }

    [Fact]
    public async Task UnknownStateAllowsBypassOnlyWhenExplicitlyConfigured()
    {
        var (model, environment, launcher, tile) = Create(new(NetworkConditionKind.ProxyOff, AllowBypass: true));
        environment.State = new(null, null, null, [], "无法连接");
        await model.ActivateAsync(tile);
        Assert.Equal(0, launcher.Count); Assert.True(model.CanBypassNetwork);
        model.BypassNetworkOnce(); Assert.Equal(1, launcher.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrHideDuringReadNeverLaunchesLater(bool hide)
    {
        var (model, environment, launcher, tile) = Create(new(NetworkConditionKind.ProxyOff));
        var waiting = new TaskCompletionSource<NetworkEnvironmentState>();
        environment.ReadOverride = _ => waiting.Task; // Deliberately ignores cancellation to check the final guard.
        var activation = model.ActivateAsync(tile);
        Assert.True(model.IsCheckingNetwork);
        if (hide) model.Hide(); else model.CancelPendingLaunch();
        waiting.SetResult(new(false, false, "rule", []));
        await activation;
        Assert.Equal(0, launcher.Count); Assert.False(model.IsLaunchPromptOpen); Assert.False(model.IsCheckingNetwork);
    }

    [Fact]
    public async Task ManualAdjustmentCanBeRecheckedWithoutChangingSelection()
    {
        var (model, environment, launcher, tile) = Create(new(NetworkConditionKind.ProxyOff));
        await model.ActivateAsync(tile);
        environment.State = environment.State with { SystemProxyEnabled = false, TunEnabled = false };
        await model.RecheckNetworkAsync();
        Assert.Equal(1, launcher.Count); Assert.Equal(0, environment.Switches);
    }

    [Fact]
    public async Task SaveRulesPreservesOverridesMovesAndFailureRollback()
    {
        var catalog = DemoCatalog.Create(); var original = catalog.Items.First();
        var old = new UserCustomization(original.Id, "人工名称", "create", new(3, 4), NetworkRule: new(NetworkConditionKind.ProxyOff));
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), new CountingLauncher(), true, [old]);
        UserCustomization? saved = null;
        model.SaveLayoutAsync = changes => { saved = Assert.Single(changes); return Task.CompletedTask; };
        model.Open(); model.Expand(old.CategoryId ?? original.CategoryId);
        Assert.True(await model.OpenApplicationSettingsAsync(model.Tiles.Single(t => t.Id == original.Id)));
        model.Network.Condition = NetworkConditionKind.None;
        Assert.True(await model.Network.SaveRuleAsync()); Assert.Equal(old with { NetworkRule = null }, saved);
        model.Network.Condition = NetworkConditionKind.ProxyOff;
        model.SaveLayoutAsync = _ => throw new IOException("save fixture");
        Assert.False(await model.Network.SaveRuleAsync());
        model.CloseApplicationSettings(); model.Expand("create"); model.ToggleEditing();
        model.SaveLayoutAsync = changes => { saved = Assert.Single(changes); return Task.CompletedTask; };
        Assert.True(await model.MoveToCategoryAsync(model.Tiles.Single(t => t.Id == original.Id), "build"));
        Assert.Null(saved!.NetworkRule); Assert.Equal("人工名称", saved.DisplayName); Assert.Equal(old.Position, saved.Position);
    }

    [Fact]
    public async Task SchemaOneReloadAndRefreshPreserveRulesAndEncryptedConnection()
    {
        var folder = Path.GetFullPath(Path.Combine("work", "test-fixtures", "network-" + Guid.NewGuid().ToString("N")));
        var store = new SqliteLauncherStore(Path.Combine(folder, "launcher.db")); await store.InitializeAsync();
        var catalog = DemoCatalog.Create(); var item = catalog.Items[0];
        var rule = new AppNetworkRule(NetworkConditionKind.SelectedProxy, "工作", "B", true);
        var customization = new UserCustomization(item.Id, "人工名称", "build", new(1, 2), true, rule);
        await store.SaveCatalogAsync(catalog); await store.SaveCustomizationAsync(customization);
        await store.SaveSettingsAsync(new() { ProxyConnection = new() { Endpoint = "http://localhost:9097", ProtectedSecret = "encrypted-fixture" } });
        var restarted = new SqliteLauncherStore(Path.Combine(folder, "launcher.db")); await restarted.InitializeAsync();
        Assert.Equal(customization, Assert.Single(await restarted.LoadCustomizationsAsync()));
        Assert.Equal("encrypted-fixture", (await restarted.LoadSettingsAsync())!.ProxyConnection.ProtectedSecret);
        var refreshed = await new LauncherCatalogService(restarted, new EmptyDiscovery()).RefreshAsync(catalog,
            new() { Sources = [new(item.SourceId, "fixture", folder, item.CategoryId)] });
        Assert.Contains(refreshed.Catalog.Items, i => i.Id == item.Id);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(folder, "launcher.db")};Pooling=False"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
        var legacy = JsonSerializer.Deserialize<UserCustomization>("{\"ItemId\":\"old\",\"Hidden\":true}");
        Assert.Null(legacy!.NetworkRule); Assert.True(legacy.Hidden);
        Assert.NotNull(JsonSerializer.Deserialize<LauncherSettings>("{}")!.ProxyConnection);
    }

    private static (MainViewModel, FixtureEnvironment, CountingLauncher, SceneTile) Create(AppNetworkRule? rule)
    {
        var catalog = DemoCatalog.Create(); var item = catalog.Items.First(); var environment = new FixtureEnvironment(); var launcher = new CountingLauncher();
        var model = new MainViewModel(catalog, new(), new HoneycombLayoutEngine(), launcher, true,
            [new(item.Id, NetworkRule: rule)], environment);
        model.Open(); model.Expand(item.CategoryId);
        return (model, environment, launcher, model.Tiles.Single(t => t.Id == item.Id));
    }

    private sealed class CountingLauncher : IApplicationLauncher
    { public int Count { get; private set; } public void Launch(LauncherItem item) => Count++; }
    private sealed class EmptyDiscovery : IApplicationDiscovery
    { public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) => Task.FromResult(new DiscoveryResult([], [])); }
    private sealed class FixtureEnvironment : INetworkEnvironment
    {
        public NetworkEnvironmentState State { get; set; } = new(true, false, "rule", [new("工作", "Selector", "A", ["A", "B"])], Version: "fixture");
        public int Reads { get; private set; } public int Switches { get; private set; }
        public bool FailSwitch { get; set; } public bool IgnoreSwitch { get; set; }
        public Func<CancellationToken, Task<NetworkEnvironmentState>>? ReadOverride { get; set; }
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
        { Reads++; return ReadOverride?.Invoke(cancellationToken) ?? Task.FromResult(State); }
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default)
        {
            Switches++; if (FailSwitch) throw new IOException("fixture switch failure");
            if (!IgnoreSwitch) State = State with { Groups = [State.Groups[0] with { Selected = selection }] };
            return Task.CompletedTask;
        }
    }
}
