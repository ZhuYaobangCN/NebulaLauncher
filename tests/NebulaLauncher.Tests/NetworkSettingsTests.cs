using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Network;

namespace NebulaLauncher.Tests;

public sealed class NetworkSettingsTests
{
    [Fact]
    public async Task SavingNetworkEditorsKeepsUnknownConnectionAndRuleFields()
    {
        var connection = JsonSerializer.Deserialize<MihomoConnectionSettings>("""{"Endpoint":"http://localhost:9097","FutureConnection":{"Enabled":true}}""")!;
        var rule = JsonSerializer.Deserialize<AppNetworkRule>("""{"Kind":2,"Group":"工作","Selection":"节点 B","FutureRule":{"Enabled":true}}""")!;
        MihomoConnectionSettings? savedConnection = null; AppNetworkRule? savedRule = null;
        var model = new NetworkSettingsViewModel(connection, new SettingsEnvironment(), null,
            value => { savedConnection = value; return Task.FromResult(true); },
            (_, value) => { savedRule = value; return Task.FromResult(true); });
        model.Endpoint = "http://localhost:9098";
        Assert.True(await model.SaveConnectionAsync("", false));
        Assert.Equal("http://localhost:9098", savedConnection!.Endpoint);
        Assert.True(savedConnection.AdditionalData!["FutureConnection"].GetProperty("Enabled").GetBoolean());
        var item = new NetworkApplicationEntry("fixture", "应用", "分类", "条件");
        model.SetApplications([item], new() { [item.Id] = rule });
        model.SelectedApplication = item; model.Condition = NetworkConditionKind.ProxyOff; model.AllowBypass = true;
        Assert.True(await model.SaveRuleAsync());
        Assert.Equal(NetworkConditionKind.ProxyOff, savedRule!.Kind); Assert.True(savedRule.AllowBypass);
        Assert.True(savedRule.AdditionalData!["FutureRule"].GetProperty("Enabled").GetBoolean());
    }

    [Fact]
    public async Task ConnectionSavesProtectedSecretRetainsBlankAndClearsExplicitly()
    {
        MihomoConnectionSettings? saved = null;
        var model = new NetworkSettingsViewModel(new(), new SettingsEnvironment(), new WindowsSecretProtector(),
            connection => { saved = connection; return Task.FromResult(true); }, (_, _) => Task.FromResult(true));
        model.Endpoint = " http://localhost:9097/ ";
        Assert.True(await model.SaveConnectionAsync("fixture-control-key", false));
        Assert.Equal("http://localhost:9097", saved!.Endpoint);
        Assert.DoesNotContain("fixture-control-key", saved.ProtectedSecret);
        Assert.Equal("fixture-control-key", new WindowsSecretProtector().Unprotect(saved.ProtectedSecret));
        var encrypted = saved.ProtectedSecret;
        Assert.True(await model.SaveConnectionAsync("", false));
        Assert.Equal(encrypted, saved.ProtectedSecret);
        Assert.True(await model.SaveConnectionAsync("", true));
        Assert.Equal("", saved.ProtectedSecret);
    }

    [Fact]
    public async Task InvalidInputAndFailedSaveKeepLastConnection()
    {
        var original = new MihomoConnectionSettings { ProtectedSecret = "saved-fixture" };
        var saves = 0;
        var model = new NetworkSettingsViewModel(original, new SettingsEnvironment(), new WindowsSecretProtector(),
            _ => { saves++; return Task.FromResult(false); }, (_, _) => Task.FromResult(true));
        model.Endpoint = "http://remote.example:9097";
        Assert.False(await model.SaveConnectionAsync("", false)); Assert.Equal(0, saves);
        model.Endpoint = "http://localhost:9097";
        Assert.False(await model.SaveConnectionAsync("secret\r\nvalue", false)); Assert.Equal(0, saves);
        Assert.False(await model.SaveConnectionAsync("", false)); Assert.Equal(1, saves);
        Assert.Equal(original, model.Connection); Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task FailedRefreshInvalidatesOldGroupsBeforeSavingRule()
    {
        var environment = new SettingsEnvironment(); var saves = 0;
        var model = new NetworkSettingsViewModel(new(), environment, null, _ => Task.FromResult(true),
            (_, _) => { saves++; return Task.FromResult(true); });
        model.SetApplications([new("fixture", "测试应用", "分类", "不限制网络")], []);
        model.SelectedApplication = model.Applications[0];
        await model.RefreshAsync(); model.Condition = NetworkConditionKind.SelectedProxy;
        model.SelectedGroup = "工作"; model.SelectedSelection = "B";
        environment.FailRead = true; await model.RefreshAsync();
        Assert.False(await model.SaveRuleAsync()); Assert.Equal(0, saves); Assert.False(model.IsBusy);
        environment.FailRead = false; await model.RefreshAsync();
        Assert.True(await model.SaveRuleAsync()); Assert.Equal(1, saves);
    }

    [Fact]
    public async Task RuleStorageFailureIsReportedAndEditorRemainsUsable()
    {
        var model = new NetworkSettingsViewModel(new(), new SettingsEnvironment(), null, _ => Task.FromResult(true),
            (_, _) => throw new IOException("fixture-save-failure"));
        model.SetApplications([new("fixture", "测试应用", "分类", "不限制网络")], []);
        model.SelectedApplication = model.Applications[0]; model.Condition = NetworkConditionKind.ProxyOff;
        Assert.False(await model.SaveRuleAsync()); Assert.False(model.IsBusy);
        Assert.Contains("未保存", model.Status); Assert.DoesNotContain("fixture-save-failure", model.Status);
    }

    private sealed class SettingsEnvironment : INetworkEnvironment
    {
        public bool FailRead { get; set; }
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default) =>
            FailRead ? throw new IOException("fixture-read-failure") : Task.FromResult(new NetworkEnvironmentState(true, false, "rule",
                [new("工作", "Selector", "A", ["A", "B"])], Version: "fixture"));
        public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Settings checks must not switch real proxies.");
    }
}
